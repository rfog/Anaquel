#include "BaseTree.h"
#include <cstdio>

#include <QApplication>
#include <QClipboard>
#include <QContextMenuEvent>
#include <QDragEnterEvent>
#include <QDragMoveEvent>
#include <QDropEvent>
#include <QMimeData>
#include <QDir>
#include <QFileInfo>
#include <QIcon>
#include <QMenu>

namespace {
constexpr int PathRole = Qt::UserRole + 1;
constexpr int LoadedRole = Qt::UserRole + 2;
constexpr int GroupRole = Qt::UserRole + 3; // "favorites" or "searches" on the group rows
constexpr int SearchRole = Qt::UserRole + 4; // the name of a saved search
constexpr int FavoriteRole = Qt::UserRole + 5; // set on the rows directly under «Favoritos»
constexpr int FeedRole = Qt::UserRole + 6; // the name of a feed source (empty for «Todas»), on the rows under «Feeds»
constexpr int IsFeedRow = Qt::UserRole + 7;
constexpr int DtKind = Qt::UserRole + 8; // root, db or group on the rows of DEVONthink
constexpr int DtUuid = Qt::UserRole + 9;
constexpr int DtDatabase = Qt::UserRole + 10;
}

BaseTree::BaseTree(QWidget *parent)
    : QTreeView(parent)
{
    setModel(&m_model);
    setHeaderHidden(true);
    setEditTriggers(NoEditTriggers);
    setUniformRowHeights(true);
    setMinimumWidth(180);
    setAcceptDrops(true); // files can be dropped on a folder (from the list or from another program)
    setDropIndicatorShown(true);

    connect(this, &QTreeView::expanded, this, [this](const QModelIndex &index) {
        if (!index.data(DtKind).toString().isEmpty()) {
            QStandardItem *item = m_model.itemFromIndex(index);
            if (!item->data(LoadedRole).toBool()) {
                item->setData(true, LoadedRole);
                Q_EMIT devonthinkLoadRequested(index.data(DtKind).toString() == QLatin1String("root") ? QString() : index.data(DtUuid).toString(), index.data(DtDatabase).toString());
            }
            return;
        }
        fillChildren(m_model.itemFromIndex(index));
    });
    connect(selectionModel(), &QItemSelectionModel::currentChanged, this, [this](const QModelIndex &current) {
        if (m_syncing) {
            return;
        }
        const QString dtKind = current.data(DtKind).toString();
        if (!dtKind.isEmpty()) {
            Q_EMIT devonthinkChosen(dtKind, current.data(DtUuid).toString(), current.data(Qt::DisplayRole).toString(), current.data(DtDatabase).toString());
            return;
        }
        if (current.data(IsFeedRow).toBool()) {
            Q_EMIT feedChosen(current.data(FeedRole).toString());
            return;
        }
        const QString search = current.data(SearchRole).toString();
        if (!search.isEmpty()) {
            Q_EMIT searchChosen(search);
            return;
        }
        const QString path = current.data(PathRole).toString();
        if (!path.isEmpty()) {
            Q_EMIT folderChosen(path);
        }
    });
}

void BaseTree::addFolder(QStandardItem *parent, const QString &path, const QString &label, const QIcon &icon)
{
    auto *item = new QStandardItem(icon, label);
    item->setData(path, PathRole);
    item->setData(false, LoadedRole);
    item->setToolTip(path);
    // A placeholder makes the branch expandable; it is replaced by the real folders the first time it is opened
    item->appendRow(new QStandardItem());
    parent->appendRow(item);
}

void BaseTree::fillChildren(QStandardItem *item)
{
    if (!item || item->data(LoadedRole).toBool() || item->data(PathRole).toString().isEmpty()) {
        return;
    }
    item->setData(true, LoadedRole);
    item->removeRows(0, item->rowCount());

    const QDir dir(item->data(PathRole).toString());
    const auto folders = dir.entryInfoList(QDir::Dirs | QDir::NoDotAndDotDot, QDir::Name | QDir::IgnoreCase | QDir::LocaleAware);
    for (const QFileInfo &folder : folders) {
        addFolder(item, folder.absoluteFilePath(), folder.fileName(), QIcon::fromTheme(QStringLiteral("folder")));
    }
}

