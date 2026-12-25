#include "CoreClient.h"

#include <QApplication>
#include <QCoreApplication>
#include <QFileInfo>
#include <QDir>
#include <QMessageBox>
#include <QPointer>
#include <QProcess>
#include <QStandardPaths>
#include <memory>

CoreClient::CoreClient(QObject *parent)
    : QObject(parent)
{
    m_program = qEnvironmentVariable("ANAQUEL_CORE");
    if (m_program.isEmpty()) {
        // The core installed next to this shell first: with a packaged core in /usr/bin and a newer shell in ~/.local, the PATH would pick the old one
        const QString beside = QCoreApplication::applicationDirPath() + QStringLiteral("/anaquel-core");
        if (QFileInfo(beside).isExecutable()) {
            m_program = beside;
        }
    }
    if (m_program.isEmpty()) {
        m_program = QStandardPaths::findExecutable(QStringLiteral("anaquel-core"));
    }
    if (m_program.isEmpty()) {
        m_program = QDir::homePath() + QStringLiteral("/.local/bin/anaquel-core");
    }
    // At exit the window and its children are torn down while child processes are killed; their callbacks must not touch widgets then
    connect(qApp, &QCoreApplication::aboutToQuit, this, [this] { m_closing = true; });
}

QString CoreClient::program() const
{
    return m_program;
}

void CoreClient::run(const QStringList &arguments, QObject *context, Callback callback)
{
    auto *process = new QProcess(this);
    QPointer<QObject> guard(context);
    answerQuestions(process);
    auto done = std::make_shared<Callback>(std::move(callback));

    connect(process, &QProcess::finished, this, [this, process, guard, done](int exitCode, QProcess::ExitStatus status) {
        const QByteArray out = process->readAllStandardOutput();
        const QByteArray err = errorsOf(process);
        process->deleteLater();
        if (guard && !m_closing) {
            (*done)(status == QProcess::NormalExit ? exitCode : -1, out, err);
        }
    });
    // A program that cannot even start never emits finished(): report it, or the caller would wait for ever
    connect(process, &QProcess::errorOccurred, this, [this, process, guard, done](QProcess::ProcessError error) {
        if (error != QProcess::FailedToStart) {
            return;
        }
        process->deleteLater();
        if (guard && !m_closing) {
            (*done)(-2, QByteArray(), QStringLiteral("No se pudo ejecutar %1").arg(m_program).toUtf8());
        }
    });
    process->start(m_program, arguments);
}

QProcess *CoreClient::spawn(const QStringList &arguments, QObject *parent, bool interactive)
{
    auto *process = new QProcess(parent);
    if (interactive) {
        answerQuestions(process);
    }
    process->start(m_program, arguments);
    return process;
}

QByteArray CoreClient::errorsOf(QProcess *process)
{
    return process->property("aqErrors").toByteArray() + process->readAllStandardError();
}

/// The core asks, on its error output, whether to use the default model when the one of the task does not answer («@pregunta-modelo» + the text in base64);
/// the answer goes to its standard input. The other lines are kept for whoever reads the errors at the end.
void CoreClient::answerQuestions(QProcess *process)
{
    auto environment = QProcessEnvironment::systemEnvironment();
    environment.insert(QStringLiteral("ANAQUEL_FALLBACK_PROMPT"), QStringLiteral("1"));
    process->setProcessEnvironment(environment);
    connect(process, &QProcess::readyReadStandardError, this, [process] {
        const QByteArray chunk = process->readAllStandardError();
        QByteArray kept;
        for (const QByteArray &line : chunk.split('\n')) {
            if (line.startsWith("@pregunta-modelo ")) {
                const QString question = QString::fromUtf8(QByteArray::fromBase64(line.mid(17).trimmed()));
                QWidget *parent = QApplication::activeWindow();
                const bool yes = QMessageBox::question(parent, QStringLiteral("El modelo no responde"), question, QMessageBox::Yes | QMessageBox::No, QMessageBox::Yes) == QMessageBox::Yes;
                process->write(yes ? "s\n" : "n\n");
            } else if (!line.isEmpty()) {
                kept += line + '\n';
            }
        }
        process->setProperty("aqErrors", process->property("aqErrors").toByteArray() + kept);
    });
}
