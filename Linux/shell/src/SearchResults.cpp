#include "SearchResults.h"

#include <QFileInfo>
#include <QJsonArray>
#include <QLabel>
#include <QMimeData>
#include <QUrl>

namespace {
constexpr int PathRole = Qt::UserRole + 1;

/// The core marks every match with U+0001 … U+0002 (as the web interface does); they become bold after the text is escaped.
QString snippetHtml(const QString &snippet)
{
    QString html = snippet.toHtmlEscaped();
    html.replace(QChar(0x0001), QStringLiteral("<b>"));
    html.replace(QChar(0x0002), QStringLiteral("</b>"));
    return html;
}
}

SearchResults::SearchResults(QWidget *parent)
    : QListWidget(parent)
{
    setSelectionMode(ExtendedSelection);
    setAlternatingRowColors(true);
    setDragEnabled(true); // a hit can be dragged to a folder of the tree or out of the application
    setDragDropMode(DragOnly);
    setVerticalScrollMode(ScrollPerPixel);

    connect(this, &QListWidget::currentItemChanged, this, [this](QListWidgetItem *current) {
        if (current) {
            Q_EMIT fileChosen(current->data(PathRole).toString());
        }
    });
    connect(this, &QListWidget::itemActivated, this, [this](QListWidgetItem *item) {
        Q_EMIT fileOpened(item->data(PathRole).toString());
    });
}

void SearchResults::relayout()
{
    // The text wraps, so the height of a row depends on the width of the panel
    const int width = qMax(300, viewport()->width() - 12);
    for (int row = 0; row < count(); ++row) {
        if (auto *label = qobject_cast<QLabel *>(itemWidget(item(row)))) {
            label->setFixedWidth(width);
            item(row)->setSizeHint(QSize(width, label->heightForWidth(width) + 6));
        }
    }
}

void SearchResults::resizeEvent(QResizeEvent *event)
{
    QListWidget::resizeEvent(event);
    relayout();
}

void SearchResults::setResults(const QJsonObject &reply)
{
    clear();
    m_terms.clear();
    const auto terms = reply.value(QStringLiteral("terms")).toArray();
    for (const auto &term : terms) {
        m_terms << term.toString();
    }

    const auto hits = reply.value(QStringLiteral("hits")).toArray();
    for (const auto &value : hits) {
        const QJsonObject hit = value.toObject();
        const QString path = hit.value(QStringLiteral("path")).toString();
        // Unknown (not asked from the core) counts as present: checking would stall on a cloud drive
        const bool exists = hit.value(QStringLiteral("exists")).toBool(true);
        const QString relative = hit.value(QStringLiteral("relative")).toString();
        const QString folder = QFileInfo(relative).path() == QLatin1String(".") ? QString() : QFileInfo(relative).path();

        auto *item = new QListWidgetItem(this);
        item->setData(PathRole, path);
        item->setToolTip(path);

        // A file that is no longer on disk (the index can lag behind) is dimmed
        const QString colour = exists ? QString() : QStringLiteral(" style=\"color:gray\"");
        auto *label = new QLabel(QStringLiteral("<div%1><b>%2</b> &nbsp;<small>%3 · %4</small><br><small>%5</small></div>")
                                     .arg(colour,
                                          hit.value(QStringLiteral("name")).toString().toHtmlEscaped(),
                                          hit.value(QStringLiteral("index")).toString().toHtmlEscaped(),
                                          folder.toHtmlEscaped(),
                                          snippetHtml(hit.value(QStringLiteral("snippet")).toString())));
        label->setTextFormat(Qt::RichText);
        label->setWordWrap(true);
        label->setMargin(4);
        label->setAttribute(Qt::WA_TransparentForMouseEvents);
        setItemWidget(item, label);
        item->setSizeHint(QSize(100, 60)); // the real size is set by relayout(), which knows the width
    }
    relayout();
}

QStringList SearchResults::selectedPaths() const
{
    QStringList paths;
    for (const QListWidgetItem *item : selectedItems()) {
        paths << item->data(PathRole).toString();
    }
    return paths;
}

QString SearchResults::currentPath() const
{
    return currentItem() ? currentItem()->data(PathRole).toString() : QString();
}

void SearchResults::markGone(const QStringList &paths)
{
    int next = -1;
    const int from = currentRow();
    for (int row = 0; row < count(); ++row) {
        QListWidgetItem *entry = item(row);
        if (paths.contains(entry->data(PathRole).toString())) {
            entry->setData(Qt::UserRole + 2, true);
            entry->setFlags(entry->flags() & ~Qt::ItemIsEnabled & ~Qt::ItemIsSelectable);
            if (auto *label = itemWidget(entry)) {
                label->setEnabled(false);
            }
        }
    }
    for (int row = qMax(0, from); row < count() && next < 0; ++row) {
        if (!item(row)->data(Qt::UserRole + 2).toBool()) {
            next = row;
        }
    }
    for (int row = from - 1; row >= 0 && next < 0; --row) {
        if (!item(row)->data(Qt::UserRole + 2).toBool()) {
            next = row;
        }
    }
    if (next >= 0) {
        setCurrentRow(next);
    }
}

QStringList SearchResults::mimeTypes() const
{
    return {QStringLiteral("text/uri-list")};
}

QMimeData *SearchResults::mimeData(const QList<QListWidgetItem *> &items) const
{
    auto *data = new QMimeData;
    QList<QUrl> urls;
    for (const QListWidgetItem *item : items) {
        urls << QUrl::fromLocalFile(item->data(PathRole).toString());
    }
    data->setUrls(urls);
    return data;
}
