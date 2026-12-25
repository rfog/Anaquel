#include "SummaryDialog.h"

#include "CoreClient.h"

#include <QCloseEvent>
#include <QFile>
#include <QFileInfo>
#include <QHBoxLayout>
#include <QLabel>
#include <QPlainTextEdit>
#include <QProcess>
#include <QPushButton>
#include <QSaveFile>
#include <QVBoxLayout>
#include <csignal>

SummaryDialog::SummaryDialog(CoreClient *core, const QString &title, const QStringList &arguments, QWidget *parent)
    : QDialog(parent)
{
    setWindowTitle(QStringLiteral("Resumen — %1").arg(title));
    setAttribute(Qt::WA_DeleteOnClose);
    resize(720, 560);
    auto *layout = new QVBoxLayout(this);
    m_status = new QLabel(QStringLiteral("Resumiendo con la IA… (puede tardar un minuto)"), this);
    m_status->setWordWrap(true);
    layout->addWidget(m_status);
    m_editor = new QPlainTextEdit(this);
    m_editor->setReadOnly(true);
    m_editor->setPlaceholderText(QStringLiteral("El resumen aparecerá aquí; podrás editarlo."));
    layout->addWidget(m_editor, 1);
    auto *buttons = new QHBoxLayout;
    m_saveButton = new QPushButton(QIcon::fromTheme(QStringLiteral("document-save")), QStringLiteral("Guardar"), this);
    m_saveButton->setEnabled(false);
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    buttons->addWidget(m_saveButton);
    buttons->addStretch();
    buttons->addWidget(close);
    layout->addLayout(buttons);
    connect(m_saveButton, &QPushButton::clicked, this, [this] { save(); });
    connect(close, &QPushButton::clicked, this, &QWidget::close);

    // The core saves the summary in the Inbox itself (--inbox) and says where
    m_process = core->spawn(arguments, this, true);
    connect(m_process, &QProcess::readyReadStandardOutput, this, [this] { m_stdout += m_process->readAllStandardOutput(); });
    connect(m_process, &QProcess::finished, this, [this](int exitCode, QProcess::ExitStatus) { finished(exitCode); });
}

SummaryDialog::~SummaryDialog()
{
    if (m_process) {
        disconnect(m_process, nullptr, this, nullptr);
        ::kill(static_cast<pid_t>(m_process->processId()), SIGINT);
        if (!m_process->waitForFinished(3000)) {
            m_process->kill();
            m_process->waitForFinished(1000);
        }
    }
}

void SummaryDialog::finished(int exitCode)
{
    const QString errors = QString::fromUtf8(CoreClient::errorsOf(m_process)).trimmed();
    m_process->deleteLater();
    m_process = nullptr;
    const QString output = QString::fromUtf8(m_stdout);
    for (const QString &line : output.split(QLatin1Char('\n'), Qt::SkipEmptyParts)) {
        if (line.startsWith(QLatin1String("Guardado en el Inbox:"))) {
            m_path = line.section(QLatin1Char(':'), 1).trimmed();
        }
    }
    QFile file(m_path);
    if (exitCode != 0 || m_path.isEmpty() || !file.open(QIODevice::ReadOnly)) {
        m_status->setText(errors.isEmpty() ? QStringLiteral("No se pudo hacer el resumen.") : errors.section(QLatin1Char('\n'), -1));
        return;
    }
    m_editor->setPlainText(QString::fromUtf8(file.readAll()));
    m_editor->setReadOnly(false);
    m_editor->document()->setModified(false);
    m_loaded = true;
    m_saveButton->setEnabled(true);
    m_status->setText(QStringLiteral("Guardado en el Inbox como «%1». Puedes editarlo: al cerrar esta ventana se guardan los cambios.").arg(QFileInfo(m_path).fileName()));
    Q_EMIT saved(m_path);
}

bool SummaryDialog::save()
{
    if (!m_loaded || m_path.isEmpty()) {
        return true;
    }
    if (!m_editor->document()->isModified()) {
        return true;
    }
    QSaveFile out(m_path);
    const QByteArray bytes = m_editor->toPlainText().toUtf8();
    if (!out.open(QIODevice::WriteOnly) || out.write(bytes) != bytes.size() || !out.commit()) {
        m_status->setText(QStringLiteral("No se pudo guardar «%1».").arg(QFileInfo(m_path).fileName()));
        return false;
    }
    m_editor->document()->setModified(false);
    m_status->setText(QStringLiteral("Guardado."));
    Q_EMIT saved(m_path);
    return true;
}

void SummaryDialog::closeEvent(QCloseEvent *event)
{
    // The edits are saved when the window closes; if that fails the window stays so nothing is lost
    if (!save()) {
        event->ignore();
        return;
    }
    QDialog::closeEvent(event);
}
