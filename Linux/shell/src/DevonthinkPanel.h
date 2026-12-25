#pragma once

#include <QList>
#include <QWidget>

class CoreClient;
class QLabel;
class QListWidget;
class QListWidgetItem;
class QToolButton;

/// DEVONthink of a Mac in the middle of the window (read only): the groups and documents of a database or group, or the results of a search,
/// asked of the core, which talks to the MCP server of the Mac. The text of the document in focus goes to the preview through textReady().
class DevonthinkPanel : public QWidget
{
    Q_OBJECT
public:
    explicit DevonthinkPanel(CoreClient *core, QWidget *parent = nullptr);

    /// The databases (what the «DEVONthink» branch of the tree stands for).
    void showRoot();
    /// The content of a database (its root group) or of a group.
    void showGroup(const QString &uuid, const QString &title, const QString &databaseUuid, bool isDatabase);
    /// Searches inside what is shown (a database or a group; everywhere from the root). An empty query shows the content again.
    void search(const QString &query);
    void reload();

Q_SIGNALS:
    void textReady(const QString &text);
    void status(const QString &message);
    void busyChanged(bool busy);

protected:
    void keyPressEvent(QKeyEvent *event) override;

private:
    struct State {
        QString uuid;
        QString title;
        QString database;
        bool root = false;
        bool isDatabase = false; // the root group of a database: searching in it is searching the database
    };

    void load();
    void fill(const QByteArray &out, bool searching);
    void enter(QListWidgetItem *item);
    void goBack();
    void previewCurrent();

    CoreClient *m_core;
    QLabel *m_title;
    QToolButton *m_backButton;
    QListWidget *m_list;
    State m_current;
    QList<State> m_history;
    QString m_query;
    int m_listId = 0;
    int m_textId = 0;
};
