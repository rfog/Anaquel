#include "Dialogs.h"

#include "BasePicker.h"
#include "CoreClient.h"

#include <QCheckBox>
#include <QComboBox>
#include <QDateTime>
#include <QDesktopServices>
#include <QDialogButtonBox>
#include <QDir>
#include <QFile>
#include <QFileDialog>
#include <QFileInfo>
#include <QFontDatabase>
#include <QFormLayout>
#include <QHBoxLayout>
#include <QHeaderView>
#include <QJsonArray>
#include <QJsonDocument>
#include <QLabel>
#include <QLineEdit>
#include <QListWidget>
#include <QMessageBox>
#include <QPlainTextEdit>
#include <QProcess>
#include <QRegularExpression>
#include <QPushButton>
#include <QRadioButton>
#include <QTableWidget>
#include <QTabWidget>
#include <QTextBrowser>
#include <QTextStream>
#include <QTreeWidget>
#include <QUrl>
#include <QVBoxLayout>
#include <csignal>

QJsonObject parseJsonObject(const QByteArray &data)
{
    return QJsonDocument::fromJson(data).object();
}

namespace {
constexpr int PathRole = Qt::UserRole + 1;
constexpr int BaseRole = Qt::UserRole + 2;
constexpr int RelativeRole = Qt::UserRole + 3;

/// The last line a program wrote to its error output: where it says what went wrong.
QString lastLine(const QByteArray &text)
{
    const QStringList lines = QString::fromUtf8(text).split(QLatin1Char('\n'), Qt::SkipEmptyParts);
    return lines.isEmpty() ? QString() : lines.last().trimmed();
}

QString mb(qint64 bytes)
{
    return bytes < 1024 * 1024 ? QStringLiteral("%1 KB").arg(qMax<qint64>(1, bytes / 1024)) : QStringLiteral("%1 MB").arg(bytes / (1024 * 1024));
}
}

// ---------------- IndexesDialog ----------------

IndexesDialog::IndexesDialog(CoreClient *core, const QList<BaseInfo> &bases, QWidget *parent, const QString &onlyRoot)
    : QDialog(parent)
    , m_core(core)
    , m_bases(bases)
{
    setWindowTitle(QStringLiteral("Índices"));
    resize(760, 520);
    auto *layout = new QVBoxLayout(this);

    m_table = new QTableWidget(this);
    m_table->setColumnCount(3);
    m_table->setHorizontalHeaderLabels({QStringLiteral("Base"), QStringLiteral("Documentos"), QStringLiteral("Carpeta")});
    m_table->horizontalHeader()->setStretchLastSection(true);
    m_table->setSelectionBehavior(QAbstractItemView::SelectRows);
    m_table->setSelectionMode(QAbstractItemView::SingleSelection);
    m_table->setEditTriggers(QAbstractItemView::NoEditTriggers);
    fillTable();
    layout->addWidget(m_table, 1);

    auto *buttons = new QHBoxLayout;
    m_all = new QPushButton(QIcon::fromTheme(QStringLiteral("view-refresh")), QStringLiteral("Actualizar todos"), this);
    m_one = new QPushButton(QStringLiteral("Actualizar la seleccionada"), this);
    m_rebuild = new QPushButton(QIcon::fromTheme(QStringLiteral("edit-delete")), QStringLiteral("Reconstruir la seleccionada"), this);
    m_rebuild->setToolTip(QStringLiteral("Vacía el índice de esa base y lo vuelve a crear desde cero (para cuando algo no se encuentra bien)"));
    m_pause = new QPushButton(QIcon::fromTheme(QStringLiteral("media-playback-pause")), QStringLiteral("Pausar"), this);
    m_pause->setEnabled(false);
    m_pause->setToolTip(QStringLiteral("Lo ya hecho queda guardado y se puede continuar luego"));
    buttons->addWidget(m_all);
    buttons->addWidget(m_one);
    buttons->addWidget(m_rebuild);
    buttons->addWidget(m_pause);
    buttons->addStretch();
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    buttons->addWidget(close);
    layout->addLayout(buttons);

    m_progress = new QLabel(QStringLiteral("Los nombres se indexan primero, para buscar por nombre enseguida; el contenido va después."), this);
    m_progress->setWordWrap(true);
    layout->addWidget(m_progress);
    m_log = new QPlainTextEdit(this);
    m_log->setReadOnly(true);
    m_log->setFont(QFontDatabase::systemFont(QFontDatabase::FixedFont));
    m_log->setMaximumBlockCount(500);
    layout->addWidget(m_log, 1);

    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    connect(m_all, &QPushButton::clicked, this, [this] { run({QStringLiteral("index"), QStringLiteral("--known"), QStringLiteral("--names-first")}); });
    connect(m_one, &QPushButton::clicked, this, [this] {
        const int row = m_table->currentRow();
        if (row < 0) {
            m_progress->setText(QStringLiteral("Elige primero una base de la lista."));
            return;
        }
        run({QStringLiteral("index"), QStringLiteral("--base"), m_table->item(row, 0)->data(PathRole).toString(), QStringLiteral("--names-first")});
    });
    connect(m_rebuild, &QPushButton::clicked, this, [this] {
        const int row = m_table->currentRow();
        if (row < 0) {
            m_progress->setText(QStringLiteral("Elige primero una base de la lista."));
            return;
        }
        if (QMessageBox::question(this, windowTitle(), QStringLiteral("¿Reconstruir el índice de «%1» desde cero?\nEn una base de la nube vuelve a leer todos sus ficheros.").arg(m_table->item(row, 0)->text())) != QMessageBox::Yes) {
            return;
        }
        run({QStringLiteral("index"), QStringLiteral("--base"), m_table->item(row, 0)->data(PathRole).toString(), QStringLiteral("--rebuild"), QStringLiteral("--names-first")});
    });
    connect(m_pause, &QPushButton::clicked, this, &IndexesDialog::pause);

    if (!onlyRoot.isEmpty()) {
        QMetaObject::invokeMethod(this, [this, onlyRoot] { run({QStringLiteral("index"), QStringLiteral("--base"), onlyRoot, QStringLiteral("--names-first")}); }, Qt::QueuedConnection);
    }
}

void IndexesDialog::fillTable()
{
    const QString selected = m_table->currentRow() >= 0 && m_table->item(m_table->currentRow(), 0) ? m_table->item(m_table->currentRow(), 0)->data(PathRole).toString() : QString();
    m_table->setRowCount(0);
    for (const BaseInfo &base : std::as_const(m_bases)) {
        const int row = m_table->rowCount();
        m_table->insertRow(row);
        m_table->setItem(row, 0, new QTableWidgetItem(base.name));
        m_table->setItem(row, 1, new QTableWidgetItem(base.indexed ? QString::number(base.documents) : QStringLiteral("sin índice")));
        m_table->setItem(row, 2, new QTableWidgetItem(base.root));
        m_table->item(row, 0)->setData(PathRole, base.root);
        if (base.root == selected) {
            m_table->selectRow(row);
        }
    }
}