/// Rebuilds «Favoritos» and «Búsquedas» in place, so the branches of the bases keep what the user has opened.
void BaseTree::rebuildGroups()
{
    for (int row = m_model.rowCount() - 1; row >= 0; --row) {
        if (!m_model.item(row)->data(GroupRole).toString().isEmpty()) {
            m_model.removeRow(row);
        }
    }
    int at = 0;
    for (const BaseInfo &base : std::as_const(m_bases)) {
        if (base.isInbox) {
            at = 1;
        }
    }
    if (m_devonthink) {
        ++at; // the DEVONthink row sits right under the Inbox
    }

    if (!m_favorites.isEmpty()) {
        auto *group = new QStandardItem(QIcon::fromTheme(QStringLiteral("bookmarks")), QStringLiteral("Favoritos"));
        group->setFlags(Qt::ItemIsEnabled);
        group->setData(QStringLiteral("favorites"), GroupRole);
        for (const QString &favorite : std::as_const(m_favorites)) {
            if (QFileInfo::exists(favorite)) {
                addFolder(group, favorite, QDir(favorite).dirName().isEmpty() ? favorite : QDir(favorite).dirName(), QIcon::fromTheme(QStringLiteral("folder-favorites")));
                group->child(group->rowCount() - 1)->setData(true, FavoriteRole);
            }
        }
        m_model.insertRow(at++, group);
        expand(group->index());
    }

    if (!m_searches.isEmpty()) {
        auto *group = new QStandardItem(QIcon::fromTheme(QStringLiteral("system-search")), QStringLiteral("Búsquedas"));
        group->setFlags(Qt::ItemIsEnabled);
        group->setData(QStringLiteral("searches"), GroupRole);
        for (const SavedSearchInfo &search : std::as_const(m_searches)) {
            auto *item = new QStandardItem(QIcon::fromTheme(QStringLiteral("folder-saved-search")), search.name);
            item->setData(search.name, SearchRole);
            item->setToolTip(search.query);
            group->appendRow(item);
        }
        m_model.insertRow(at++, group);
        expand(group->index());
    }

    if (!m_feeds.isEmpty()) {
        auto *group = new QStandardItem(QIcon::fromTheme(QStringLiteral("application-rss+xml"), QIcon::fromTheme(QStringLiteral("rss"))), QStringLiteral("Feeds"));
        group->setFlags(Qt::ItemIsEnabled);
        group->setData(QStringLiteral("feeds"), GroupRole);
        auto addFeed = [group](const QString &name, const QString &label) {
            auto *item = new QStandardItem(QIcon::fromTheme(QStringLiteral("rss-feed"), QIcon::fromTheme(QStringLiteral("folder"))), label);
            item->setData(true, IsFeedRow);
            item->setData(name, FeedRole);
            group->appendRow(item);
        };
        addFeed(QString(), QStringLiteral("Todas"));
        for (const FeedInfo &feed : std::as_const(m_feeds)) {
            addFeed(feed.name, feed.unread >= 0 ? QStringLiteral("%1 (%2)").arg(feed.name).arg(feed.unread) : feed.name);
        }
        m_model.insertRow(at, group);
        expand(group->index());
    }
}

void BaseTree::load(const QList<BaseInfo> &bases, const QStringList &favorites, const QList<SavedSearchInfo> &searches)
{
    m_bases = bases;
    m_favorites = favorites;
    m_searches = searches;
    m_model.clear();
    QStandardItem *root = m_model.invisibleRootItem();

    for (const BaseInfo &base : bases) {
        if (base.isInbox) {
            addFolder(root, base.root, QStringLiteral("Inbox"), QIcon::fromTheme(QStringLiteral("mail-folder-inbox")));
        }
    }
    for (const BaseInfo &base : bases) {
        if (base.isInbox) {
            continue;
        }
        const QString label = base.indexed ? base.name : base.name + QStringLiteral(" (sin índice)");
        addFolder(root, base.root, label, QIcon::fromTheme(base.exists ? QStringLiteral("folder-documents") : QStringLiteral("dialog-warning")));
    }
    insertDevonthinkRoot();
    rebuildGroups();
}

