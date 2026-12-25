#include "AudioDialog.h"

#include "CoreClient.h"

#include <QCheckBox>
#include <QDir>
#include <QFileDialog>
#include <QFileInfo>
#include <QHBoxLayout>
#include <QHeaderView>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QMessageBox>
#include <QProcess>
#include <QProgressBar>
#include <QPointer>
#include <QPushButton>
#include <QTableWidget>
#include <QTimer>
#include <QVBoxLayout>
#include <csignal>

namespace
{
const QStringList AudioExtensions = {QStringLiteral("m4a"), QStringLiteral("mp3"), QStringLiteral("wav"), QStringLiteral("flac"), QStringLiteral("ogg"), QStringLiteral("opus"),
                                     QStringLiteral("aac"), QStringLiteral("wma"), QStringLiteral("mp4"), QStringLiteral("aiff")};
const QString Queued = QStringLiteral("En cola");
}

AudioDialog::AudioDialog(CoreClient *core, QWidget *parent)
    : QDialog(parent)
    , m_core(core)
{
    setWindowTitle(QStringLiteral("Audio"));
    resize(640, 460);
    auto *layout = new QVBoxLayout(this);
    layout->addWidget(new QLabel(QStringLiteral("Cada audio se limpia de ruido, se transcribe y se resume; el resultado va al Inbox. Los audios se procesan de uno en uno."), this));
    static_cast<QLabel *>(layout->itemAt(0)->widget())->setWordWrap(true);

    m_table = new QTableWidget(0, 2, this);
    m_table->setHorizontalHeaderLabels({QStringLiteral("Audio"), QStringLiteral("Estado")});
    m_table->horizontalHeader()->setSectionResizeMode(Name, QHeaderView::Stretch);
    m_table->horizontalHeader()->setSectionResizeMode(State, QHeaderView::ResizeToContents);
    m_table->setSelectionBehavior(QAbstractItemView::SelectRows);
    m_table->setEditTriggers(QAbstractItemView::NoEditTriggers);
    layout->addWidget(m_table, 1);

    auto *options = new QHBoxLayout;
    m_clean = new QCheckBox(QStringLiteral("Limpiar el ruido"), this);
    m_transcribe = new QCheckBox(QStringLiteral("Transcribir"), this);
    m_summarize = new QCheckBox(QStringLiteral("Resumir"), this);
    m_trash = new QCheckBox(QStringLiteral("Original a la papelera"), this);
    for (auto *box : {m_clean, m_transcribe, m_summarize}) {
        box->setChecked(true);
        options->addWidget(box);
    }
    options->addWidget(m_trash);
    options->addStretch();
    layout->addLayout(options);

    m_step = new QLabel(this);
    m_bar = new QProgressBar(this);
    m_bar->setRange(0, 1000);
    m_bar->setValue(0);
    m_bar->setTextVisible(false);
    layout->addWidget(m_step);
    layout->addWidget(m_bar);

    auto *buttons = new QHBoxLayout;
    m_add = new QPushButton(QIcon::fromTheme(QStringLiteral("list-add")), QStringLiteral("Añadir audios…"), this);
    m_folder = new QPushButton(QIcon::fromTheme(QStringLiteral("folder-open")), QStringLiteral("Carpeta de entrada"), this);
    m_folder->setToolTip(QStringLiteral("Añade los audios de la carpeta de entrada de Configuración › Audio"));
    m_remove = new QPushButton(QIcon::fromTheme(QStringLiteral("list-remove")), QStringLiteral("Quitar"), this);
    m_start = new QPushButton(QIcon::fromTheme(QStringLiteral("media-playback-start")), QStringLiteral("Procesar"), this);
    m_cancel = new QPushButton(QIcon::fromTheme(QStringLiteral("process-stop")), QStringLiteral("Cancelar"), this);
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    buttons->addWidget(m_add);
    buttons->addWidget(m_folder);
    buttons->addWidget(m_remove);
    buttons->addStretch();
    buttons->addWidget(m_start);
    buttons->addWidget(m_cancel);
    buttons->addWidget(close);
    layout->addLayout(buttons);

    connect(m_add, &QPushButton::clicked, this, &AudioDialog::chooseFiles);
    connect(m_folder, &QPushButton::clicked, this, &AudioDialog::addFolderFiles);
    connect(m_remove, &QPushButton::clicked, this, &AudioDialog::removeSelected);
    connect(m_start, &QPushButton::clicked, this, &AudioDialog::startQueue);
    connect(m_cancel, &QPushButton::clicked, this, &AudioDialog::cancel);
    connect(close, &QPushButton::clicked, this, &QDialog::close);
    connect(m_table, &QTableWidget::itemSelectionChanged, this, &AudioDialog::updateButtons);
    // The steps start as chosen in Configuración › Audio
    m_core->run({QStringLiteral("audio"), QStringLiteral("status"), QStringLiteral("--json")}, this, [this](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject status = QJsonDocument::fromJson(out).object();
        if (!status.isEmpty() && !running()) {
            m_clean->setChecked(status.value(QStringLiteral("clean")).toBool(true));
            m_transcribe->setChecked(status.value(QStringLiteral("transcribe")).toBool(true));
            m_summarize->setChecked(status.value(QStringLiteral("summarize")).toBool(true));
        }
    });
    updateButtons();
}