void IndexesDialog::refreshBases()
{
    m_core->run({QStringLiteral("where"), QStringLiteral("--json")}, this, [this](int exitCode, const QByteArray &out, const QByteArray &) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (exitCode != 0 || reply.isEmpty()) {
            return;
        }
        QList<BaseInfo> bases;
        for (const auto &value : reply.value(QStringLiteral("bases")).toArray()) {
            const QJsonObject object = value.toObject();
            BaseInfo base;
            base.name = object.value(QStringLiteral("name")).toString();
            base.root = object.value(QStringLiteral("root")).toString();
            base.exists = object.value(QStringLiteral("exists")).toBool();
            base.indexed = object.value(QStringLiteral("indexed")).toBool();
            base.isInbox = object.value(QStringLiteral("isInbox")).toBool();
            base.documents = object.value(QStringLiteral("documents")).toInt();
            bases << base;
        }
        m_bases = bases;
        fillTable();
    });
}

void IndexesDialog::run(const QStringList &arguments)
{
    if (m_process) {
        return;
    }
    m_all->setEnabled(false);
    m_one->setEnabled(false);
    m_rebuild->setEnabled(false);
    m_pause->setEnabled(true);
    m_log->clear();
    m_progress->setText(QStringLiteral("Empezando…"));

    m_process = m_core->spawn(arguments, this);
    connect(m_process, &QProcess::readyReadStandardError, this, &IndexesDialog::readProgress);
    connect(m_process, &QProcess::readyReadStandardOutput, this, [this] {
        m_log->appendPlainText(QString::fromUtf8(m_process->readAllStandardOutput()).trimmed());
    });
    connect(m_process, &QProcess::finished, this, [this](int exitCode, QProcess::ExitStatus) {
        readProgress();
        m_progress->setText(exitCode == 130 ? QStringLiteral("En pausa: lo hecho está guardado; vuelve a actualizar para continuar.")
                                            : exitCode == 0 ? QStringLiteral("Terminado.") : QStringLiteral("Terminó con avisos (código %1).").arg(exitCode));
        m_process->deleteLater();
        m_process = nullptr;
        m_all->setEnabled(true);
        m_one->setEnabled(true);
        m_rebuild->setEnabled(true);
        m_pause->setEnabled(false);
        refreshBases(); // the list above shows what the update just did (a first index, new counts)
        Q_EMIT indexesChanged();
    });
}

/// The core repaints one progress line with carriage returns: the last one is where the update is now.
void IndexesDialog::readProgress()
{
    if (!m_process) {
        return;
    }
    QString text = QString::fromUtf8(m_process->readAllStandardError());
    text.replace(QLatin1Char('\r'), QLatin1Char('\n'));
    const QStringList lines = text.split(QLatin1Char('\n'), Qt::SkipEmptyParts);
    for (auto it = lines.crbegin(); it != lines.crend(); ++it) {
        if (!it->trimmed().isEmpty()) {
            m_progress->setText(it->trimmed());
            break;
        }
    }
}

void IndexesDialog::pause()
{
    if (m_process) {
        ::kill(static_cast<pid_t>(m_process->processId()), SIGINT); // the core stops at the next file and keeps what it has done
        m_progress->setText(QStringLiteral("Pausando…"));
    }
}

// ---------------- AskDialog ----------------

AskDialog::AskDialog(CoreClient *core, const QStringList &selectedFiles, const QString &inbox, QWidget *parent)
    : QDialog(parent)
    , m_core(core)
    , m_files(selectedFiles)
    , m_inbox(inbox)
{
    setWindowTitle(selectedFiles.isEmpty() ? QStringLiteral("Preguntar a tus documentos (todos los índices)")
                                           : QStringLiteral("Preguntar a la selección (%1 fichero(s))").arg(selectedFiles.size()));
    resize(780, 640);
    auto *layout = new QVBoxLayout(this);

    auto *scope = new QHBoxLayout;
    m_everything = new QRadioButton(QStringLiteral("En los índices elegidos"), this);
    m_selection = new QRadioButton(QStringLiteral("Solo en los %1 fichero(s) seleccionados").arg(m_files.size()), this);
    m_selection->setEnabled(!m_files.isEmpty());
    (m_files.isEmpty() ? m_everything : m_selection)->setChecked(true);
    scope->addWidget(m_everything);
    scope->addWidget(m_selection);
    scope->addStretch();
    layout->addLayout(scope);
    m_bases = new BasePicker(core, QStringLiteral("ask"), true, true, this);
    layout->addWidget(m_bases);
    m_bases->setVisible(m_everything->isChecked());
    connect(m_everything, &QRadioButton::toggled, m_bases, &QWidget::setVisible);

    auto *row = new QHBoxLayout;
    m_question = new QLineEdit(this);
    m_question->setPlaceholderText(QStringLiteral("¿Qué quieres saber? La IA responde solo con extractos de tus documentos y cita las fuentes."));
    m_askButton = new QPushButton(QIcon::fromTheme(QStringLiteral("dialog-question")), QStringLiteral("Preguntar"), this);
    m_askButton->setDefault(true);
    row->addWidget(m_question, 1);
    row->addWidget(m_askButton);
    layout->addLayout(row);

    m_status = new QLabel(this);
    m_status->setWordWrap(true);
    layout->addWidget(m_status);
    m_answer = new QTextBrowser(this);
    m_answer->setOpenLinks(false);
    layout->addWidget(m_answer, 3);
    layout->addWidget(new QLabel(QStringLiteral("Fuentes (doble clic para abrir):"), this));
    m_sources = new QListWidget(this);
    layout->addWidget(m_sources, 1);

    auto *bottom = new QHBoxLayout;
    m_saveButton = new QPushButton(QIcon::fromTheme(QStringLiteral("document-save")), QStringLiteral("Guardar en el Inbox"), this);
    m_saveButton->setEnabled(false);
    bottom->addWidget(m_saveButton);
    bottom->addStretch();
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    bottom->addWidget(close);
    layout->addLayout(bottom);

    connect(m_askButton, &QPushButton::clicked, this, &AskDialog::ask);
    connect(m_question, &QLineEdit::returnPressed, this, &AskDialog::ask);
    connect(m_saveButton, &QPushButton::clicked, this, &AskDialog::saveToInbox);
    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    connect(m_sources, &QListWidget::itemActivated, this, [](QListWidgetItem *item) {
        QDesktopServices::openUrl(QUrl::fromLocalFile(item->data(PathRole).toString()));
    });
    m_question->setFocus();
}

void AskDialog::askNow(const QString &question)
{
    m_question->setText(question);
    ask();
}

