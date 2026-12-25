#include "FolderPicker.h"

#include "CoreClient.h"

#include <QDialogButtonBox>
#include <QFileDialog>
#include <QFileInfo>
#include <QIcon>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QKeyEvent>
#include <QLabel>
#include <QLineEdit>
#include <QListWidget>
#include <QPushButton>
#include <QVBoxLayout>

namespace {
constexpr int PathRole = Qt::UserRole + 1;
constexpr int MaxRows = 400;

/// Lower case without accents: what you type matches what you see however it is written.
QString fold(const QString &text)
{
    QString out;
    for (const QChar &c : text.normalized(QString::NormalizationForm_D)) {
        if (c.category() != QChar::Mark_NonSpacing) {
            out += c.toLower();
        }
    }
    return out;
}
}

FolderPicker::FolderPicker(const QString &title, const FolderCatalog &catalog, const QStringList &sources, CoreClient *core, QWidget *parent)
    : QDialog(parent)
    , m_catalog(catalog)
    , m_sources(sources)
{
    setWindowTitle(title);
    resize(640, 520);

    auto *layout = new QVBoxLayout(this);
    m_filter = new QLineEdit(this);
    m_filter->setPlaceholderText(QStringLiteral("Escribe parte del nombre de la carpeta…"));
    m_filter->setClearButtonEnabled(true);
    layout->addWidget(m_filter);

    m_list = new QListWidget(this);
    m_list->setAlternatingRowColors(true);
    layout->addWidget(m_list, 1);

    m_note = new QLabel(this);
    m_note->setWordWrap(true);
    layout->addWidget(m_note);

    auto *buttons = new QDialogButtonBox(QDialogButtonBox::Cancel, this);
    auto *other = buttons->addButton(QStringLiteral("Otra carpeta…"), QDialogButtonBox::ActionRole);
    layout->addWidget(buttons);

    connect(buttons, &QDialogButtonBox::rejected, this, &QDialog::reject);
    connect(other, &QPushButton::clicked, this, &FolderPicker::chooseOther);
    connect(m_filter, &QLineEdit::textChanged, this, &FolderPicker::applyFilter);
    connect(m_list, &QListWidget::itemActivated, this, [this](QListWidgetItem *item) { accept(item); });
    m_filter->installEventFilter(this); // the arrow keys move the list while the focus stays in the box

    buildRows();
    applyFilter();

    if (!sources.isEmpty() && core) {
        m_waiting = true;
        m_note->setText(QStringLiteral("Buscando carpetas con documentos parecidos…"));
        QStringList arguments = {QStringLiteral("suggest")};
        arguments << sources << QStringLiteral("--json");
        core->run(arguments, this, [this](int exitCode, const QByteArray &out, const QByteArray &) {
            m_waiting = false;
            m_note->clear();
            if (exitCode != 0) {
                return;
            }
            const auto suggestions = QJsonDocument::fromJson(out).object().value(QStringLiteral("suggestions")).toArray();
            QList<Row> found;
            for (const auto &value : suggestions) {
                const QJsonObject s = value.toObject();
                const QString path = s.value(QStringLiteral("folder")).toString();
                if (!QFileInfo(path).isDir()) {
                    continue;
                }
                QStringList examples;
                for (const auto &e : s.value(QStringLiteral("examples")).toArray()) {
                    examples << e.toString();
                }
                found.append({path, QFileInfo(path).fileName() + QStringLiteral("   ≈ %1 parecidos").arg(s.value(QStringLiteral("count")).toInt()),
                              QStringLiteral("Se parece a: ") + examples.join(QStringLiteral(", ")), QStringLiteral("suggestion")});
            }
            // Suggestions go first, in the order the core ranked them
            for (int i = found.size() - 1; i >= 0; --i) {
                m_rows.prepend(found.at(i));
            }
            applyFilter();
        });
    }
}