void AudioDialog::updateButtons()
{
    const bool busy = running();
    m_add->setEnabled(!busy);
    m_folder->setEnabled(!busy);
    m_remove->setEnabled(!busy && !m_table->selectedItems().isEmpty());
    m_start->setEnabled(!busy && m_table->rowCount() > 0);
    m_cancel->setEnabled(busy);
    for (auto *box : {m_clean, m_transcribe, m_summarize, m_trash}) {
        box->setEnabled(!busy);
    }
}

void AudioDialog::addFiles(const QStringList &files)
{
    for (const QString &file : files) {
        const QString path = QFileInfo(file).absoluteFilePath();
        if (!AudioExtensions.contains(QFileInfo(path).suffix().toLower())) {
            continue;
        }
        bool known = false;
        for (int row = 0; row < m_table->rowCount(); ++row) {
            known = known || m_table->item(row, Name)->data(Qt::UserRole).toString() == path;
        }
        if (known) {
            continue;
        }
        const int row = m_table->rowCount();
        m_table->insertRow(row);
        auto *item = new QTableWidgetItem(QFileInfo(path).fileName());
        item->setData(Qt::UserRole, path);
        item->setToolTip(path);
        m_table->setItem(row, Name, item);
        m_table->setItem(row, State, new QTableWidgetItem(Queued));
    }
    updateButtons();
}

void AudioDialog::chooseFiles()
{
    addFiles(QFileDialog::getOpenFileNames(this, QStringLiteral("Audios"), QDir::homePath(), QStringLiteral("Audio (*.m4a *.mp3 *.wav *.flac *.ogg *.opus *.aac *.wma *.mp4 *.aiff)")));
}

void AudioDialog::addFolderFiles()
{
    m_core->run({QStringLiteral("audio"), QStringLiteral("status"), QStringLiteral("--json")}, this, [this](int, const QByteArray &out, const QByteArray &) {
        const QString folder = QJsonDocument::fromJson(out).object().value(QStringLiteral("inputFolder")).toString();
        if (folder.isEmpty() || !QDir(folder).exists()) {
            QMessageBox::information(this, QStringLiteral("Audio"), QStringLiteral("No hay carpeta de entrada configurada (Configuración › Audio)."));
            return;
        }
        QStringList files;
        for (const QFileInfo &info : QDir(folder).entryInfoList(QDir::Files, QDir::Name)) {
            files << info.absoluteFilePath();
        }
        addFiles(files);
    });
}

void AudioDialog::removeSelected()
{
    QList<int> rows;
    for (const QModelIndex &index : m_table->selectionModel()->selectedRows()) {
        rows << index.row();
    }
    std::sort(rows.begin(), rows.end(), std::greater<int>());
    for (int row : rows) {
        m_table->removeRow(row);
    }
    updateButtons();
}

void AudioDialog::setState(int row, const QString &text)
{
    if (row >= 0 && row < m_table->rowCount()) {
        m_table->item(row, State)->setText(text);
    }
}

void AudioDialog::startQueue()
{
    for (int row = 0; row < m_table->rowCount(); ++row) {
        if (m_table->item(row, State)->text() != Queued) {
            setState(row, Queued); // a second run does the whole list again
        }
    }
    m_cancelled = false;
    startNext();
}