void AskDialog::ask()
{
    const QString question = m_question->text().trimmed();
    if (question.isEmpty() || !m_askButton->isEnabled()) {
        return;
    }
    QStringList arguments = {QStringLiteral("ask"), question, QStringLiteral("--json")};
    if (m_selection->isChecked()) {
        for (const QString &file : std::as_const(m_files)) {
            arguments << QStringLiteral("--file") << file;
        }
    } else {
        if (!m_bases->anySelected()) {
            m_status->setText(QStringLiteral("Marca al menos una base donde buscar."));
            return;
        }
        arguments += m_bases->nameArguments();
    }
    m_askButton->setEnabled(false);
    m_saveButton->setEnabled(false);
    m_sources->clear();
    m_answer->clear();
    m_status->setText(m_selection->isChecked() ? QStringLiteral("Pensando… solo con los %1 fichero(s) elegidos (puede tardar un minuto)").arg(m_files.size())
                                               : m_bases->allSelected() ? QStringLiteral("Pensando… buscando en todos los índices (puede tardar un minuto)") : QStringLiteral("Pensando… buscando en %1 base(s) (puede tardar un minuto)").arg(m_bases->selectedNames().size()));

    m_core->run(arguments, this, [this, question](int exitCode, const QByteArray &out, const QByteArray &err) {
        m_askButton->setEnabled(true);
        const QJsonObject reply = parseJsonObject(out);
        if (exitCode != 0 || reply.isEmpty()) {
            m_status->setText(lastLine(err).isEmpty() ? QStringLiteral("No se pudo responder.") : lastLine(err));
            return;
        }
        m_lastQuestion = question;
        m_lastAnswer = reply.value(QStringLiteral("answer")).toString();
        m_lastSources.clear();
        m_answer->setMarkdown(m_lastAnswer);
        for (const auto &value : reply.value(QStringLiteral("sources")).toArray()) {
            const QJsonObject source = value.toObject();
            auto *item = new QListWidgetItem(QStringLiteral("[%1] %2").arg(source.value(QStringLiteral("number")).toInt()).arg(source.value(QStringLiteral("name")).toString()), m_sources);
            item->setData(PathRole, source.value(QStringLiteral("path")).toString());
            item->setToolTip(source.value(QStringLiteral("path")).toString());
            m_lastSources << item->text() + QStringLiteral(" — `") + source.value(QStringLiteral("path")).toString() + QStringLiteral("`");
        }
        m_status->setText(QStringLiteral("Buscado: ") + reply.value(QStringLiteral("searched")).toString());
        m_saveButton->setEnabled(true);
    });
}

/// The answer as a note (the question, the answer and the documents it came from), straight to the Inbox, as the Windows app does.
void AskDialog::saveToInbox()
{
    QDir().mkpath(m_inbox);
    QString name = m_lastQuestion.left(60);
    name.replace(QRegularExpression(QStringLiteral("[\\\\/:*?\"<>|]")), QStringLiteral("_"));
    QString path = m_inbox + QStringLiteral("/Pregunta - ") + name + QStringLiteral(".md");
    for (int n = 2; QFileInfo::exists(path); ++n) {
        path = m_inbox + QStringLiteral("/Pregunta - ") + name + QStringLiteral(" (%1).md").arg(n);
    }
    QFile file(path);
    if (!file.open(QIODevice::WriteOnly)) {
        m_status->setText(QStringLiteral("No se pudo guardar en el Inbox."));
        return;
    }
    QTextStream out(&file);
    out << "---\npregunta: " << m_lastQuestion << "\ngenerado: " << QDateTime::currentDateTime().toString(QStringLiteral("yyyy-MM-dd HH:mm")) << "\n---\n\n# " << m_lastQuestion
        << "\n\n" << m_lastAnswer << "\n\n## Fuentes\n\n";
    for (const QString &source : std::as_const(m_lastSources)) {
        out << "- " << source << "\n";
    }
    m_status->setText(QStringLiteral("Guardado en el Inbox: ") + QFileInfo(path).fileName());
}

// ---------------- VerifyDialog ----------------

VerifyDialog::VerifyDialog(CoreClient *core, QWidget *parent)
    : QDialog(parent)
    , m_core(core)
{
    setWindowTitle(QStringLiteral("Verificar ficheros"));
    resize(820, 520);
    auto *layout = new QVBoxLayout(this);
    auto *help = new QLabel(QStringLiteral("Compara cada base con el estado guardado la última vez (nombre, tamaño y fecha) y lista lo nuevo, lo cambiado y lo borrado. "
                                           "«Aceptar» da los cambios por vistos para que dejen de salir."), this);
    help->setWordWrap(true);
    layout->addWidget(help);
    m_bases = new BasePicker(core, QStringLiteral("verify"), false, false, this);
    layout->addWidget(m_bases);

    m_tree = new QTreeWidget(this);
    m_tree->setHeaderLabels({QStringLiteral("Base"), QStringLiteral("Cambio"), QStringLiteral("Fichero"), QStringLiteral("Detalle")});
    m_tree->setRootIsDecorated(false);
    m_tree->setAlternatingRowColors(true);
    m_tree->header()->setSectionResizeMode(2, QHeaderView::Stretch);
    layout->addWidget(m_tree, 1);

    m_status = new QLabel(this);
    layout->addWidget(m_status);
    auto *buttons = new QHBoxLayout;
    m_verify = new QPushButton(QIcon::fromTheme(QStringLiteral("view-refresh")), QStringLiteral("Verificar"), this);
    m_accept = new QPushButton(QIcon::fromTheme(QStringLiteral("dialog-ok-apply")), QStringLiteral("Aceptar los cambios"), this);
    m_accept->setEnabled(false);
    buttons->addWidget(m_verify);
    buttons->addWidget(m_accept);
    buttons->addStretch();
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    buttons->addWidget(close);
    layout->addLayout(buttons);

    connect(m_verify, &QPushButton::clicked, this, [this] { verify(false); });
    connect(m_accept, &QPushButton::clicked, this, [this] { verify(true); });
    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    connect(m_bases, &BasePicker::selectionChanged, this, [this] { m_verify->setEnabled(m_bases->anySelected()); });
    m_status->setText(QStringLiteral("Elige las bases y pulsa Verificar: en una base grande o en la nube recorrerla puede tardar."));
}