void BaseTree::setFavorites(const QStringList &favorites)
{
    m_favorites = favorites;
    rebuildGroups();
}

void BaseTree::setSearches(const QList<SavedSearchInfo> &searches)
{
    m_searches = searches;
    rebuildGroups();
}

void BaseTree::setFeeds(const QList<FeedInfo> &feeds)
{
    m_feeds = feeds;
    rebuildGroups();
}

void BaseTree::setFeedUnread(const QString &name, int unread)
{
    for (FeedInfo &feed : m_feeds) {
        if (feed.name == name && feed.unread != unread) {
            feed.unread = unread;
            rebuildGroups();
            return;
        }
    }
}

BaseInfo BaseTree::baseFor(const QString &path) const
{
    BaseInfo best;
    int bestLength = -1;
    for (const BaseInfo &base : m_bases) {
        const QString prefix = base.root.endsWith(QLatin1Char('/')) ? base.root : base.root + QLatin1Char('/');
        if ((path == base.root || path.startsWith(prefix)) && base.root.length() > bestLength) {
            best = base;
            bestLength = base.root.length();
        }
    }
    return best;
}

void BaseTree::revealPath(const QString &path)
{
    // Only the Inbox and the bases (the rows with a path that are not under a group) can hold the folder
    QStandardItem *top = nullptr;
    int bestLength = -1;
    for (int row = 0; row < m_model.rowCount(); ++row) {
        QStandardItem *item = m_model.item(row);
        const QString root = item->data(PathRole).toString();
        if (root.isEmpty() || !item->data(GroupRole).toString().isEmpty()) {
            continue;
        }
        if ((path == root || path.startsWith(root + QLatin1Char('/'))) && root.length() > bestLength) {
            top = item;
            bestLength = root.length();
        }
    }
    if (!top) {
        return;
    }

    m_syncing = true;
    QStandardItem *current = top;
    QString currentPath = top->data(PathRole).toString();
    const QStringList parts = path.mid(currentPath.length()).split(QLatin1Char('/'), Qt::SkipEmptyParts);
    for (const QString &part : parts) {
        expand(current->index()); // reads the folders of the branch the first time
        QStandardItem *next = nullptr;
        const QString wanted = currentPath + QLatin1Char('/') + part;
        for (int row = 0; row < current->rowCount(); ++row) {
            if (current->child(row)->data(PathRole).toString() == wanted) {
                next = current->child(row);
                break;
            }
        }
        if (!next) {
            break;
        }
        current = next;
        currentPath = wanted;
    }
    setCurrentIndex(current->index());
    scrollTo(current->index());
    m_syncing = false;
}

void BaseTree::selectFirst()
{
    if (m_model.rowCount() > 0) {
        setCurrentIndex(m_model.index(0, 0));
    }
}