void AudioDialog::startNext()
{
    m_row = -1;
    for (int row = 0; row < m_table->rowCount(); ++row) {
        if (m_table->item(row, State)->text() == Queued) {
            m_row = row;
            break;
        }
    }
    if (m_row < 0 || m_cancelled) {
        m_step->setText(m_cancelled ? QStringLiteral("Cancelado: lo ya procesado está en el Inbox.") : QStringLiteral("Terminado: el resultado está en el Inbox."));
        m_bar->setValue(m_cancelled ? 0 : 1000);
        updateButtons();
        Q_EMIT finished();
        return;
    }
    QStringList arguments = {QStringLiteral("audio"), m_table->item(m_row, Name)->data(Qt::UserRole).toString(), QStringLiteral("--progress")};
    if (!m_clean->isChecked()) arguments << QStringLiteral("--no-clean");
    if (!m_transcribe->isChecked()) arguments << QStringLiteral("--no-transcribe");
    if (!m_summarize->isChecked()) arguments << QStringLiteral("--no-summary");
    if (m_trash->isChecked()) arguments << QStringLiteral("--trash-original");

    setState(m_row, QStringLiteral("Procesando…"));
    m_table->selectRow(m_row);
    m_bar->setValue(0);
    m_buffer.clear();
    m_step->setText(QStringLiteral("Empezando…"));
    m_process = m_core->spawn(arguments, this, true);
    m_process->setProcessChannelMode(QProcess::SeparateChannels);
    updateButtons();

    const int row = m_row;
    connect(m_process, &QProcess::readyReadStandardOutput, this, [this, row] {
        m_buffer += QString::fromUtf8(m_process->readAllStandardOutput());
        int newline;
        while ((newline = m_buffer.indexOf(QLatin1Char('\n'))) >= 0) {
            const QString line = m_buffer.left(newline).trimmed();
            m_buffer.remove(0, newline + 1);
            if (line.startsWith(QLatin1String("@progreso "))) {
                const QString body = line.mid(10);
                const double fraction = body.section(QLatin1Char('|'), 0, 0).toDouble();
                m_bar->setRange(0, fraction >= 0 ? 1000 : 0); // 0..0 is the busy animation
                if (fraction >= 0) {
                    m_bar->setValue(int(fraction * 1000));
                }
                m_step->setText(body.section(QLatin1Char('|'), 1));
            } else if (!line.isEmpty() && !line.startsWith(QLatin1Char('['))) {
                m_step->setText(line);
            }
        }
    });
    connect(m_process, &QProcess::finished, this, [this, row](int exitCode, QProcess::ExitStatus) {
        const QString errors = QString::fromUtf8(CoreClient::errorsOf(m_process)).trimmed();
        m_process->deleteLater();
        m_process = nullptr;
        m_bar->setRange(0, 1000);
        if (m_cancelled) {
            setState(row, QStringLiteral("Cancelado"));
        } else if (exitCode == 0) {
            setState(row, QStringLiteral("Hecho"));
        } else {
            setState(row, QStringLiteral("Falló"));
            m_table->item(row, State)->setToolTip(errors.section(QLatin1Char('\n'), -1));
            if (m_table->item(row, Name)) {
                m_table->item(row, Name)->setToolTip(errors);
            }
        }
        startNext();
    });
}

void AudioDialog::cancel()
{
    if (!m_process) {
        return;
    }
    m_cancelled = true;
    m_step->setText(QStringLiteral("Cancelando…"));
    // The core treats Ctrl+C as «stop and keep what is done»: the same signal
    ::kill(static_cast<pid_t>(m_process->processId()), SIGINT);
    QPointer<QProcess> process = m_process;
    QTimer::singleShot(8000, this, [process] {
        if (process) {
            process->kill(); // it did not stop by itself
        }
    });
}

AudioDialog::~AudioDialog()
{
    if (m_process) {
        // Destroyed while working: stop the core without letting its «finished» signal reach this half-deleted window
        disconnect(m_process, nullptr, this, nullptr);
        ::kill(static_cast<pid_t>(m_process->processId()), SIGINT);
        if (!m_process->waitForFinished(5000)) {
            m_process->kill();
            m_process->waitForFinished(2000);
        }
    }
}