void VerifyDialog::verify(bool accept)
{
    m_verify->setEnabled(false);
    m_accept->setEnabled(false);
    m_status->setText(QStringLiteral("Recorriendo las bases… (en una base de la nube puede tardar)"));
    if (!m_bases->anySelected()) {
        m_status->setText(QStringLiteral("Marca al menos una base."));
        return;
    }
    QStringList arguments = {QStringLiteral("verify"), QStringLiteral("--json"), QStringLiteral("--max"), QStringLiteral("5000")};
    for (const QString &root : m_bases->selectedRoots()) {
        arguments << QStringLiteral("--base") << root;
    }
    if (accept) {
        arguments << QStringLiteral("--accept");
    }
    m_core->run(arguments, this, [this, accept](int exitCode, const QByteArray &out, const QByteArray &err) {
        m_verify->setEnabled(true);
        const QJsonObject reply = parseJsonObject(out);
        if (exitCode != 0 && reply.isEmpty()) {
            m_status->setText(lastLine(err));
            return;
        }
        m_tree->clear();
        int changes = 0;
        QStringList firstTime;
        for (const auto &value : reply.value(QStringLiteral("bases")).toArray()) {
            const QJsonObject base = value.toObject();
            const QString name = base.value(QStringLiteral("name")).toString();
            if (base.value(QStringLiteral("baseline")).toBool()) {
                firstTime << name;
            }
            for (const auto &c : base.value(QStringLiteral("changes")).toArray()) {
                const QJsonObject change = c.toObject();
                new QTreeWidgetItem(m_tree, {name, change.value(QStringLiteral("kind")).toString(), change.value(QStringLiteral("relative")).toString(), change.value(QStringLiteral("detail")).toString()});
                ++changes;
            }
        }
        QString message = changes == 0 ? QStringLiteral("Sin cambios.") : QStringLiteral("%1 cambio(s).").arg(changes);
        if (!firstTime.isEmpty()) {
            message += QStringLiteral(" Primera verificación de: %1 (se guardó su estado inicial).").arg(firstTime.join(QStringLiteral(", ")));
        }
        if (accept && changes > 0) {
            message += QStringLiteral(" Aceptados: dejarán de salir.");
        }
        m_status->setText(message);
        m_accept->setEnabled(changes > 0 && !accept);
    });
}

// ---------------- DuplicatesDialog ----------------

DuplicatesDialog::DuplicatesDialog(CoreClient *core, QWidget *parent)
    : QDialog(parent)
    , m_core(core)
{
    setWindowTitle(QStringLiteral("Duplicados"));
    resize(860, 560);
    auto *layout = new QVBoxLayout(this);

    m_bases = new BasePicker(core, QStringLiteral("dups"), true, true, this);
    layout->addWidget(m_bases);
    auto *top = new QHBoxLayout;
    top->addWidget(new QLabel(QStringLiteral("Conservar la copia:"), this));
    m_rule = new QComboBox(this);
    m_rule->addItem(QStringLiteral("más antigua"), QStringLiteral("oldest"));
    m_rule->addItem(QStringLiteral("más reciente"), QStringLiteral("newest"));
    m_rule->addItem(QStringLiteral("de ruta más corta"), QStringLiteral("shortest"));
    top->addWidget(m_rule);
    auto *reload = new QPushButton(QIcon::fromTheme(QStringLiteral("view-refresh")), QStringLiteral("Buscar"), this);
    top->addWidget(reload);
    top->addSpacing(18);
    top->addWidget(new QLabel(QStringLiteral("Casi iguales (mismo texto, otro formato o escaneo):"), this));
    auto *nearLevel = new QComboBox(this);
    nearLevel->addItem(QStringLiteral("muy parecidos (85 %)"), 0.85);
    nearLevel->addItem(QStringLiteral("parecidos (65 %)"), 0.65);
    nearLevel->addItem(QStringLiteral("algo parecidos (40 %)"), 0.40);
    nearLevel->setCurrentIndex(1);
    top->addWidget(nearLevel);
    auto *nearButton = new QPushButton(QIcon::fromTheme(QStringLiteral("edit-find")), QStringLiteral("Buscar casi iguales"), this);
    nearButton->setToolTip(QStringLiteral("Compara el texto de los documentos por su huella (no lee los ficheros); nunca se borra nada desde aquí"));
    top->addWidget(nearButton);
    top->addStretch();
    layout->addLayout(top);

    m_tree = new QTreeWidget(this);
    m_tree->setHeaderLabels({QStringLiteral("Fichero"), QStringLiteral("Base"), QStringLiteral("Fecha")});
    m_tree->header()->setSectionResizeMode(0, QHeaderView::Stretch);
    m_tree->setAlternatingRowColors(true);
    layout->addWidget(m_tree, 1);

    m_status = new QLabel(this);
    layout->addWidget(m_status);
    auto *buttons = new QHBoxLayout;
    m_trash = new QPushButton(QIcon::fromTheme(QStringLiteral("user-trash")), QStringLiteral("Mandar los sobrantes a la papelera"), this);
    m_trash->setEnabled(false);
    m_allow = new QPushButton(QStringLiteral("Duplicado permitido"), this);
    m_allow->setToolTip(QStringLiteral("Marca el fichero elegido como una copia que se quiere (versiones de un artículo, por ejemplo): se deja en paz"));
    m_allow->setEnabled(false);
    buttons->addWidget(m_trash);
    buttons->addWidget(m_allow);
    buttons->addStretch();
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    buttons->addWidget(close);
    layout->addLayout(buttons);

    connect(reload, &QPushButton::clicked, this, &DuplicatesDialog::load);
    connect(nearButton, &QPushButton::clicked, this, [this, nearLevel] {
        if (!m_bases->anySelected()) {
            m_status->setText(QStringLiteral("Marca al menos una base."));
            return;
        }
        m_status->setText(QStringLiteral("Comparando el texto de los documentos… (la primera vez tarda; luego se guarda lo calculado)"));
        m_trash->setEnabled(false);
        m_core->run(QStringList{QStringLiteral("near-duplicates"), QStringLiteral("--json"), QStringLiteral("--threshold"), QString::number(nearLevel->currentData().toDouble())} + m_bases->nameArguments(), this,
                    [this](int exitCode, const QByteArray &out, const QByteArray &err) {
                        const QJsonObject reply = parseJsonObject(out);
                        if (exitCode != 0 || reply.isEmpty()) {
                            m_status->setText(lastLine(err));
                            return;
                        }
                        m_tree->clear();
                        const auto groups = reply.value(QStringLiteral("groups")).toArray();
                        for (const auto &g : groups) {
                            const auto files = g.toArray();
                            auto *top = new QTreeWidgetItem(m_tree, {QStringLiteral("%1 documentos casi iguales").arg(files.size()), QString(), QString()});
                            for (const auto &f : files) {
                                const QJsonObject file = f.toObject();
                                auto *item = new QTreeWidgetItem(top, {QStringLiteral("%1 %   %2").arg(qRound(file.value(QStringLiteral("similarity")).toDouble() * 100)).arg(file.value(QStringLiteral("relative")).toString()),
                                                                        file.value(QStringLiteral("index")).toString(), mb(static_cast<qint64>(file.value(QStringLiteral("size")).toDouble()))});
                                item->setToolTip(0, file.value(QStringLiteral("path")).toString());
                            }
                            top->setExpanded(true);
                        }
                        m_status->setText(groups.isEmpty() ? QStringLiteral("No hay documentos casi iguales con ese parecido.") : QStringLiteral("%1 grupo(s) de documentos casi iguales (doble clic abre el fichero).").arg(groups.size()));
                    });
    });
    connect(m_tree, &QTreeWidget::itemActivated, this, [](QTreeWidgetItem *item) {
        if (item && item->parent() && !item->toolTip(0).isEmpty()) {
            QDesktopServices::openUrl(QUrl::fromLocalFile(item->toolTip(0)));
        }
    });
    connect(m_trash, &QPushButton::clicked, this, &DuplicatesDialog::trashExtras);
    connect(m_allow, &QPushButton::clicked, this, &DuplicatesDialog::allowSelected);
    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    connect(m_tree, &QTreeWidget::currentItemChanged, this, [this](QTreeWidgetItem *item) { m_allow->setEnabled(item && item->parent()); });
    connect(m_bases, &BasePicker::selectionChanged, this, [this, reload, nearButton] { reload->setEnabled(m_bases->anySelected()); nearButton->setEnabled(m_bases->anySelected()); });
    m_status->setText(QStringLiteral("Elige las bases y pulsa Buscar: compara lo que ya guardan los índices, sin leer los ficheros."));
}

