#pragma once

#include <QDialog>
#include <QList>
#include <QStringList>

class CoreClient;
class QLabel;
class QLineEdit;
class QListWidget;
class QListWidgetItem;

/// A folder of an indexed base, from anaquel-core folders --json.
struct CatalogFolder {
    QString path;
    QString base;
    QString relative;
};

struct FolderCatalog {
    QStringList favorites;
    QStringList recents;
    QList<CatalogFolder> folders;
};

/// «Where to?»: favourites, recent folders and every folder of the bases, filtered as you type. For a move or a copy the core also proposes the
/// folders that hold documents like the ones being filed; while they are on their way Enter with an empty box does nothing, so it never files in
/// whatever happened to be first.
class FolderPicker : public QDialog
{
    Q_OBJECT
public:
    /// \a sources are the files being filed (empty for «go to»): they are what the suggestions are about.
    FolderPicker(const QString &title, const FolderCatalog &catalog, const QStringList &sources, CoreClient *core, QWidget *parent = nullptr);

    QString chosenFolder() const { return m_chosen; }

protected:
    bool eventFilter(QObject *watched, QEvent *event) override;

private:
    struct Row {
        QString path;
        QString label;
        QString detail;
        QString kind; // "suggestion", "favorite", "recent" or "folder"
    };

    void buildRows();
    void applyFilter();
    void accept(QListWidgetItem *item);
    void chooseOther();

    FolderCatalog m_catalog;
    QStringList m_sources;
    QList<Row> m_rows;
    QLineEdit *m_filter;
    QListWidget *m_list;
    QLabel *m_note;
    QString m_chosen;
    bool m_waiting = false;
};