void BaseTree::contextMenuEvent(QContextMenuEvent *event)
{
    const QModelIndex index = indexAt(event->pos());
    if (!index.isValid()) {
        return;
    }
    QMenu menu(this);
    const QString dtKind = index.data(DtKind).toString();
    if (!dtKind.isEmpty()) {
        if (dtKind == QLatin1String("root")) {
            menu.addAction(QIcon::fromTheme(QStringLiteral("view-refresh")), QStringLiteral("Volver a leer de DEVONthink"), this, [this] { Q_EMIT devonthinkRefreshRequested(); });
            menu.addAction(QIcon::fromTheme(QStringLiteral("configure")), QStringLiteral("Configurar DEVONthink…"), this, [this] { Q_EMIT devonthinkSettingsRequested(); });
        } else {
            const QString url = QStringLiteral("x-devonthink-item://") + index.data(DtUuid).toString();
            menu.addAction(QIcon::fromTheme(QStringLiteral("edit-copy")), QStringLiteral("Copiar enlace de DEVONthink"), this, [url] { QApplication::clipboard()->setText(url); });
        }
        menu.exec(event->globalPos());
        return;
    }
    if (index.data(GroupRole).toString() == QLatin1String("feeds")) {
        menu.addAction(QIcon::fromTheme(QStringLiteral("list-add")), QStringLiteral("Añadir una fuente…"), this, [this] { Q_EMIT feedAddRequested(); });
    } else if (index.data(IsFeedRow).toBool()) {
        const QString feed = index.data(FeedRole).toString();
        menu.addAction(QIcon::fromTheme(QStringLiteral("mail-mark-read")), feed.isEmpty() ? QStringLiteral("Marcar todas como leídas") : QStringLiteral("Marcar «%1» como leída").arg(feed), this, [this, feed] { Q_EMIT feedMarkAllRequested(feed); });
        if (!feed.isEmpty()) {
            menu.addAction(QIcon::fromTheme(QStringLiteral("edit-delete")), QStringLiteral("Quitar la fuente «%1»").arg(feed), this, [this, feed] { Q_EMIT feedRemoveRequested(feed); });
        }
    }
    const QString search = index.data(SearchRole).toString();
    if (!search.isEmpty()) {
        menu.addAction(QIcon::fromTheme(QStringLiteral("edit-delete")), QStringLiteral("Quitar la búsqueda «%1»").arg(search), this, [this, search] { Q_EMIT searchRemoveRequested(search); });
    } else if (index.data(FavoriteRole).toBool()) {
        const QString path = index.data(PathRole).toString();
        menu.addAction(QIcon::fromTheme(QStringLiteral("edit-delete")), QStringLiteral("Quitar de favoritos"), this, [this, path] { Q_EMIT favoriteRemoveRequested(path); });
    }
    const QString folderPath = index.data(PathRole).toString();
    if (!folderPath.isEmpty() && search.isEmpty() && !index.data(FavoriteRole).toBool() && index.data(GroupRole).toString().isEmpty()) {
        const QString clean = QDir::cleanPath(folderPath);
        if (m_favorites.contains(clean)) {
            menu.addAction(QIcon::fromTheme(QStringLiteral("bookmark-remove")), QStringLiteral("Quitar de favoritos"), this, [this, clean] { Q_EMIT favoriteRemoveRequested(clean); });
        } else {
            menu.addAction(QIcon::fromTheme(QStringLiteral("bookmark-new")), QStringLiteral("Añadir a favoritos"), this, [this, clean] { Q_EMIT favoriteAddRequested(clean); });
        }
        menu.addAction(QIcon::fromTheme(QStringLiteral("user-trash")), QStringLiteral("Mandar a la papelera"), this, [this, clean] { Q_EMIT folderTrashRequested(clean); });
        const BaseInfo owner = baseFor(folderPath);
        if (!owner.name.isEmpty() && !owner.isInbox && QDir::cleanPath(owner.root) == clean) {
            menu.addSeparator();
            menu.addAction(QIcon::fromTheme(QStringLiteral("arrow-up")), QStringLiteral("Subir la base"), this, [this, clean] { Q_EMIT baseMoveRequested(clean, -1); });
            menu.addAction(QIcon::fromTheme(QStringLiteral("arrow-down")), QStringLiteral("Bajar la base"), this, [this, clean] { Q_EMIT baseMoveRequested(clean, 1); });
        }
    }
    if (!menu.isEmpty()) {
        menu.exec(event->globalPos());
    }
}

void BaseTree::keyPressEvent(QKeyEvent *event)
{
    if (event->key() == Qt::Key_Delete && currentIndex().isValid() && currentIndex().data(GroupRole).toString().isEmpty() && currentIndex().data(SearchRole).toString().isEmpty()
        && !currentIndex().data(IsFeedRow).toBool() && !currentIndex().data(PathRole).toString().isEmpty()) {
        Q_EMIT folderTrashRequested(QDir::cleanPath(currentIndex().data(PathRole).toString()));
        return;
    }
    QTreeView::keyPressEvent(event);
}

void BaseTree::dragEnterEvent(QDragEnterEvent *event)
{
    if (event->mimeData()->hasUrls()) {
        event->acceptProposedAction();
    }
}