void DuplicatesDialog::load()
{
    if (!m_bases->anySelected()) {
        m_status->setText(QStringLiteral("Marca al menos una base."));
        return;
    }
    m_status->setText(QStringLiteral("Buscando copias en los índices…"));
    m_trash->setEnabled(false);
    m_core->run(QStringList{QStringLiteral("dups"), QStringLiteral("--json"), QStringLiteral("--keep"), m_rule->currentData().toString(), QStringLiteral("--min-kb"), QStringLiteral("1")} + m_bases->nameArguments(), this,
                [this](int exitCode, const QByteArray &out, const QByteArray &err) {
                    const QJsonObject reply = parseJsonObject(out);
                    if (exitCode != 0 || reply.isEmpty()) {
                        m_status->setText(lastLine(err));
                        return;
                    }
                    m_tree->clear();
                    const auto groups = reply.value(QStringLiteral("groups")).toArray();
                    for (const auto &g : groups) {
                        const QJsonObject group = g.toObject();
                        const auto files = group.value(QStringLiteral("files")).toArray();
                        auto *top = new QTreeWidgetItem(m_tree, {QStringLiteral("%1 copias de %2").arg(files.size()).arg(mb(static_cast<qint64>(group.value(QStringLiteral("size")).toDouble()))), QString(), QString()});
                        for (const auto &f : files) {
                            const QJsonObject file = f.toObject();
                            const qint64 ticks = static_cast<qint64>(file.value(QStringLiteral("ticks")).toDouble());
                            // .NET ticks (100 ns since year 1) to a date
                            const QDateTime when = QDateTime::fromMSecsSinceEpoch((ticks - 621355968000000000LL) / 10000);
                            auto *item = new QTreeWidgetItem(top, {(file.value(QStringLiteral("keep")).toBool() ? QStringLiteral("conservar  ") : QStringLiteral("sobra         ")) + file.value(QStringLiteral("relative")).toString(),
                                                                    file.value(QStringLiteral("index")).toString(), when.toString(QStringLiteral("yyyy-MM-dd"))});
                            item->setToolTip(0, file.value(QStringLiteral("path")).toString());
                            item->setData(0, BaseRole, file.value(QStringLiteral("index")).toString());
                            item->setData(0, RelativeRole, file.value(QStringLiteral("relative")).toString());
                            if (file.value(QStringLiteral("keep")).toBool()) {
                                item->setForeground(0, palette().color(QPalette::Disabled, QPalette::Text));
                            }
                        }
                        top->setExpanded(true);
                    }
                    m_status->setText(groups.isEmpty() ? QStringLiteral("No hay duplicados.")
                                                      : QStringLiteral("%1 grupo(s); sobran %2.").arg(groups.size()).arg(mb(static_cast<qint64>(reply.value(QStringLiteral("wasted")).toDouble()))));
                    m_trash->setEnabled(!groups.isEmpty());
                });
}

void DuplicatesDialog::trashExtras()
{
    if (QMessageBox::question(this, windowTitle(), QStringLiteral("¿Mandar a la papelera todas las copias que sobran?\nEn cada grupo se conserva una (la %1) y no se toca ningún fichero que haya cambiado desde que se indexó.")
                                                      .arg(m_rule->currentText())) != QMessageBox::Yes) {
        return;
    }
    m_trash->setEnabled(false);
    m_status->setText(QStringLiteral("Mandando a la papelera…"));
    m_core->run(QStringList{QStringLiteral("dups"), QStringLiteral("--trash"), QStringLiteral("--keep"), m_rule->currentData().toString(), QStringLiteral("--min-kb"), QStringLiteral("1")} + m_bases->nameArguments(), this,
                [this](int, const QByteArray &out, const QByteArray &) {
                    const QStringList lines = QString::fromUtf8(out).split(QLatin1Char('\n'), Qt::SkipEmptyParts);
                    const QString summary = lines.isEmpty() ? QString() : lines.last().trimmed();
                    load();
                    Q_EMIT filesChanged();
                    m_status->setText(summary);
                });
}

void DuplicatesDialog::allowSelected()
{
    QTreeWidgetItem *item = m_tree->currentItem();
    if (!item || !item->parent()) {
        return;
    }
    m_core->run({QStringLiteral("dups-allow"), QStringLiteral("--base"), item->data(0, BaseRole).toString(), item->data(0, RelativeRole).toString()}, this,
                [this](int, const QByteArray &, const QByteArray &) { load(); });
}

// ---------------- WebCaptureDialog ----------------

