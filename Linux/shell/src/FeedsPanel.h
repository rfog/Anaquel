#pragma once

#include <QElapsedTimer>
#include <QList>
#include <QWidget>

class CoreClient;
class QJsonArray;
class QAction;
class QComboBox;
class QListWidget;
class QListWidgetItem;

/// The feeds in the middle of the window: the entries of a source (or of all of them) with their read state and the buttons that act on the
/// entry in focus. The article itself is shown in the preview pane, which this panel feeds through articleReady().
class FeedsPanel : public QWidget
{
    Q_OBJECT
public:
    explicit FeedsPanel(CoreClient *core, QWidget *parent = nullptr);

    /// Downloads and lists the entries of a source; an empty name is every source.
    void showSource(const QString &name);
    void reload();
    QString currentSource() const { return m_source; }

    /// Presses the button with that text (used by tests).
    void triggerAction(const QString &text);
    /// Handles a reading key (J, K, W…); true when it was one. The window calls it so the keys work wherever the focus is.
    bool handleKey(QKeyEvent *event);
    void loadStyles();

Q_SIGNALS:
    void articleReady(const QString &markdown);
    void articleHtmlReady(const QString &html);
    /// A summary was asked for: the window shows it (arguments of the core, already saved to the Inbox with --inbox).
    void summaryRequested(const QString &title, const QStringList &arguments);
    void status(const QString &message);
    void unreadChanged(const QString &source, int unread);
    void busyChanged(bool busy);
    void filesCreated();

protected:
    void keyPressEvent(QKeyEvent *event) override;

private:
    struct Entry {
        QString source;
        QString code;
        QString title;
        QString link;
        QString published;
        bool read = false;
    };

    /// Reloads when the window comes back to the front after a while (marks made on another computer), keeping the entry being read.
    void refreshOnActivate();
    void fill(const QJsonArray &sources);
    void refreshItem(QListWidgetItem *item);
    int current() const;
    void openArticle();
    void act(const QString &title, const QStringList &arguments, bool showOutput, bool marksRead);
    void toggleRead();
    void step(int delta);

    CoreClient *m_core;
    QListWidget *m_list;
    QComboBox *m_profile;
    QComboBox *m_css;
    QString m_cssFolder;
    bool m_autoRead = false;
    QAction *m_showRead;
    QAction *m_fullArticle;
    QList<QAction *> m_entryActions;
    QList<Entry> m_entries;
    QString m_source;
    bool m_quiet = false;
    bool m_loading = false;
    QElapsedTimer m_lastLoad;
    bool m_busy = false;
};