void FolderPicker::buildRows()
{
    auto labelFor = [this](const QString &path) {
        for (const CatalogFolder &folder : std::as_const(m_catalog.folders)) {
            if (folder.path == path) {
                return folder.relative.isEmpty() ? folder.base : folder.base + QStringLiteral(" › ") + folder.relative;
            }
        }
        return QFileInfo(path).fileName().isEmpty() ? path : QFileInfo(path).fileName();
    };

    QStringList seen;
    for (const QString &path : std::as_const(m_catalog.favorites)) {
        m_rows.append({path, labelFor(path), path, QStringLiteral("favorite")});
        seen << path;
    }
    for (const QString &path : std::as_const(m_catalog.recents)) {
        if (!seen.contains(path)) {
            m_rows.append({path, labelFor(path), path, QStringLiteral("recent")});
            seen << path;
        }
    }
    QList<CatalogFolder> folders = m_catalog.folders;
    std::sort(folders.begin(), folders.end(), [](const CatalogFolder &a, const CatalogFolder &b) {
        return QString::localeAwareCompare(a.base + QLatin1Char('/') + a.relative, b.base + QLatin1Char('/') + b.relative) < 0;
    });
    for (const CatalogFolder &folder : std::as_const(folders)) {
        if (!seen.contains(folder.path)) {
            m_rows.append({folder.path, folder.relative.isEmpty() ? folder.base : folder.base + QStringLiteral(" › ") + folder.relative, folder.path, QStringLiteral("folder")});
        }
    }
}

void FolderPicker::applyFilter()
{
    const QStringList words = fold(m_filter->text()).split(QLatin1Char(' '), Qt::SkipEmptyParts);
    m_list->clear();
    int shown = 0;
    for (const Row &row : std::as_const(m_rows)) {
        const QString haystack = fold(row.label + QLatin1Char(' ') + row.path);
        bool all = true;
        for (const QString &word : words) {
            all = all && haystack.contains(word);
        }
        if (!all) {
            continue;
        }
        QString icon = QStringLiteral("folder");
        QString prefix;
        if (row.kind == QLatin1String("suggestion")) { icon = QStringLiteral("system-search"); }
        else if (row.kind == QLatin1String("favorite")) { icon = QStringLiteral("folder-favorites"); prefix = QStringLiteral("★ "); }
        else if (row.kind == QLatin1String("recent")) { icon = QStringLiteral("document-open-recent"); }

        auto *item = new QListWidgetItem(QIcon::fromTheme(icon), prefix + row.label, m_list);
        item->setData(PathRole, row.path);
        item->setToolTip(row.detail);
        if (++shown >= MaxRows) {
            break;
        }
    }
    if (m_list->count() > 0) {
        m_list->setCurrentRow(0);
    }
}

void FolderPicker::accept(QListWidgetItem *item)
{
    if (!item) {
        return;
    }
    m_chosen = item->data(PathRole).toString();
    QDialog::accept();
}

void FolderPicker::chooseOther()
{
    const QString folder = QFileDialog::getExistingDirectory(this, windowTitle(), QString());
    if (!folder.isEmpty()) {
        m_chosen = folder;
        QDialog::accept();
    }
}

bool FolderPicker::eventFilter(QObject *watched, QEvent *event)
{
    if (watched == m_filter && event->type() == QEvent::KeyPress) {
        auto *key = static_cast<QKeyEvent *>(event);
        switch (key->key()) {
        case Qt::Key_Down:
        case Qt::Key_Up:
        case Qt::Key_PageDown:
        case Qt::Key_PageUp:
            QCoreApplication::sendEvent(m_list, event);
            return true;
        case Qt::Key_Return:
        case Qt::Key_Enter:
            // With the suggestions still on their way and nothing typed, the first row is not a choice yet
            if (m_waiting && m_filter->text().isEmpty()) {
                return true;
            }
            accept(m_list->currentItem());
            return true;
        default:
            break;
        }
    }
    return QDialog::eventFilter(watched, event);
}