WebCaptureDialog::WebCaptureDialog(CoreClient *core, QWidget *parent)
    : QDialog(parent)
    , m_core(core)
{
    setWindowTitle(QStringLiteral("Captura web"));
    resize(560, 200);
    auto *layout = new QVBoxLayout(this);
    layout->addWidget(new QLabel(QStringLiteral("Guarda una página web, ya limpia, en el Inbox:"), this));
    m_url = new QLineEdit(this);
    m_url->setPlaceholderText(QStringLiteral("https://…"));
    layout->addWidget(m_url);
    auto *kinds = new QHBoxLayout;
    m_pdf = new QCheckBox(QStringLiteral("PDF"), this);
    m_pdf->setChecked(true);
    m_markdown = new QCheckBox(QStringLiteral("Markdown"), this);
    m_markdown->setChecked(true);
    kinds->addWidget(m_pdf);
    kinds->addWidget(m_markdown);
    kinds->addStretch();
    layout->addLayout(kinds);
    m_status = new QLabel(this);
    m_status->setWordWrap(true);
    layout->addWidget(m_status);
    auto *buttons = new QHBoxLayout;
    m_go = new QPushButton(QIcon::fromTheme(QStringLiteral("download")), QStringLiteral("Capturar"), this);
    m_go->setDefault(true);
    buttons->addStretch();
    buttons->addWidget(m_go);
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    buttons->addWidget(close);
    layout->addLayout(buttons);

    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    connect(m_url, &QLineEdit::returnPressed, m_go, &QPushButton::click);
    connect(m_go, &QPushButton::clicked, this, [this] {
        const QString url = m_url->text().trimmed();
        if (url.isEmpty() || (!m_pdf->isChecked() && !m_markdown->isChecked())) {
            m_status->setText(QStringLiteral("Escribe la dirección y marca al menos PDF o Markdown."));
            return;
        }
        QStringList arguments = {QStringLiteral("capture"), url};
        if (m_pdf->isChecked()) {
            arguments << QStringLiteral("--pdf");
        }
        if (m_markdown->isChecked()) {
            arguments << QStringLiteral("--md");
        }
        m_go->setEnabled(false);
        m_status->setText(QStringLiteral("Descargando y creando…"));
        m_core->run(arguments, this, [this](int exitCode, const QByteArray &out, const QByteArray &err) {
            m_go->setEnabled(true);
            if (exitCode != 0) {
                m_status->setText(lastLine(err).isEmpty() ? QStringLiteral("No se pudo capturar la página.") : lastLine(err));
                return;
            }
            QStringList saved;
            for (const QString &line : QString::fromUtf8(out).split(QLatin1Char('\n'), Qt::SkipEmptyParts)) {
                if (line.startsWith(QLatin1String("PDF:")) || line.startsWith(QLatin1String("Markdown:"))) {
                    saved << QFileInfo(line.section(QLatin1Char(':'), 1).trimmed().section(QStringLiteral("  ("), 0, 0)).fileName();
                }
            }
            m_status->setText(QStringLiteral("Guardado en el Inbox: ") + saved.join(QStringLiteral(", ")));
            Q_EMIT captured();
        });
    });
    m_url->setFocus();
}

// ---------------- SettingsDialog ----------------

SettingsDialog::SettingsDialog(CoreClient *core, QWidget *parent)
    : QDialog(parent)
    , m_core(core)
{
    setWindowTitle(QStringLiteral("Configuración"));
    resize(760, 620);
    auto *layout = new QVBoxLayout(this);
    auto *tabs = new QTabWidget(this);
    layout->addWidget(tabs, 1);

    // --- IA ---
    auto *ai = new QWidget(this);
    auto *aiLayout = new QVBoxLayout(ai);
    auto *form = new QFormLayout;
    m_provider = new QComboBox(ai);
    m_provider->addItem(QStringLiteral("LM Studio (local, o cualquier servidor compatible con OpenAI)"), QStringLiteral("LmStudio"));
    m_provider->addItem(QStringLiteral("Gemini"), QStringLiteral("Gemini"));
    m_provider->addItem(QStringLiteral("Claude"), QStringLiteral("Claude"));
    m_url = new QLineEdit(ai);
    m_model = new QComboBox(ai);
    m_model->setEditable(true);
    auto *modelRow = new QHBoxLayout;
    modelRow->addWidget(m_model, 1);
    auto *list = new QPushButton(QStringLiteral("Listar modelos"), ai);
    modelRow->addWidget(list);
    m_language = new QLineEdit(ai);
    m_key = new QLineEdit(ai);
    m_key->setEchoMode(QLineEdit::Password);
    m_key->setPlaceholderText(QStringLiteral("clave de API (se guarda en el llavero del escritorio)"));
    m_keyState = new QLabel(ai);
    auto *keyRow = new QHBoxLayout;
    keyRow->addWidget(m_key, 1);
    auto *keySave = new QPushButton(QStringLiteral("Guardar clave"), ai);
    auto *keyRemove = new QPushButton(QStringLiteral("Quitar"), ai);
    keyRow->addWidget(keySave);
    keyRow->addWidget(keyRemove);
    form->addRow(QStringLiteral("Proveedor:"), m_provider);
    form->addRow(QStringLiteral("Dirección (LM Studio):"), m_url);
    form->addRow(QStringLiteral("Modelo:"), modelRow);
    form->addRow(QStringLiteral("Idioma de los resúmenes:"), m_language);
    form->addRow(QStringLiteral("Clave:"), keyRow);
    form->addRow(QString(), m_keyState);
    aiLayout->addLayout(form);
    m_aiStatus = new QLabel(ai);
    m_aiStatus->setWordWrap(true);
    aiLayout->addWidget(m_aiStatus);
    auto *aiButtons = new QHBoxLayout;
    auto *test = new QPushButton(QStringLiteral("Probar la conexión"), ai);
    auto *saveAi = new QPushButton(QIcon::fromTheme(QStringLiteral("document-save")), QStringLiteral("Guardar"), ai);
    aiButtons->addWidget(test);
    aiButtons->addStretch();
    aiButtons->addWidget(saveAi);
    aiLayout->addLayout(aiButtons);
    aiLayout->addStretch();
    tabs->addTab(ai, QStringLiteral("IA"));

    // --- Monitor ---
    auto *monitor = new QWidget(this);
    auto *monitorLayout = new QVBoxLayout(monitor);
    monitorLayout->addWidget(new QLabel(QStringLiteral("Lo que llegue a esta carpeta (descargas, por ejemplo) se mueve solo al Inbox, y las reglas automáticas se aplican a lo que llegue al Inbox."), monitor));
    static_cast<QLabel *>(monitorLayout->itemAt(0)->widget())->setWordWrap(true);
    m_watch = new QLabel(monitor);
    m_watch->setTextInteractionFlags(Qt::TextSelectableByMouse);
    monitorLayout->addWidget(m_watch);
    auto *monitorButtons = new QHBoxLayout;
    auto *choose = new QPushButton(QStringLiteral("Elegir carpeta…"), monitor);
    auto *clear = new QPushButton(QStringLiteral("Quitar"), monitor);
    monitorButtons->addWidget(choose);
    monitorButtons->addWidget(clear);
    monitorButtons->addStretch();
    monitorLayout->addLayout(monitorButtons);
    monitorLayout->addStretch();
    tabs->addTab(monitor, QStringLiteral("Monitor"));

    // --- Audio ---
    auto *audio = new QWidget(this);
    auto *audioLayout = new QVBoxLayout(audio);
    auto *audioForm = new QFormLayout;
    m_audioInput = new QLineEdit(audio);
    m_audioProcessed = new QLineEdit(audio);
    m_clean = new QCheckBox(QStringLiteral("Limpiar el ruido (DeepFilterNet)"), audio);
    m_transcribe = new QCheckBox(QStringLiteral("Transcribir (Whisper)"), audio);
    m_summarize = new QCheckBox(QStringLiteral("Resumir con la IA"), audio);
    auto folderRow = [this, audio](QLineEdit *edit, const QString &title) {
        auto *row = new QHBoxLayout;
        auto *browse = new QPushButton(QIcon::fromTheme(QStringLiteral("folder-open")), QStringLiteral("Elegir…"), audio);
        auto *clearButton = new QPushButton(QStringLiteral("Quitar"), audio);
        row->addWidget(edit, 1);
        row->addWidget(browse);
        row->addWidget(clearButton);
        connect(browse, &QPushButton::clicked, this, [this, edit, title] {
            const QString dir = QFileDialog::getExistingDirectory(this, title, edit->text().isEmpty() ? QDir::homePath() : edit->text());
            if (!dir.isEmpty()) {
                edit->setText(dir);
            }
        });
        connect(clearButton, &QPushButton::clicked, edit, &QLineEdit::clear);
        return row;
    };
    audioForm->addRow(QStringLiteral("Carpeta de entrada:"), folderRow(m_audioInput, QStringLiteral("Carpeta de entrada de audios")));
    audioForm->addRow(QStringLiteral("Biblioteca de procesados:"), folderRow(m_audioProcessed, QStringLiteral("Biblioteca de audios procesados")));
    audioLayout->addLayout(audioForm);
    audioLayout->addWidget(m_clean);
    audioLayout->addWidget(m_transcribe);
    audioLayout->addWidget(m_summarize);
    m_audioStatus = new QLabel(audio);
    m_audioStatus->setWordWrap(true);
    audioLayout->addWidget(m_audioStatus);
    auto *saveAudio = new QPushButton(QIcon::fromTheme(QStringLiteral("document-save")), QStringLiteral("Guardar"), audio);
    auto *audioButtons = new QHBoxLayout;
    audioButtons->addStretch();
    audioButtons->addWidget(saveAudio);
    audioLayout->addLayout(audioButtons);
    audioLayout->addStretch();
    tabs->addTab(audio, QStringLiteral("Audio"));
    addSettingsTabs(tabs, m_core, this);
    addDevonthinkTab(tabs, m_core, this);
    m_tabs = tabs;

    auto *close = new QDialogButtonBox(QDialogButtonBox::Close, this);
    layout->addWidget(close);
    connect(close, &QDialogButtonBox::rejected, this, &QDialog::accept);

    connect(list, &QPushButton::clicked, this, &SettingsDialog::listModels);
    connect(test, &QPushButton::clicked, this, &SettingsDialog::testAi);
    connect(saveAi, &QPushButton::clicked, this, &SettingsDialog::saveAi);
    connect(keySave, &QPushButton::clicked, this, [this] { saveKey(false); });
    connect(keyRemove, &QPushButton::clicked, this, [this] { saveKey(true); });
    connect(choose, &QPushButton::clicked, this, &SettingsDialog::chooseWatchFolder);
    connect(clear, &QPushButton::clicked, this, &SettingsDialog::clearWatchFolder);
    connect(saveAudio, &QPushButton::clicked, this, &SettingsDialog::saveAudio);
    connect(m_provider, &QComboBox::currentIndexChanged, this, [this] {
        m_url->setEnabled(providerKey() == QLatin1String("LmStudio"));
        const QString model = providerKey() == QLatin1String("Gemini") ? m_ai.value(QStringLiteral("geminiModel")).toString()
                              : providerKey() == QLatin1String("Claude") ? m_ai.value(QStringLiteral("claudeModel")).toString()
                                                                         : m_ai.value(QStringLiteral("lmStudioModel")).toString();
        m_model->setEditText(model);
        const QString keyName = providerKey().toLower();
        m_keyState->setText(m_ai.value(QStringLiteral("keys")).toObject().value(keyName).toBool() ? QStringLiteral("Hay una clave guardada.") : QStringLiteral("No hay clave guardada."));
    });
    load();
}

