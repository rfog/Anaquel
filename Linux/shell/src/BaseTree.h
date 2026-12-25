#pragma once

#include <QList>
#include <QStandardItemModel>
#include <QTreeView>
#include <QUrl>

/// A base as the core reports it (anaquel-core where --json).
struct BaseInfo {
    QString name;
    QString root;
    bool exists = false;
    bool indexed = false;
    bool isInbox = false;
    int documents = 0;
};

/// A feed source (anaquel-core feeds list --json); the unread count is known once it has been downloaded.
struct FeedInfo {
    QString name;
    int unread = -1;
};

/// A stored search (anaquel-core searches list --json).
struct SavedSearchInfo {
    QString name;
    QString query;
    QString baseRoot;
    QString folder;
};

/// The left panel: the Inbox, the favourite folders, the saved searches and one branch per base. Folders below are read when a branch is opened,
/// because a base can be a mounted cloud drive where listing everything up front would take minutes.
class BaseTree : public QTreeView
{
    Q_OBJECT
public:
    explicit BaseTree(QWidget *parent = nullptr);

    void load(const QList<BaseInfo> &bases, const QStringList &favorites, const QList<SavedSearchInfo> &searches);
    void setFavorites(const QStringList &favorites);
    void setSearches(const QList<SavedSearchInfo> &searches);
    void setFeeds(const QList<FeedInfo> &feeds);
    void setFeedUnread(const QString &name, int unread);

    /// A database or group of DEVONthink for the «DEVONthink» branch (read lazily through devonthinkLoadRequested).
    struct DevonthinkNode {
        QString uuid; // a database stands for its root group
        QString name;
        QString database;
        bool isDatabase = false;
    };
    void setDevonthinkEnabled(bool enabled);
    /// The answer to devonthinkLoadRequested: the children of the row with that key (empty = the branch itself), or the error that stopped it.
    void setDevonthinkChildren(const QString &key, const QList<DevonthinkNode> &nodes, const QString &error);
    void resetDevonthink();

    /// The base that holds \a path (the deepest one when bases are nested); an empty name when none does.
    BaseInfo baseFor(const QString &path) const;
    QString baseNameFor(const QString &path) const { return baseFor(path).name; }

    /// Opens the branches down to \a path and selects it, without reporting it as a choice of the user.
    void revealPath(const QString &path);

    /// Selects the first entry (the Inbox) and reports it.
    void selectFirst();

Q_SIGNALS:
    void folderChosen(const QString &path);
    void searchChosen(const QString &name);
    void searchRemoveRequested(const QString &name);
    void feedChosen(const QString &name); // an empty name is «all the feeds»
    void feedRemoveRequested(const QString &name);
    void feedMarkAllRequested(const QString &name);
    void feedAddRequested();
    /// \a kind is root, db or group; for a database \a uuid is its root group and \a database its own uuid.
    void devonthinkChosen(const QString &kind, const QString &uuid, const QString &title, const QString &database);
    void devonthinkLoadRequested(const QString &key, const QString &database);
    void devonthinkRefreshRequested();
    void devonthinkSettingsRequested();
    void favoriteRemoveRequested(const QString &path);
    void favoriteAddRequested(const QString &path);
    /// Moves a base one place up (-1) or down (+1) in the list.
    void baseMoveRequested(const QString &root, int delta);
    /// Delete on a folder (or «Mandar a la papelera» in its menu).
    void folderTrashRequested(const QString &path);
    /// Files dropped on a folder of the tree, with the modifier keys held at the drop (Ctrl copies, Shift moves).
    void filesDropped(const QList<QUrl> &urls, const QString &folder, Qt::KeyboardModifiers modifiers);

protected:
    void contextMenuEvent(QContextMenuEvent *event) override;
    void keyPressEvent(QKeyEvent *event) override;
    void dragEnterEvent(QDragEnterEvent *event) override;
    void dragMoveEvent(QDragMoveEvent *event) override;
    void dropEvent(QDropEvent *event) override;

private:
    void addFolder(QStandardItem *parent, const QString &path, const QString &label, const QIcon &icon);
    void fillChildren(QStandardItem *item);
    void rebuildGroups();
    QStandardItem *findDevonthink(const QString &key) const;
    QStandardItem *devonthinkRoot() const;
    void insertDevonthinkRoot();

    QStandardItemModel m_model;
    QList<BaseInfo> m_bases;
    QStringList m_favorites;
    QList<SavedSearchInfo> m_searches;
    QList<FeedInfo> m_feeds;
    bool m_syncing = false;
    bool m_devonthink = false;
};