void BaseTree::dragMoveEvent(QDragMoveEvent *event)
{
    // Only a folder (not a group row) takes a drop
    const QModelIndex index = indexAt(event->position().toPoint());
    if (event->mimeData()->hasUrls() && index.isValid() && !index.data(PathRole).toString().isEmpty()) {
        event->acceptProposedAction();
    } else {
        event->ignore();
    }
}

void BaseTree::dropEvent(QDropEvent *event)
{
    const QModelIndex index = indexAt(event->position().toPoint());
    const QString folder = index.data(PathRole).toString();
    if (!event->mimeData()->hasUrls() || folder.isEmpty()) {
        event->ignore();
        return;
    }
    Q_EMIT filesDropped(event->mimeData()->urls(), folder, event->modifiers());
    event->acceptProposedAction();
}

// ---- DEVONthink ----

QStandardItem *BaseTree::devonthinkRoot() const
{
    for (int row = 0; row < m_model.rowCount(); ++row) {
        if (m_model.item(row)->data(DtKind).toString() == QLatin1String("root")) {
            return m_model.item(row);
        }
    }
    return nullptr;
}

QStandardItem *BaseTree::findDevonthink(const QString &key) const
{
    QStandardItem *root = devonthinkRoot();
    if (!root || key.isEmpty()) {
        return root;
    }
    QList<QStandardItem *> pending = {root};
    while (!pending.isEmpty()) {
        QStandardItem *item = pending.takeFirst();
        if (item->data(DtUuid).toString() == key) {
            return item;
        }
        for (int row = 0; row < item->rowCount(); ++row) {
            pending << item->child(row);
        }
    }
    return nullptr;
}

void BaseTree::insertDevonthinkRoot()
{
    if (!m_devonthink || devonthinkRoot()) {
        return;
    }
    auto *item = new QStandardItem(QIcon::fromTheme(QStringLiteral("server-database"), QIcon::fromTheme(QStringLiteral("network-server"))), QStringLiteral("DEVONthink"));
    item->setData(QStringLiteral("root"), DtKind);
    item->setData(false, LoadedRole);
    item->setToolTip(QStringLiteral("DEVONthink de un Mac, por la red (solo lectura)"));
    item->appendRow(new QStandardItem());
    int at = 0;
    for (const BaseInfo &base : std::as_const(m_bases)) {
        if (base.isInbox) {
            at = 1;
        }
    }
    m_model.insertRow(at, item);
}

void BaseTree::setDevonthinkEnabled(bool enabled)
{
    if (m_devonthink == enabled) {
        return;
    }
    m_devonthink = enabled;
    if (enabled) {
        insertDevonthinkRoot();
    } else if (QStandardItem *root = devonthinkRoot()) {
        m_model.removeRow(root->row());
    }
    rebuildGroups(); // the groups below keep their place relative to the new row
}

void BaseTree::setDevonthinkChildren(const QString &key, const QList<DevonthinkNode> &nodes, const QString &error)
{
    QStandardItem *parent = findDevonthink(key);
    if (!parent) {
        return;
    }
    parent->removeRows(0, parent->rowCount());
    if (!error.isEmpty()) {
        // Left as it was before opening, so closing and opening the branch tries again
        parent->setData(false, LoadedRole);
        parent->appendRow(new QStandardItem());
        return;
    }
    for (const DevonthinkNode &node : nodes) {
        auto *item = new QStandardItem(QIcon::fromTheme(node.isDatabase ? QStringLiteral("server-database") : QStringLiteral("folder")), node.name);
        item->setData(node.isDatabase ? QStringLiteral("db") : QStringLiteral("group"), DtKind);
        item->setData(node.uuid, DtUuid);
        item->setData(node.database, DtDatabase);
        item->setData(false, LoadedRole);
        item->appendRow(new QStandardItem());
        parent->appendRow(item);
    }
}

void BaseTree::resetDevonthink()
{
    QStandardItem *root = devonthinkRoot();
    if (!root) {
        return;
    }
    collapse(root->index());
    root->removeRows(0, root->rowCount());
    root->appendRow(new QStandardItem());
    root->setData(false, LoadedRole);
}