QString SettingsDialog::providerKey() const
{
    return m_provider->currentData().toString();
}

void SettingsDialog::load()
{
    m_core->run({QStringLiteral("ai"), QStringLiteral("show"), QStringLiteral("--json")}, this, [this](int, const QByteArray &out, const QByteArray &) {
        m_ai = parseJsonObject(out);
        m_url->setText(m_ai.value(QStringLiteral("lmStudioUrl")).toString());
        m_language->setText(m_ai.value(QStringLiteral("language")).toString());
        const int index = m_provider->findData(m_ai.value(QStringLiteral("provider")).toString());
        m_provider->setCurrentIndex(index < 0 ? 0 : index);
        Q_EMIT m_provider->currentIndexChanged(m_provider->currentIndex()); // fills the model and the key state for that provider
    });
    m_core->run({QStringLiteral("where"), QStringLiteral("--json")}, this, [this](int, const QByteArray &out, const QByteArray &) {
        const QString folder = parseJsonObject(out).value(QStringLiteral("watchFolder")).toString();
        m_watch->setText(folder.isEmpty() ? QStringLiteral("Carpeta vigilada: (ninguna)") : QStringLiteral("Carpeta vigilada: ") + folder);
    });
    m_core->run({QStringLiteral("audio"), QStringLiteral("status"), QStringLiteral("--json")}, this, [this](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject a = parseJsonObject(out);
        m_audioInput->setText(a.value(QStringLiteral("inputFolder")).toString());
        m_audioProcessed->setText(a.value(QStringLiteral("processedFolder")).toString());
        m_clean->setChecked(a.value(QStringLiteral("clean")).toBool(true));
        m_transcribe->setChecked(a.value(QStringLiteral("transcribe")).toBool(true));
        m_summarize->setChecked(a.value(QStringLiteral("summarize")).toBool(true));
        auto mark = [](bool ok) { return ok ? QStringLiteral("sí") : QStringLiteral("FALTA"); };
        m_audioStatus->setText(QStringLiteral("ffmpeg: %1 · deep-filter: %2 · modelo de Whisper: %3. Lo que falta se instala con «anaquel-core audio install --yes».")
                                   .arg(mark(a.value(QStringLiteral("ffmpeg")).toBool()), mark(a.value(QStringLiteral("deepFilter")).toBool()), mark(a.value(QStringLiteral("model")).toBool())));
    });
}

void SettingsDialog::saveAi()
{
    m_core->run({QStringLiteral("ai"), QStringLiteral("set"), QStringLiteral("--provider"), providerKey(), QStringLiteral("--url"), m_url->text().trimmed(),
                 QStringLiteral("--model"), m_model->currentText().trimmed(), QStringLiteral("--language"), m_language->text().trimmed()},
                this, [this](int exitCode, const QByteArray &, const QByteArray &err) {
                    m_aiStatus->setText(exitCode == 0 ? QStringLiteral("Guardado.") : lastLine(err));
                    if (exitCode == 0) {
                        load();
                        Q_EMIT changed();
                    }
                });
}

