#pragma once

#include <QMainWindow>

#include "BaseTree.h"
#include "FolderPicker.h"

class CoreClient;
class DevonthinkPanel;
class FeedsPanel;
class KDirOperator;
class PreviewPane;
class SearchResults;
class QAction;
class QCheckBox;
class QComboBox;
class QLabel;
class QLineEdit;
class QProcess;
class QProgressBar;
class QStackedWidget;
class QSystemTrayIcon;
class QTimer;

/// The main window: bases on the left, the folder (or the search results) in the middle with the action bar above it, the preview on the right.
class MainWindow : public QMainWindow
{
    Q_OBJECT
public:
    explicit MainWindow(QWidget *parent = nullptr);

    /// Reads the bases from the core and shows the Inbox (or \a folder when given).
    void start(const QString &folder = QString());

    void openFolder(const QString &path);
    void search(const QString &query);
    void preview(const QString &path, const QStringList &terms = {});
    void previewSelection();
    void organizePages();
    void mergePdfs();
    void showSimilar();
    void copyLink();
    void showAllAnnotations();
    void showManual();
    void recordAudioNote();
    void openSummary(const QString &title, const QStringList &arguments);
    void goToInbox();
    void showShortcuts();
    void setVerticalLayout(bool vertical);
    void newDocument(const QString &extension);

    /// Test aids: select a file of the folder view as a click would, and draw the folder picker of a move into an image.
    void selectFile(const QString &path);
    void grabPicker(const QString &file, const QString &output);
    void testTransfer(bool move, const QString &file, const QString &destination);
    void testUndo();
    void testDrag();
    void testRealDrag();
    void testScroll(int height);
    void testNameSearch();
    void testStepMatch(int delta);
    void grabDialog(const QString &name, const QString &output);
    void showFeeds(const QString &name);
    void convertToEpub();
    void showDevonthink(const QString &kind, const QString &uuid, const QString &title, const QString &database);
    void openSettings(const QString &tab = QString());
    void feedAction(const QString &text);
    void testFavorite();
    void testDrop(const QString &file, const QString &folder);

protected:
    void closeEvent(QCloseEvent *event) override;
    bool eventFilter(QObject *watched, QEvent *event) override;

public:
    /// Icon in the notification area; with it, the window X hides to the tray (setting «tray/closeToTray», on by default).
    void setupTray();
    void showFromTray();
    /// Opens an anaquel://doc/<id>[#page=N] link: goes to the document (which the relations file follows when it is moved) and, for a PDF, to its page.
    void openLink(const QString &url);
    /// Ctrl+Alt+W, a global shortcut of the desktop (KGlobalAccel): shows Anaquel, or hides it when it is the active window. Changeable in System Settings › Shortcuts.
    void setupGlobalShortcut();
    bool hasTray() const { return m_tray != nullptr; }
    void quitApplication();
    static bool autostartEnabled();
    static void setAutostart(bool enabled);


private:
    QSystemTrayIcon *m_tray = nullptr;
    QStringList m_history;
    class QSplitter *m_bodySplit = nullptr;
    QAction *m_layoutAction = nullptr;
    class AudioDialog *m_audioDialog = nullptr;
    QPoint m_dragStart;
    bool m_dragPressed = false;
    class QStringListModel *m_historyModel = nullptr;
    bool m_quitting = false;
    enum Scope { AllBases, ThisBase, ThisFolder };
    enum SearchKind { ByContent, ByName };

    void buildStrip();
    void buildRail();
    void buildNavigationBar();
    void buildActionBar();
    QWidget *buildResultsPage();

    void loadBases();
    void loadCatalog();
    void loadSearches();
    void onBasesLoaded(int exitCode, const QByteArray &out, const QByteArray &err);

    QStringList selectedPaths() const;
    QStringList selectedFiles() const;
    /// The folder «OCR a PDF» would turn into one PDF: the one picked, or the one shown when nothing is picked; empty when files are selected.
    QString scanFolder() const;
    void updateActions();
    void transfer(bool move);
    void performTransfer(bool move, const QString &destination, const QStringList &paths, bool fromDrop = false);
    void handleDrop(const QList<QUrl> &urls, const QString &destination, Qt::KeyboardModifiers modifiers);
    void goTo();
    void undo();
    void toggleFavorite();
    void refreshFolder();
    void runJobs(const QString &title, const QList<QStringList> &jobs);

    void loadFeeds();
    void loadDevonthink();
    void loadDevonthinkChildren(const QString &key, const QString &database);
    void addFeedSource();
    void addBase();
    void removeBase();
    void openIndexes(const QString &onlyRoot = QString());
    void toggleBackgroundIndex();
    void captureWeb();
    void runRules();
    void processAudio();
    void annotatePdf();
    void askQuestion(bool selectionOnly);
    void showAbout();

    void runSearch(const QStringList &arguments, const QString &label);
    void runSavedSearch(const QString &name);
    void saveSearch();
    void showSyntaxHelp();
    void backToFolder();
    void goToResultFolder();

    void showFolderView();
    void setStatus(const QString &message);
    void setBusy(bool busy);

    CoreClient *m_core;
    BaseTree *m_tree;
    KDirOperator *m_dir = nullptr;
    SearchResults *m_results;
    PreviewPane *m_preview;
    QStackedWidget *m_center;
    QLineEdit *m_searchBox;
    QComboBox *m_searchKind;
    QComboBox *m_scope;
    QLabel *m_status;
    QProgressBar *m_progress;
    QTimer *m_previewTimer;

    QAction *m_moveAction;
    QAction *m_copyAction;
    QAction *m_goAction;
    QAction *m_favoriteAction;
    QAction *m_undoAction;
    QAction *m_summaryAction;
    QAction *m_pdfAction;
    QAction *m_ocrAction;
    QAction *m_translateAction;
    QAction *m_ocrPdfAction;
    QAction *m_pagesAction;
    QAction *m_mergeAction;
    QAction *m_notesAction;
    QAction *m_similarAction;
    QAction *m_linkAction;
    QAction *m_calibreAction;
    QAction *m_epubAction;

    FolderCatalog m_catalog;
    FeedsPanel *m_feeds = nullptr;
    DevonthinkPanel *m_dt = nullptr;
    QList<BaseInfo> m_baseList;
    QProcess *m_indexProcess = nullptr;
    QAction *m_updateAction = nullptr;
    QList<SavedSearchInfo> m_savedSearches;
    QStringList m_feedNames;
    QStringList m_favorites;
    QString m_inbox;
    QString m_folder;
    QString m_lastQuery;
    QString m_pendingFolder;
    QString m_pendingSelect;
    int m_selectRowAfterLoad = -1;
    bool m_busy = false;
};
