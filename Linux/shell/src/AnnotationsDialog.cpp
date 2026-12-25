#include "AnnotationsDialog.h"

#include "BasePicker.h"
#include "CoreClient.h"

#include <QComboBox>
#include <QDateTime>
#include <QDir>
#include <QFileInfo>
#include <QHBoxLayout>
#include <QHeaderView>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QLineEdit>
#include <QPushButton>
#include <QSaveFile>
#include <QTreeWidget>
#include <QVBoxLayout>

namespace
{
constexpr int PathRole = Qt::UserRole + 1;
constexpr int PageRole = Qt::UserRole + 2;
}

AnnotationsDialog::AnnotationsDialog(CoreClient *core, const QString &currentFolder, const QString &inbox, QWidget *parent)
    : QDialog(parent)
    , m_core(core)
    , m_folder(currentFolder)
    , m_inbox(inbox)
    , m_documents(new QList<QJsonObject>)
{
    setWindowTitle(QStringLiteral("Todas las anotaciones"));
    setAttribute(Qt::WA_DeleteOnClose);
    resize(900, 600);
    auto *layout = new QVBoxLayout(this);

    auto *top = new QHBoxLayout;
    top->addWidget(new QLabel(QStringLiteral("De:"), this));
    m_scope = new QComboBox(this);
    m_scope->addItem(QStringLiteral("La carpeta que ves (y sus subcarpetas)"), QStringLiteral("folder"));
    m_scope->addItem(QStringLiteral("El Inbox"), QStringLiteral("inbox"));
    m_scope->addItem(QStringLiteral("Las bases que elija"), QStringLiteral("bases"));
    top->addWidget(m_scope);
    auto *go = new QPushButton(QIcon::fromTheme(QStringLiteral("edit-find")), QStringLiteral("Buscar anotaciones"), this);
    top->addWidget(go);
    top->addStretch();
    layout->addLayout(top);
    m_bases = new BasePicker(core, QStringLiteral("annotations"), true, false, this);
    m_bases->hide();
    layout->addWidget(m_bases);

    auto *filters = new QHBoxLayout;
    m_kind = new QComboBox(this);
    m_kind->addItem(QStringLiteral("Todas las clases"), QString());
    m_text = new QLineEdit(this);
    m_text->setPlaceholderText(QStringLiteral("Filtrar por texto…"));
    m_text->setClearButtonEnabled(true);
    filters->addWidget(m_kind);
    filters->addWidget(m_text, 1);
    layout->addLayout(filters);

    m_tree = new QTreeWidget(this);
    m_tree->setHeaderLabels({QStringLiteral("Documento / página"), QStringLiteral("Clase"), QStringLiteral("Texto y comentario")});
    m_tree->header()->setSectionResizeMode(2, QHeaderView::Stretch);
    m_tree->setAlternatingRowColors(true);
    layout->addWidget(m_tree, 1);

    m_status = new QLabel(QStringLiteral("Elige de dónde y pulsa «Buscar anotaciones» (la primera vez lee cada PDF; luego se guarda lo leído)."), this);
    m_status->setWordWrap(true);
    layout->addWidget(m_status);
    auto *buttons = new QHBoxLayout;
    auto *exportButton = new QPushButton(QIcon::fromTheme(QStringLiteral("document-export")), QStringLiteral("Exportar a Markdown en el Inbox"), this);
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    buttons->addWidget(exportButton);
    buttons->addStretch();
    buttons->addWidget(close);
    layout->addLayout(buttons);

    connect(m_scope, &QComboBox::currentIndexChanged, this, [this] { m_bases->setVisible(m_scope->currentData().toString() == QLatin1String("bases")); });
    connect(go, &QPushButton::clicked, this, &AnnotationsDialog::scan);
    connect(m_kind, &QComboBox::currentIndexChanged, this, &AnnotationsDialog::applyFilter);
    connect(m_text, &QLineEdit::textChanged, this, &AnnotationsDialog::applyFilter);
    connect(exportButton, &QPushButton::clicked, this, &AnnotationsDialog::exportMarkdown);
    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    connect(m_tree, &QTreeWidget::itemActivated, this, [this](QTreeWidgetItem *item) {
        if (item && !item->data(0, PathRole).toString().isEmpty()) {
            Q_EMIT openRequested(item->data(0, PathRole).toString(), item->data(0, PageRole).toInt());
        }
    });
}