void SettingsDialog::listModels()
{
    // The list comes from the provider chosen and saved, so it is saved first (the key and the address are what the core uses to ask)
    m_aiStatus->setText(QStringLiteral("Pidiendo la lista de modelos…"));
    m_core->run({QStringLiteral("ai"), QStringLiteral("set"), QStringLiteral("--provider"), providerKey(), QStringLiteral("--url"), m_url->text().trimmed()}, this, [this](int, const QByteArray &, const QByteArray &) {
        m_core->run({QStringLiteral("ai"), QStringLiteral("models")}, this, [this](int exitCode, const QByteArray &out, const QByteArray &err) {
            if (exitCode != 0) {
                m_aiStatus->setText(lastLine(err));
                return;
            }
            const QString current = m_model->currentText();
            m_model->clear();
            for (const QString &line : QString::fromUtf8(out).split(QLatin1Char('\n'), Qt::SkipEmptyParts)) {
                m_model->addItem(line.trimmed());
            }
            m_model->setEditText(current);
            m_aiStatus->setText(QStringLiteral("%1 modelo(s) disponibles.").arg(m_model->count()));
        });
    });
}

void SettingsDialog::saveKey(bool remove)
{
    const QString provider = providerKey().toLower();
    if (!remove && m_key->text().isEmpty()) {
        m_aiStatus->setText(QStringLiteral("Escribe primero la clave."));
        return;
    }
    // The core reads the key from its standard input when it is not a terminal, so it never appears in a list of processes
    auto *process = m_core->spawn(remove ? QStringList{QStringLiteral("ai"), QStringLiteral("key"), provider, QStringLiteral("--remove")} : QStringList{QStringLiteral("ai"), QStringLiteral("key"), provider}, this);
    if (!remove) {
        process->write(m_key->text().toUtf8() + "\n");
    }
    process->closeWriteChannel();
    connect(process, &QProcess::finished, this, [this, process, remove](int exitCode) {
        m_aiStatus->setText(exitCode == 0 ? (remove ? QStringLiteral("Clave quitada.") : QStringLiteral("Clave guardada.")) : lastLine(process->readAllStandardError()));
        m_key->clear();
        process->deleteLater();
        load();
    });
}

void SettingsDialog::testAi()
{
    m_aiStatus->setText(QStringLiteral("Probando… (el primer uso carga el modelo y puede tardar)"));
    m_core->run({QStringLiteral("ai"), QStringLiteral("test")}, this, [this](int exitCode, const QByteArray &out, const QByteArray &err) {
        m_aiStatus->setText(exitCode == 0 ? QString::fromUtf8(out).trimmed() : lastLine(err));
    });
}

void SettingsDialog::chooseWatchFolder()
{
    const QString folder = QFileDialog::getExistingDirectory(this, QStringLiteral("Carpeta que se vigila"), QDir::homePath());
    if (folder.isEmpty()) {
        return;
    }
    m_core->run({QStringLiteral("monitor"), QStringLiteral("set-folder"), folder}, this, [this](int exitCode, const QByteArray &, const QByteArray &err) {
        if (exitCode != 0) {
            m_watch->setText(lastLine(err));
            return;
        }
        QProcess::startDetached(QStringLiteral("systemctl"), {QStringLiteral("--user"), QStringLiteral("restart"), QStringLiteral("anaquel-monitor")}); // the service reads it when it starts
        load();
    });
}

void SettingsDialog::clearWatchFolder()
{
    m_core->run({QStringLiteral("monitor"), QStringLiteral("set-folder"), QStringLiteral("--clear")}, this, [this](int, const QByteArray &, const QByteArray &) {
        QProcess::startDetached(QStringLiteral("systemctl"), {QStringLiteral("--user"), QStringLiteral("restart"), QStringLiteral("anaquel-monitor")});
        load();
    });
}

void SettingsDialog::saveAudio()
{
    auto flag = [](const QCheckBox *box) { return box->isChecked() ? QStringLiteral("true") : QStringLiteral("false"); };
    m_core->run({QStringLiteral("audio"), QStringLiteral("set"), QStringLiteral("--input-folder"), m_audioInput->text().trimmed(), QStringLiteral("--processed-folder"), m_audioProcessed->text().trimmed(),
                 QStringLiteral("--clean"), flag(m_clean), QStringLiteral("--transcribe"), flag(m_transcribe), QStringLiteral("--summarize"), flag(m_summarize)},
                this, [this](int exitCode, const QByteArray &, const QByteArray &err) { m_audioStatus->setText(exitCode == 0 ? QStringLiteral("Guardado.") : lastLine(err)); });
}

// ---------------- LogDialog ----------------

LogDialog::LogDialog(QWidget *parent)
    : QDialog(parent)
{
    setWindowTitle(QStringLiteral("Registro"));
    resize(900, 560);
    auto *layout = new QVBoxLayout(this);
    layout->addWidget(new QLabel(QStringLiteral("Lo que han escrito los servicios de Anaquel (interfaz web, monitor de carpeta, carpetas en local):"), this));
    m_text = new QPlainTextEdit(this);
    m_text->setReadOnly(true);
    m_text->setFont(QFontDatabase::systemFont(QFontDatabase::FixedFont));
    m_text->setLineWrapMode(QPlainTextEdit::NoWrap);
    layout->addWidget(m_text, 1);
    auto *buttons = new QHBoxLayout;
    auto *reload = new QPushButton(QIcon::fromTheme(QStringLiteral("view-refresh")), QStringLiteral("Actualizar"), this);
    buttons->addWidget(reload);
    buttons->addStretch();
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    buttons->addWidget(close);
    layout->addLayout(buttons);
    connect(reload, &QPushButton::clicked, this, &LogDialog::refresh);
    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    refresh();
}

void LogDialog::refresh()
{
    if (m_process) {
        return;
    }
    m_process = new QProcess(this);
    connect(m_process, &QProcess::finished, this, [this] {
        const QString text = QString::fromUtf8(m_process->readAllStandardOutput());
        m_text->setPlainText(text.trimmed().isEmpty() ? QStringLiteral("Todavía no hay nada registrado.") : text);
        m_text->moveCursor(QTextCursor::End);
        m_process->deleteLater();
        m_process = nullptr;
    });
    m_process->start(QStringLiteral("journalctl"), {QStringLiteral("--user"), QStringLiteral("-u"), QStringLiteral("anaquel-web"), QStringLiteral("-u"), QStringLiteral("anaquel-monitor"),
                                                    QStringLiteral("-u"), QStringLiteral("anaquel-offline"), QStringLiteral("-u"), QStringLiteral("anaquel-offline-primera"),
                                                    QStringLiteral("-n"), QStringLiteral("400"), QStringLiteral("--no-pager"), QStringLiteral("-o"), QStringLiteral("short-iso")});
}

void SettingsDialog::showTab(const QString &title)
{
    for (int i = 0; m_tabs && i < m_tabs->count(); ++i) {
        if (m_tabs->tabText(i) == title) {
            m_tabs->setCurrentIndex(i);
            return;
        }
    }
}