void AnnotationsDialog::scan()
{
    QStringList arguments = {QStringLiteral("pdf-notes-scan")};
    const QString scope = m_scope->currentData().toString();
    if (scope == QLatin1String("folder")) {
        arguments << QStringLiteral("--folder") << m_folder;
    } else if (scope == QLatin1String("inbox")) {
        arguments << QStringLiteral("--inbox");
    } else {
        if (!m_bases->anySelected()) {
            m_status->setText(QStringLiteral("Marca al menos una base."));
            return;
        }
        arguments += m_bases->nameArguments();
    }
    m_status->setText(QStringLiteral("Leyendo las anotaciones…"));
    m_tree->clear();
    m_core->run(arguments, this, [this](int exitCode, const QByteArray &out, const QByteArray &err) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (exitCode != 0 || reply.isEmpty()) {
            m_status->setText(QString::fromUtf8(err).trimmed().section(QLatin1Char('\n'), -1));
            return;
        }
        m_documents->clear();
        QStringList kinds;
        for (const QJsonValue &d : reply.value(QStringLiteral("documents")).toArray()) {
            m_documents->append(d.toObject());
            for (const QJsonValue &n : d.toObject().value(QStringLiteral("notes")).toArray()) {
                const QString kind = n.toObject().value(QStringLiteral("kind")).toString();
                if (!kinds.contains(kind)) kinds << kind;
            }
        }
        kinds.sort();
        m_kind->blockSignals(true);
        m_kind->clear();
        m_kind->addItem(QStringLiteral("Todas las clases"), QString());
        for (const QString &kind : std::as_const(kinds)) m_kind->addItem(kind, kind);
        m_kind->blockSignals(false);
        applyFilter();
        m_status->setText(QStringLiteral("%1 PDF mirados, %2 leídos ahora; %3 con anotaciones.").arg(reply.value(QStringLiteral("scanned")).toInt()).arg(reply.value(QStringLiteral("read")).toInt()).arg(m_documents->size()));
    });
}

void AnnotationsDialog::applyFilter()
{
    m_tree->clear();
    const QString kind = m_kind->currentData().toString();
    const QString needle = m_text->text().trimmed().toLower();
    for (const QJsonObject &document : std::as_const(*m_documents)) {
        const QString path = document.value(QStringLiteral("path")).toString();
        QTreeWidgetItem *top = nullptr;
        for (const QJsonValue &value : document.value(QStringLiteral("notes")).toArray()) {
            const QJsonObject note = value.toObject();
            const QString quote = note.value(QStringLiteral("quote")).toString();
            const QString comment = note.value(QStringLiteral("comment")).toString();
            if ((!kind.isEmpty() && note.value(QStringLiteral("kind")).toString() != kind) || (!needle.isEmpty() && !(quote + QLatin1Char(' ') + comment).toLower().contains(needle))) {
                continue;
            }
            if (!top) {
                top = new QTreeWidgetItem(m_tree, {QFileInfo(path).fileName(), QString(), path});
                top->setData(0, PathRole, path);
                top->setData(0, PageRole, 1);
            }
            auto *item = new QTreeWidgetItem(top, {QStringLiteral("p. %1").arg(note.value(QStringLiteral("page")).toInt()), note.value(QStringLiteral("kind")).toString(),
                                                   (quote.isEmpty() ? QString() : QStringLiteral("«%1»").arg(quote)) + (quote.isEmpty() || comment.isEmpty() ? QString() : QStringLiteral("  —  ")) + comment});
            item->setData(0, PathRole, path);
            item->setData(0, PageRole, note.value(QStringLiteral("page")).toInt());
        }
        if (top) top->setExpanded(true);
    }
}

void AnnotationsDialog::exportMarkdown()
{
    QString md = QStringLiteral("# Anotaciones\n\n");
    for (int i = 0; i < m_tree->topLevelItemCount(); ++i) {
        QTreeWidgetItem *top = m_tree->topLevelItem(i);
        md += QStringLiteral("## %1\n\n").arg(top->text(0));
        for (int j = 0; j < top->childCount(); ++j) {
            QTreeWidgetItem *note = top->child(j);
            md += QStringLiteral("- **%1** (%2): %3\n").arg(note->text(0), note->text(1), note->text(2));
        }
        md += QLatin1Char('\n');
    }
    if (m_tree->topLevelItemCount() == 0) {
        m_status->setText(QStringLiteral("No hay nada que exportar."));
        return;
    }
    QDir().mkpath(m_inbox);
    QString path = QDir(m_inbox).filePath(QStringLiteral("Anotaciones - ") + QDateTime::currentDateTime().toString(QStringLiteral("yyyy-MM-dd HH.mm.ss")) + QStringLiteral(".md"));
    QSaveFile file(path);
    if (!file.open(QIODevice::WriteOnly) || file.write(md.toUtf8()) != md.toUtf8().size() || !file.commit()) {
        m_status->setText(QStringLiteral("No se pudo guardar el Markdown."));
        return;
    }
    m_status->setText(QStringLiteral("Guardado en el Inbox: ") + QFileInfo(path).fileName());
    Q_EMIT exported(path);
}
