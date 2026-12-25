#include "MainWindow.h"

#include "CoreClient.h"
#include "AudioDialog.h"
#include "Dialogs.h"
#include "DevonthinkPanel.h"
#include "FeedsPanel.h"
#include "AnnotationsDialog.h"
#include "AudioNoteDialog.h"
#include "PdfPagesDialog.h"
#include "SummaryDialog.h"
#include "PreviewPane.h"
#include "SearchResults.h"

#include <KDirOperator>
#include <KGlobalAccel>
#include <KFileItem>

#include <QAbstractItemView>
#include <QAction>
#include <QCloseEvent>
#include <QCheckBox>
#include <QComboBox>
#include <QDesktopServices>
#include <QDir>
#include <QFileDialog>
#include <QFileInfo>
#include <QInputDialog>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QLineEdit>
#include <QMessageBox>
#include <QProcess>
#include <QProgressBar>
#include <csignal>
#include <QPushButton>
#include <QCompleter>
#include <QDrag>
#include <QtTest/QTest>
#include <QWindow>
#include <QPainter>
#include <QClipboard>
#include <QMenu>
#include <QTextBrowser>
#include <QStandardPaths>
#include <QRegularExpression>
#include <QPlainTextEdit>
#include <QTextEdit>
#include <QAbstractSpinBox>
#include <QMouseEvent>
#include <QStringListModel>
#include <QSettings>
#include <QStandardPaths>
#include <QSystemTrayIcon>
#include <QApplication>
#include <QSplitter>
#include <QStorageInfo>
#include <QStackedWidget>
#include <QStatusBar>
#include <QTabWidget>
#include <QTimer>
#include <QToolBar>
#include <QToolButton>
#include <QUrl>
#include <QVBoxLayout>
#include <QDebug>
#include <QMimeData>
#include <functional>
#include <memory>

namespace {
/// The last line a program wrote to its error output (where it says what went wrong), or to its output when the error is empty.
QString lastLineOf(const QByteArray &err, const QByteArray &out)
{
    const QStringList lines = QString::fromUtf8(err.isEmpty() ? out : err).split(QLatin1Char('\n'), Qt::SkipEmptyParts);
    return lines.isEmpty() ? QString() : lines.last().trimmed();
}

QIcon icon(const char *name, const char *fallback = "applications-other")
{
    return QIcon::fromTheme(QString::fromLatin1(name), QIcon::fromTheme(QString::fromLatin1(fallback)));
}

}

MainWindow::MainWindow(QWidget *parent)
    : QMainWindow(parent)
    , m_core(new CoreClient(this))
{
    setWindowTitle(QStringLiteral("Anaquel"));
    setWindowIcon(QIcon::fromTheme(QStringLiteral("folder-documents")));

    m_tree = new BaseTree(this);
    qApp->installEventFilter(this); // reading keys of the feeds (see eventFilter)
    m_preview = new PreviewPane(m_core, this);
    m_results = new SearchResults(this);

    m_dir = new KDirOperator(QUrl::fromLocalFile(QDir::homePath()), this);
    m_dir->setMode(KFile::Files | KFile::Directory);
    m_dir->setViewMode(KFile::Detail);

    // Files can be dragged out of the list (to the tree, to Dolphin, to other programs). KDirOperator makes a new view whenever the view mode
    // changes, so every view it creates is set up, not only the first one.
    auto enableDrag = [this](QAbstractItemView *view) {
        if (view) {
            view->setDragEnabled(false); // the drag is started below; the native one would compete with it
            view->setDragDropMode(QAbstractItemView::DropOnly);
            // The view's own drag did not start in a real session, so the drag is also started here, from the mouse events of its viewport
            view->viewport()->installEventFilter(this);
        }
    };
    enableDrag(m_dir->view());
    connect(m_dir, &KDirOperator::viewChanged, this, enableDrag);

    // The folder view and the results share one slot, with an action bar above them (as in the Windows app)
    m_center = new QStackedWidget(this);
    m_center->addWidget(m_dir);
    m_center->addWidget(buildResultsPage());
    m_feeds = new FeedsPanel(m_core, this);
    m_center->addWidget(m_feeds);
    m_dt = new DevonthinkPanel(m_core, this);
    m_center->addWidget(m_dt); // index 3
    auto *centre = new QWidget(this);
    auto *centreLayout = new QVBoxLayout(centre);
    centreLayout->setContentsMargins(0, 0, 0, 0);
    centreLayout->setSpacing(0);
    buildActionBar();
    centreLayout->addWidget(findChild<QToolBar *>(QStringLiteral("actions")));
    centreLayout->addWidget(m_center, 1);

    m_bodySplit = new QSplitter(Qt::Horizontal, this);
    m_bodySplit->addWidget(centre);
    m_bodySplit->addWidget(m_preview);
    m_bodySplit->setStretchFactor(0, 1);
    m_bodySplit->setStretchFactor(1, 1);
    m_bodySplit->setChildrenCollapsible(false);
    auto *splitter = new QSplitter(Qt::Horizontal, this);
    splitter->addWidget(m_tree);
    splitter->addWidget(m_bodySplit);
    splitter->setStretchFactor(0, 0);
    splitter->setStretchFactor(1, 1);
    splitter->setSizes({230, 1040});
    m_bodySplit->setSizes({560, 480});
    setCentralWidget(splitter);

    m_status = new QLabel(this);
    m_progress = new QProgressBar(this);
    m_progress->setRange(0, 0); // indeterminate: the core does not report a fraction
    m_progress->setMaximumWidth(140);
    m_progress->setTextVisible(false);
    m_progress->hide();
    statusBar()->addWidget(m_status, 1);
    statusBar()->addPermanentWidget(m_progress);

    buildStrip();
    addToolBarBreak(Qt::TopToolBarArea);
    buildNavigationBar();
    buildRail();

    connect(m_tree, &BaseTree::folderChosen, this, &MainWindow::openFolder);
    connect(m_tree, &BaseTree::searchChosen, this, &MainWindow::runSavedSearch);
    connect(m_tree, &BaseTree::filesDropped, this, &MainWindow::handleDrop);
    connect(m_tree, &BaseTree::feedChosen, this, &MainWindow::showFeeds);
    connect(m_tree, &BaseTree::devonthinkChosen, this, &MainWindow::showDevonthink);
    connect(m_tree, &BaseTree::devonthinkLoadRequested, this, &MainWindow::loadDevonthinkChildren);
    connect(m_tree, &BaseTree::devonthinkRefreshRequested, this, [this] {
        m_tree->resetDevonthink();
        if (m_center->currentIndex() == 3) {
            m_dt->reload();
        }
    });
    connect(m_tree, &BaseTree::devonthinkSettingsRequested, this, [this] { openSettings(QStringLiteral("DEVONthink")); });
    connect(m_dt, &DevonthinkPanel::textReady, m_preview, &PreviewPane::showText);
    connect(m_dt, &DevonthinkPanel::status, this, &MainWindow::setStatus);
    connect(m_dt, &DevonthinkPanel::busyChanged, this, &MainWindow::setBusy);
    connect(m_tree, &BaseTree::feedAddRequested, this, &MainWindow::addFeedSource);
    connect(m_tree, &BaseTree::feedRemoveRequested, this, [this](const QString &name) {
        if (QMessageBox::question(this, QStringLiteral("Quitar fuente"), QStringLiteral("¿Quitar la fuente «%1»?").arg(name)) != QMessageBox::Yes) {
            return;
        }
        m_core->run({QStringLiteral("feeds"), QStringLiteral("remove"), name}, this, [this](int exitCode, const QByteArray &out, const QByteArray &err) {
            if (exitCode != 0) {
                QMessageBox::warning(this, QStringLiteral("Quitar fuente"), lastLineOf(err, out));
                return;
            }
            loadFeeds();
        });
    });
    connect(m_tree, &BaseTree::feedMarkAllRequested, this, [this](const QString &name) {
        // Every source one after another when none is named
        const QString target = name;
        QStringList arguments = {QStringLiteral("feeds"), QStringLiteral("mark-all"), target};
        if (target.isEmpty()) {
            for (const auto &source : std::as_const(m_feedNames)) {
                m_core->run({QStringLiteral("feeds"), QStringLiteral("mark-all"), source}, this, [this](int, const QByteArray &, const QByteArray &) { m_feeds->reload(); });
            }
            return;
        }
        m_core->run(arguments, this, [this](int, const QByteArray &, const QByteArray &) { m_feeds->reload(); });
    });
    connect(m_feeds, &FeedsPanel::articleReady, m_preview, &PreviewPane::showMarkdown);
    connect(m_feeds, &FeedsPanel::articleHtmlReady, m_preview, &PreviewPane::showHtml);
    connect(m_feeds, &FeedsPanel::summaryRequested, this, &MainWindow::openSummary);
    connect(m_preview, &PreviewPane::linkClicked, this, [this](const QUrl &url) { openLink(url.toString()); });
    connect(m_feeds, &FeedsPanel::status, this, &MainWindow::setStatus);
    connect(m_feeds, &FeedsPanel::unreadChanged, m_tree, &BaseTree::setFeedUnread);
    connect(m_feeds, &FeedsPanel::busyChanged, this, &MainWindow::setBusy);
    connect(m_dir, &KDirOperator::dropped, this, [this](const KFileItem &item, QDropEvent *event, const QList<QUrl> &urls) {
        // A drop on a folder of the list goes into it; anywhere else, into the folder shown
        handleDrop(urls, item.isDir() ? item.localPath() : m_folder, event->modifiers());
        event->acceptProposedAction();
    });
    connect(m_tree, &BaseTree::searchRemoveRequested, this, [this](const QString &name) {
        m_core->run({QStringLiteral("searches"), QStringLiteral("remove"), name}, this, [this](int, const QByteArray &, const QByteArray &) { loadSearches(); });
    });
    connect(m_tree, &BaseTree::folderTrashRequested, this, [this](const QString &path) {
        const BaseInfo owner = m_tree->baseFor(path);
        if (path == QDir::cleanPath(m_inbox) || (!owner.name.isEmpty() && QDir::cleanPath(owner.root) == path)) {
            setStatus(QStringLiteral("Una base o el Inbox no se mandan a la papelera desde aquí (usa «Quitar base»)."));
            return;
        }
        if (QMessageBox::question(this, QStringLiteral("Mandar a la papelera"), QStringLiteral("¿Mandar la carpeta «%1» y todo lo que contiene a la papelera?").arg(QFileInfo(path).fileName())) != QMessageBox::Yes) {
            return;
        }
        m_core->run({QStringLiteral("trash"), path}, this, [this, path](int exitCode, const QByteArray &out, const QByteArray &err) {
            if (exitCode != 0) {
                setStatus(lastLineOf(err, out));
                return;
            }
            setStatus(QStringLiteral("Carpeta en la papelera: ") + QFileInfo(path).fileName());
            openFolder(QFileInfo(path).absolutePath());
            loadBases();
        });
    });
    connect(m_tree, &BaseTree::favoriteAddRequested, this, [this](const QString &path) {
        m_core->run({QStringLiteral("favorites"), QStringLiteral("add"), path}, this, [this, path](int exitCode, const QByteArray &, const QByteArray &err) {
            if (exitCode != 0) {
                setStatus(QString::fromUtf8(err).trimmed());
                return;
            }
            m_favorites << path;
            m_catalog.favorites << path;
            m_tree->setFavorites(m_favorites);
            updateActions();
        });
    });
    connect(m_tree, &BaseTree::baseMoveRequested, this, [this](const QString &root, int delta) {
        m_core->run({QStringLiteral("bases"), QStringLiteral("move"), root, delta < 0 ? QStringLiteral("up") : QStringLiteral("down")}, this, [this](int exitCode, const QByteArray &, const QByteArray &err) {
            if (exitCode != 0) {
                setStatus(QString::fromUtf8(err).trimmed());
                return;
            }
            loadBases();
        });
    });
    connect(m_tree, &BaseTree::favoriteRemoveRequested, this, [this](const QString &path) {
        m_core->run({QStringLiteral("favorites"), QStringLiteral("remove"), path}, this, [this, path](int exitCode, const QByteArray &, const QByteArray &) {
            if (exitCode == 0) {
                m_favorites.removeAll(path);
                m_catalog.favorites.removeAll(path);
                m_tree->setFavorites(m_favorites);
                updateActions();
            }
        });
    });

    // In multi-selection mode (the one used here) KDirOperator reports a change of selection with a NULL item, so the selection itself is read.
    // A short delay keeps a run of arrow-key presses from starting one preview per file: on a cloud drive each one is a download.
    m_previewTimer = new QTimer(this);
    m_previewTimer->setSingleShot(true);
    m_previewTimer->setInterval(250);
    connect(m_previewTimer, &QTimer::timeout, this, &MainWindow::previewSelection);
    connect(m_dir, &KDirOperator::fileHighlighted, this, [this](const KFileItem &) {
        m_previewTimer->start();
        updateActions();
    });
    connect(m_dir, &KDirOperator::fileSelected, this, [](const KFileItem &item) {
        if (item.isFile()) {
            QDesktopServices::openUrl(item.url()); // double click: the default application, as in Dolphin
        }
    });
    connect(m_dir, &KDirOperator::urlEntered, this, [this](const QUrl &url) {
        m_folder = QDir::cleanPath(url.toLocalFile());
        m_tree->revealPath(m_folder); // the tree follows the folder (double click, Back, Up)
        updateActions();
        setStatus(m_folder);
    });
    connect(m_dir, &KDirOperator::finishedLoading, this, [this] {
        if (!m_pendingSelect.isEmpty()) {
            m_dir->setCurrentItem(QUrl::fromLocalFile(m_pendingSelect));
            m_pendingSelect.clear();
        }
        // After a move, the focus goes to the file that took the place of the one that left, so a pile can be filed with the keyboard
        if (m_selectRowAfterLoad >= 0 && m_dir->view() && m_dir->view()->model()) {
            QAbstractItemView *view = m_dir->view();
            const int rows = view->model()->rowCount();
            if (rows > 0) {
                const QModelIndex index = view->model()->index(qMin(m_selectRowAfterLoad, rows - 1), 0);
                view->setCurrentIndex(index);
                view->selectionModel()->select(index, QItemSelectionModel::ClearAndSelect | QItemSelectionModel::Rows);
            }
            m_selectRowAfterLoad = -1;
        }
    });
    connect(m_results, &SearchResults::fileChosen, this, [this](const QString &path) {
        m_preview->showFile(path, m_results->terms());
        updateActions();
    });
    connect(m_results, &SearchResults::itemSelectionChanged, this, &MainWindow::updateActions);
    connect(m_results, &SearchResults::fileOpened, this, [](const QString &path) { QDesktopServices::openUrl(QUrl::fromLocalFile(path)); });

    auto shortcut = [this](const QKeySequence &keys, auto slot) {
        auto *action = new QAction(this);
        action->setShortcut(keys);
        connect(action, &QAction::triggered, this, slot);
        addAction(action);
    };
    shortcut(QKeySequence(Qt::Key_F3), [this] { m_preview->stepMatch(1); });
    shortcut(QKeySequence(Qt::SHIFT | Qt::Key_F3), [this] { m_preview->stepMatch(-1); });
    shortcut(QKeySequence(Qt::CTRL | Qt::Key_F), [this] { m_searchKind->setCurrentIndex(ByContent); m_searchBox->setFocus(); m_searchBox->selectAll(); });
    shortcut(QKeySequence(Qt::CTRL | Qt::SHIFT | Qt::Key_F), [this] { m_searchKind->setCurrentIndex(ByName); m_searchBox->setFocus(); m_searchBox->selectAll(); });
    shortcut(QKeySequence(Qt::CTRL | Qt::Key_Q), [this] { quitApplication(); });
    shortcut(QKeySequence(Qt::CTRL | Qt::Key_W), [this] { close(); }); // the normal close: to the tray
    shortcut(QKeySequence(Qt::CTRL | Qt::SHIFT | Qt::Key_I), [this] { goToInbox(); });
    shortcut(QKeySequence(Qt::Key_F1), [this] { showManual(); });

    QSettings settings;
    restoreGeometry(settings.value(QStringLiteral("window/geometry")).toByteArray());
    if (settings.value(QStringLiteral("layout/vertical"), false).toBool()) {
        m_layoutAction->setChecked(true);
    }
    if (!settings.contains(QStringLiteral("window/geometry"))) {
        resize(1500, 820);
    }
    updateActions();
}

QWidget *MainWindow::buildResultsPage()
{
    auto *page = new QWidget(this);
    auto *layout = new QVBoxLayout(page);
    layout->setContentsMargins(0, 0, 0, 0);
    layout->setSpacing(0);

    auto *bar = new QToolBar(page);
    bar->setToolButtonStyle(Qt::ToolButtonTextBesideIcon);
    bar->addAction(icon("go-previous"), QStringLiteral("Volver a la carpeta"), this, &MainWindow::backToFolder)
        ->setToolTip(QStringLiteral("Salir de los resultados y volver a la carpeta"));
    bar->addAction(icon("folder-open"), QStringLiteral("Ir a su carpeta"), this, &MainWindow::goToResultFolder)
        ->setToolTip(QStringLiteral("Abrir la carpeta del resultado seleccionado"));
    layout->addWidget(bar);
    layout->addWidget(m_results, 1);
    return page;
}

void MainWindow::buildNavigationBar()
{
    auto *bar = addToolBar(QStringLiteral("Navegación"));
    bar->setMovable(false);
    bar->setObjectName(QStringLiteral("navigation"));

    // The folder view brings its own navigation actions (the ones of Dolphin and the file dialogs)
    for (auto action : {KDirOperator::Back, KDirOperator::Forward, KDirOperator::Up, KDirOperator::Reload}) {
        bar->addAction(m_dir->action(action));
    }
    bar->addSeparator();
    bar->addAction(m_dir->action(KDirOperator::ViewModeMenu));
    bar->addSeparator();

    m_searchBox = new QLineEdit(this);
    m_searchBox->setPlaceholderText(QStringLiteral("Buscar en los índices… (Intro)"));
    m_searchBox->setClearButtonEnabled(true);
    m_searchBox->setMinimumWidth(300);
    m_searchBox->setToolTip(QStringLiteral("Escribe y pulsa Intro"));
    bar->addWidget(m_searchBox);

    m_searchKind = new QComboBox(this);
    m_searchKind->addItem(QStringLiteral("Contenido"), ByContent);
    m_searchKind->addItem(QStringLiteral("Nombre"), ByName);
    m_searchKind->setToolTip(QStringLiteral("Buscar en el texto de los documentos, o solo en los nombres de los ficheros y sus carpetas (Ctrl+Mayús+F)"));
    bar->addWidget(m_searchKind);

    m_scope = new QComboBox(this);
    m_scope->addItem(QStringLiteral("Todas las bases"), AllBases);
    m_scope->addItem(QStringLiteral("Solo esta base"), ThisBase);
    m_scope->addItem(QStringLiteral("Solo esta carpeta"), ThisFolder);
    m_scope->setToolTip(QStringLiteral("Dónde buscar: en todo, solo en la base que tienes abierta, o solo en la carpeta abierta y sus subcarpetas"));
    bar->addWidget(m_scope);

    bar->addAction(icon("edit-find"), QStringLiteral("Buscar"), this, [this] { search(m_searchBox->text().trimmed()); })->setToolTip(QStringLiteral("Buscar en los índices (Intro)"));
    bar->addAction(icon("bookmark-new"), QStringLiteral("Guardar"), this, &MainWindow::saveSearch)
        ->setToolTip(QStringLiteral("Guardar esta búsqueda en «Búsquedas» (carpeta inteligente)"));
    bar->addAction(icon("help-contents"), QStringLiteral("?"), this, &MainWindow::showSyntaxHelp)
        ->setToolTip(QStringLiteral("Ayuda de la sintaxis de búsqueda (frases, AND/OR/NOT, comodines…)"));

    // History of searches: offered as completions and kept between sessions (the last 40)
    m_history = QSettings().value(QStringLiteral("search/history")).toStringList();
    m_historyModel = new QStringListModel(m_history, this);
    auto *completer = new QCompleter(m_historyModel, this);
    completer->setCaseSensitivity(Qt::CaseInsensitive);
    completer->setFilterMode(Qt::MatchContains);
    m_searchBox->setCompleter(completer);
    connect(m_searchBox, &QLineEdit::returnPressed, this, [this] { search(m_searchBox->text().trimmed()); });
    connect(m_searchBox, &QLineEdit::textChanged, this, [this](const QString &text) {
        if (text.isEmpty()) {
            showFolderView(); // clearing the box goes back to the folder
        }
    });
}

void MainWindow::buildActionBar()
{
    auto *bar = new QToolBar(this);
    bar->setObjectName(QStringLiteral("actions"));
    bar->setToolButtonStyle(Qt::ToolButtonTextBesideIcon);
    bar->setIconSize(QSize(18, 18));
    bar->setMovable(false);

    auto make = [this, bar](const QString &text, const QIcon &ic, const QString &tip, const QKeySequence &shortcut, auto slot) {
        QAction *action = bar->addAction(ic, text);
        action->setToolTip(shortcut.isEmpty() ? tip : tip + QStringLiteral(" (%1)").arg(shortcut.toString(QKeySequence::NativeText)));
        if (!shortcut.isEmpty()) {
            action->setShortcut(shortcut);
        }
        connect(action, &QAction::triggered, this, slot);
        return action;
    };

    m_moveAction = make(QStringLiteral("Mover"), icon("go-jump", "folder-move"), QStringLiteral("Mover la selección a otra carpeta"), QKeySequence(Qt::CTRL | Qt::SHIFT | Qt::Key_M), [this] { transfer(true); });
    m_copyAction = make(QStringLiteral("Copiar"), icon("edit-copy"), QStringLiteral("Copiar la selección a otra carpeta"), QKeySequence(Qt::CTRL | Qt::SHIFT | Qt::Key_C), [this] { transfer(false); });
    m_goAction = make(QStringLiteral("Ir a"), icon("folder-open"), QStringLiteral("Ir a una carpeta"), QKeySequence(Qt::CTRL | Qt::SHIFT | Qt::Key_G), [this] { goTo(); });
    m_favoriteAction = make(QStringLiteral("Favorita"), icon("bookmark-new", "bookmarks"), QStringLiteral("Añadir o quitar esta carpeta de favoritos"), QKeySequence(Qt::CTRL | Qt::Key_D), [this] { toggleFavorite(); });
    m_favoriteAction->setCheckable(true);
    m_undoAction = make(QStringLiteral("Deshacer"), icon("edit-undo"), QStringLiteral("Deshacer lo último que se movió o copió"), QKeySequence(Qt::CTRL | Qt::SHIFT | Qt::Key_Z), [this] { undo(); });
    bar->addSeparator();

    m_summaryAction = make(QStringLiteral("Resumir"), icon("view-list-text", "text-x-generic"), QStringLiteral("Resumir con IA los ficheros seleccionados; el resumen se guarda en el Inbox"), {}, [this] {
        const QStringList files = selectedFiles();
        for (int i = 0; i < files.size() && i < 5; ++i) { // one window per document, at most five at once
            openSummary(QFileInfo(files.at(i)).fileName(), {QStringLiteral("summarize"), files.at(i), QStringLiteral("--inbox")});
        }
    });
    m_pdfAction = make(QStringLiteral("PDF"), icon("application-pdf"), QStringLiteral("Crear un PDF de los ficheros seleccionados en el Inbox"), {}, [this] {
        runJobs(QStringLiteral("Creando el PDF"), {QStringList{QStringLiteral("pdf")} + selectedFiles()});
    });
    m_ocrAction = make(QStringLiteral("OCR"), icon("document-scan", "scanner"), QStringLiteral("Reconocer el texto (OCR) de los PDF escaneados o imágenes seleccionados; el texto va al Inbox"), {}, [this] {
        QList<QStringList> jobs;
        for (const QString &file : selectedFiles()) {
            jobs.append({QStringLiteral("ocr"), file, QStringLiteral("--inbox")});
        }
        runJobs(QStringLiteral("Reconociendo el texto"), jobs);
    });
    m_translateAction = make(QStringLiteral("Traducir a mismo formato"), icon("preferences-desktop-locale", "applications-education-language"),
                             QStringLiteral("Traducir al español los documentos seleccionados y guardar el resultado en el Inbox con el mismo formato: html, texto y Markdown conservan su formato; el resto sale como PDF (con la IA configurada)"), {}, [this] {
        runJobs(QStringLiteral("Traduciendo"), {QStringList{QStringLiteral("translate")} + selectedFiles()});
    });
    m_ocrPdfAction = make(QStringLiteral("OCR a PDF"), icon("document-export", "application-pdf"),
                          QStringLiteral("Crear en el Inbox un PDF con texto (buscable y seleccionable) a partir de los PDF escaneados o imágenes seleccionados; "
                                         "sin selección, de todas las imágenes de la carpeta si es de páginas escaneadas (un único PDF)"), {}, [this] {
        QList<QStringList> jobs;
        if (selectedFiles().isEmpty()) {
            // A folder (picked, or the one being shown) that is almost all page images: the core decides and makes ONE PDF, or says it is not a scan folder
            jobs.append({QStringLiteral("ocr"), scanFolder(), QStringLiteral("--pdf")});
            runJobs(QStringLiteral("Creando el PDF de la carpeta"), jobs);
            return;
        }
        for (const QString &file : selectedFiles()) {
            jobs.append({QStringLiteral("ocr"), file, QStringLiteral("--pdf")}); // the core names it «Name - OCR.pdf» in the Inbox
        }
        runJobs(QStringLiteral("Creando el PDF con texto"), jobs);
    });

    m_pagesAction = make(QStringLiteral("Organizar páginas"), icon("view-pages-overview", "document-multiple"),
                         QStringLiteral("Girar o extraer páginas del PDF seleccionado (miniaturas; el giro no recomprime nada)"), {}, [this] { organizePages(); });

    // A new empty text or Markdown file in the folder shown (the editor of the Inbox takes it from there)
    auto *newButton = new QToolButton(bar);
    newButton->setIcon(icon("document-new"));
    newButton->setToolTip(QStringLiteral("Nuevo documento de texto o Markdown en esta carpeta"));
    newButton->setPopupMode(QToolButton::InstantPopup);
    auto *newMenu = new QMenu(newButton);
    newMenu->addAction(QStringLiteral("Documento de texto (.txt)"), this, [this] { newDocument(QStringLiteral("txt")); });
    newMenu->addAction(QStringLiteral("Documento Markdown (.md)"), this, [this] { newDocument(QStringLiteral("md")); });
    newMenu->addSeparator();
    newMenu->addAction(QIcon::fromTheme(QStringLiteral("folder-new")), QStringLiteral("Carpeta…"), this, [this] {
        if (m_folder.isEmpty() || m_center->currentIndex() != 0) {
            return;
        }
        bool ok = false;
        const QString name = QInputDialog::getText(this, QStringLiteral("Nueva carpeta"), QStringLiteral("Nombre de la carpeta:"), QLineEdit::Normal, QString(), &ok).trimmed();
        if (!ok || name.isEmpty()) {
            return;
        }
        if (QDir(m_folder).exists(name)) {
            setStatus(QStringLiteral("Ya existe «%1».").arg(name));
            return;
        }
        if (!QDir(m_folder).mkdir(name)) {
            setStatus(QStringLiteral("No se pudo crear «%1».").arg(name));
            return;
        }
        setStatus(QStringLiteral("Carpeta creada: ") + name);
        refreshFolder();
    });
    newButton->setMenu(newMenu);
    bar->insertWidget(m_moveAction, newButton);

    // Icons only for the document buttons: ten labelled buttons do not fit above a middle panel of ordinary width (the tooltips say what each does)
    m_mergeAction = make(QStringLiteral("Unir PDF"), icon("merge", "list-add"), QStringLiteral("Unir los PDF seleccionados (en el orden de la lista) en uno nuevo en el Inbox"), {}, [this] { mergePdfs(); });
    m_notesAction = make(QStringLiteral("Anotaciones"), icon("view-pim-notes", "document-edit"), QStringLiteral("Anotaciones del PDF seleccionado: sacarlas a Markdown o extraer solo las páginas anotadas (al Inbox)"), {}, [] {});
    m_similarAction = make(QStringLiteral("Parecidos"), icon("edit-find-replace", "system-search"), QStringLiteral("Documentos de los índices parecidos al seleccionado"), {}, [this] { showSimilar(); });
    m_linkAction = make(QStringLiteral("Enlace"), icon("edit-link", "insert-link"), QStringLiteral("Copiar el enlace anaquel:// del documento seleccionado (en un PDF, a la página que ves); sigue al fichero aunque lo muevas o lo renombres"), {}, [this] { copyLink(); });
    m_calibreAction = make(QStringLiteral("Calibre"), icon("application-epub+zip", "accessories-dictionary"), QStringLiteral("Abrir el libro seleccionado con el lector de Calibre (ebook-viewer)"), {}, [this] {
        const QStringList books = selectedFiles();
        if (books.size() == 1) QProcess::startDetached(QStandardPaths::findExecutable(QStringLiteral("ebook-viewer")), {books.first()});
    });
    m_epubAction = make(QStringLiteral("ePub"), icon("application-epub+zip", "accessories-dictionary"), QStringLiteral("Convertir a ePub con Calibre los ficheros seleccionados (al Inbox); con varios del mismo tipo pregunta si quieres un solo ePub o uno por fichero"), {}, [this] { convertToEpub(); });
    bar->removeAction(m_mergeAction);
    bar->removeAction(m_notesAction);
    bar->removeAction(m_pagesAction); // this one lives in the top bar (buildStrip)
    for (QAction *action : {m_summaryAction, m_pdfAction, m_ocrAction, m_translateAction, m_ocrPdfAction, m_similarAction, m_linkAction, m_calibreAction, m_epubAction}) {
        if (auto *button = qobject_cast<QToolButton *>(bar->widgetForAction(action))) {
            button->setToolButtonStyle(Qt::ToolButtonIconOnly);
        }
    }
}

// ---- data from the core ----

void MainWindow::start(const QString &folder)
{
    m_pendingFolder = folder;
    setStatus(QStringLiteral("Leyendo las bases…"));
    loadBases();
}

void MainWindow::loadBases()
{
    m_core->run({QStringLiteral("where"), QStringLiteral("--json")}, this,
                [this](int exitCode, const QByteArray &out, const QByteArray &err) { onBasesLoaded(exitCode, out, err); });
}

void MainWindow::onBasesLoaded(int exitCode, const QByteArray &out, const QByteArray &err)
{
    const QJsonObject reply = QJsonDocument::fromJson(out).object();
    if (exitCode != 0 || reply.isEmpty()) {
        setStatus(QStringLiteral("No se pudo leer la configuración: %1").arg(QString::fromUtf8(err).trimmed()));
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
    m_favorites.clear();
    for (const auto &value : reply.value(QStringLiteral("favorites")).toArray()) {
        m_favorites << value.toString();
    }
    m_inbox = reply.value(QStringLiteral("inbox")).toString();
    m_preview->setInbox(m_inbox);
    m_baseList = bases;

    m_tree->load(bases, m_favorites, m_savedSearches);
    setStatus(QStringLiteral("%1 base(s)").arg(bases.size() - 1));
    loadCatalog();
    loadSearches();
    loadFeeds();
    loadDevonthink();

    if (!m_pendingFolder.isEmpty()) {
        openFolder(m_pendingFolder);
    } else {
        m_tree->selectFirst();
    }
}

/// The folders «go to» and the pickers offer: loaded in the background at the start and after every move, so the picker opens at once.
void MainWindow::loadCatalog()
{
    m_core->run({QStringLiteral("folders"), QStringLiteral("--json")}, this, [this](int exitCode, const QByteArray &out, const QByteArray &) {
        if (exitCode != 0) {
            return;
        }
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        FolderCatalog catalog;
        for (const auto &v : reply.value(QStringLiteral("favorites")).toArray()) {
            catalog.favorites << v.toString();
        }
        for (const auto &v : reply.value(QStringLiteral("recents")).toArray()) {
            catalog.recents << v.toString();
        }
        for (const auto &v : reply.value(QStringLiteral("folders")).toArray()) {
            const QJsonObject o = v.toObject();
            catalog.folders.append({o.value(QStringLiteral("path")).toString(), o.value(QStringLiteral("base")).toString(), o.value(QStringLiteral("relative")).toString()});
        }
        m_catalog = catalog;
    });
}

void MainWindow::loadSearches()
{
    m_core->run({QStringLiteral("searches"), QStringLiteral("list"), QStringLiteral("--json")}, this, [this](int exitCode, const QByteArray &out, const QByteArray &) {
        if (exitCode != 0) {
            return;
        }
        m_savedSearches.clear();
        for (const auto &v : QJsonDocument::fromJson(out).object().value(QStringLiteral("searches")).toArray()) {
            const QJsonObject o = v.toObject();
            m_savedSearches.append({o.value(QStringLiteral("name")).toString(), o.value(QStringLiteral("query")).toString(),
                                    o.value(QStringLiteral("baseRoot")).toString(), o.value(QStringLiteral("folder")).toString()});
        }
        m_tree->setSearches(m_savedSearches);
    });
}

// ---- folder view ----

void MainWindow::showFolderView()
{
    m_center->setCurrentIndex(0);
    setStatus(m_folder);
    updateActions();
}

void MainWindow::openFolder(const QString &path)
{
    m_folder = QDir::cleanPath(path);
    m_preview->clear();
    m_dir->setUrl(QUrl::fromLocalFile(path), true);
    m_tree->revealPath(path);
    showFolderView();
}

void MainWindow::refreshFolder()
{
    m_dir->rereadDir();
}

void MainWindow::preview(const QString &path, const QStringList &terms)
{
    m_preview->showFile(path, terms);
}

void MainWindow::previewSelection()
{
    const KFileItemList items = m_dir->selectedItems();
    if (items.size() == 1 && items.first().isFile()) {
        m_preview->showFile(items.first().localPath());
    } else {
        m_preview->clear();
    }
}

void MainWindow::selectFile(const QString &path)
{
    // The folder may still be loading (a cloud drive lists slowly): the selection is made when it finishes
    m_pendingSelect = path;
    m_dir->setCurrentItem(QUrl::fromLocalFile(path));
}

// ---- the action bar ----

QStringList MainWindow::selectedPaths() const
{
    if (m_center->currentIndex() == 3) {
        return {}; // DEVONthink is read only: no file of Anaquel acts on its records
    }
    if (m_center->currentIndex() == 2) {
        return {}; // the feeds have their own buttons
    }
    if (m_center->currentIndex() == 1) {
        return m_results->selectedPaths();
    }
    QStringList paths;
    const KFileItemList items = m_dir->selectedItems();
    for (const KFileItem &item : items) {
        paths << item.localPath();
    }
    return paths;
}

QStringList MainWindow::selectedFiles() const
{
    QStringList files;
    for (const QString &path : selectedPaths()) {
        if (QFileInfo(path).isFile()) {
            files << path;
        }
    }
    return files;
}

QString MainWindow::scanFolder() const
{
    if (!selectedFiles().isEmpty() || m_center->currentIndex() != 0) {
        return {};
    }
    const QStringList picked = selectedPaths();
    if (picked.size() == 1 && QFileInfo(picked.first()).isDir()) {
        return picked.first();
    }
    return picked.isEmpty() ? m_folder : QString();
}

void MainWindow::updateActions()
{
    const bool folderView = m_center->currentIndex() == 0;
    const bool any = !selectedPaths().isEmpty() && !m_busy;
    const bool files = !selectedFiles().isEmpty() && !m_busy;

    m_moveAction->setEnabled(any);
    m_copyAction->setEnabled(any);
    m_goAction->setEnabled(true);
    m_undoAction->setEnabled(!m_busy);
    for (QAction *action : {m_summaryAction, m_pdfAction, m_ocrAction, m_translateAction}) {
        action->setEnabled(files);
    }
    m_ocrPdfAction->setEnabled(files || (!scanFolder().isEmpty() && !m_busy));
    m_pagesAction->setEnabled(selectedFiles().size() == 1 && selectedFiles().first().endsWith(QLatin1String(".pdf"), Qt::CaseInsensitive));
    const QStringList chosen = selectedFiles();
    int pdfs = 0;
    for (const QString &file : chosen) pdfs += file.endsWith(QLatin1String(".pdf"), Qt::CaseInsensitive) ? 1 : 0;
    m_mergeAction->setEnabled(pdfs >= 2 && pdfs == chosen.size());
    m_notesAction->setEnabled(true); // «Todas las anotaciones» does not need a selection; the two others check it themselves
    m_similarAction->setEnabled(chosen.size() == 1);
    m_linkAction->setEnabled(chosen.size() == 1);
    static const QStringList bookTypes = {QStringLiteral("epub"), QStringLiteral("mobi"), QStringLiteral("azw"), QStringLiteral("azw3"), QStringLiteral("kepub"), QStringLiteral("fb2")};
    m_calibreAction->setEnabled(chosen.size() == 1 && bookTypes.contains(QFileInfo(chosen.first()).suffix().toLower()) && !QStandardPaths::findExecutable(QStringLiteral("ebook-viewer")).isEmpty());
    {
        // Calibre's ebook-convert reads these; an ePub already is one
        static const QStringList convertible = {QStringLiteral("azw"), QStringLiteral("azw3"), QStringLiteral("cbz"), QStringLiteral("cbr"), QStringLiteral("chm"), QStringLiteral("djvu"), QStringLiteral("docx"), QStringLiteral("fb2"), QStringLiteral("html"), QStringLiteral("htm"), QStringLiteral("htmlz"), QStringLiteral("kepub"), QStringLiteral("lit"), QStringLiteral("lrf"), QStringLiteral("mobi"), QStringLiteral("odt"), QStringLiteral("pdb"), QStringLiteral("pdf"), QStringLiteral("prc"), QStringLiteral("rtf"), QStringLiteral("txt"), QStringLiteral("md"), QStringLiteral("markdown")};
        bool any = false;
        for (const QString &file : chosen) any = any || convertible.contains(QFileInfo(file).suffix().toLower());
        m_epubAction->setEnabled(any && !m_busy && !QStandardPaths::findExecutable(QStringLiteral("ebook-convert")).isEmpty());
    }
    m_favoriteAction->setEnabled(folderView && !m_folder.isEmpty());
    m_favoriteAction->setChecked(m_favorites.contains(m_folder));
}

void MainWindow::transfer(bool move)
{
    const QStringList paths = selectedPaths();
    if (paths.isEmpty() || m_busy) {
        setStatus(QStringLiteral("Selecciona primero lo que quieres %1.").arg(move ? QStringLiteral("mover") : QStringLiteral("copiar")));
        return;
    }
    FolderPicker picker(move ? QStringLiteral("Mover a…") : QStringLiteral("Copiar a…"), m_catalog, paths, m_core, this);
    if (picker.exec() != QDialog::Accepted) {
        return;
    }
    performTransfer(move, picker.chosenFolder(), paths);
}

void MainWindow::performTransfer(bool move, const QString &destination, const QStringList &paths, bool fromDrop)
{
    // In the folder view the focus will go to the file that takes the place of the first one moved
    const bool inFolder = m_center->currentIndex() == 0;
    const int row = inFolder && !fromDrop && m_dir->view() ? m_dir->view()->currentIndex().row() : -1;

    QStringList arguments = {move ? QStringLiteral("move") : QStringLiteral("copy"), destination};
    arguments += paths;
    arguments << QStringLiteral("--json") << QStringLiteral("--no-index"); // the index is brought up to date afterwards, in the background
    setBusy(true);
    setStatus(move ? QStringLiteral("Moviendo…") : QStringLiteral("Copiando…"));
    m_core->run(arguments, this, [this, move, destination, paths, inFolder, row](int exitCode, const QByteArray &out, const QByteArray &err) {
        setBusy(false);
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (reply.isEmpty()) {
            setStatus(QStringLiteral("No se pudo: %1").arg(QString::fromUtf8(err).trimmed()));
            return;
        }
        const int done = reply.value(QStringLiteral("items")).toArray().size();
        const auto failed = reply.value(QStringLiteral("failed")).toArray();
        QString message = QStringLiteral("%1 %2 a «%3»").arg(done).arg(move ? QStringLiteral("movidos") : QStringLiteral("copiados"), QFileInfo(destination).fileName());
        if (!failed.isEmpty()) {
            message += QStringLiteral(" — %1 con error: %2").arg(failed.size()).arg(failed.first().toObject().value(QStringLiteral("error")).toString());
        }
        Q_UNUSED(exitCode)

        // The window is free now; the indexes catch up behind it (reading files can take long on a cloud drive) and the status says when they have
        QStringList reindex = {QStringLiteral("reindex")};
        for (const auto &item : reply.value(QStringLiteral("items")).toArray()) {
            reindex << item.toObject().value(QStringLiteral("from")).toString() << item.toObject().value(QStringLiteral("to")).toString();
        }
        if (reindex.size() > 1) {
            if (!move) {
                reindex << QStringLiteral("--copy");
            }
            setStatus(message + QStringLiteral(" · actualizando el índice…"));
            m_core->run(reindex, this, [this, message](int code, const QByteArray &, const QByteArray &) {
                setStatus(message + (code == 0 ? QStringLiteral(" · índice al día") : QStringLiteral(" · el índice no se pudo actualizar («index» lo pondrá al día)")));
            });
        } else {
            setStatus(message);
        }

        if (inFolder) {
            if (move) {
                m_selectRowAfterLoad = row;
            }
            refreshFolder();
        } else if (move) {
            m_results->markGone(paths);
        }
        loadCatalog(); // the destination is now the most recent
    });
}

void MainWindow::handleDrop(const QList<QUrl> &urls, const QString &destination, Qt::KeyboardModifiers modifiers)
{
    QStringList paths;
    for (const QUrl &url : urls) {
        if (url.isLocalFile()) {
            paths << url.toLocalFile();
        }
    }
    if (paths.isEmpty() || destination.isEmpty() || m_busy) {
        return;
    }
    // As in the Windows app: Ctrl copies, Shift moves, and with neither a drop within the same disk moves and between disks copies
    bool move;
    if (modifiers & Qt::ControlModifier) {
        move = false;
    } else if (modifiers & Qt::ShiftModifier) {
        move = true;
    } else {
        move = QStorageInfo(paths.first()).rootPath() == QStorageInfo(destination).rootPath();
    }
    performTransfer(move, destination, paths, true);
}

void MainWindow::goTo()
{
    FolderPicker picker(QStringLiteral("Ir a…"), m_catalog, {}, m_core, this);
    if (picker.exec() == QDialog::Accepted) {
        m_searchBox->blockSignals(true);
        m_searchBox->clear();
        m_searchBox->blockSignals(false);
        openFolder(picker.chosenFolder());
    }
}

void MainWindow::undo()
{
    setBusy(true);
    setStatus(QStringLiteral("Deshaciendo…"));
    m_core->run({QStringLiteral("undo"), QStringLiteral("--json")}, this, [this](int, const QByteArray &out, const QByteArray &err) {
        setBusy(false);
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (reply.isEmpty()) {
            setStatus(QStringLiteral("No se pudo deshacer: %1").arg(QString::fromUtf8(err).trimmed()));
            return;
        }
        if (!reply.value(QStringLiteral("undone")).toBool()) {
            setStatus(QStringLiteral("No hay nada que deshacer."));
            return;
        }
        const int restored = reply.value(QStringLiteral("restored")).toInt();
        setStatus(reply.value(QStringLiteral("copy")).toBool() ? QStringLiteral("%1 copia(s) enviadas a la papelera").arg(restored)
                                                              : QStringLiteral("%1 devuelto(s) a su sitio").arg(restored));
        refreshFolder();
        loadCatalog();
    });
}

void MainWindow::toggleFavorite()
{
    if (m_folder.isEmpty()) {
        return;
    }
    const bool add = !m_favorites.contains(m_folder);
    m_core->run({QStringLiteral("favorites"), add ? QStringLiteral("add") : QStringLiteral("remove"), m_folder}, this, [this, add](int exitCode, const QByteArray &, const QByteArray &err) {
        if (exitCode != 0) {
            setStatus(QString::fromUtf8(err).trimmed());
            updateActions();
            return;
        }
        if (add) {
            m_favorites << m_folder;
            m_catalog.favorites << m_folder;
        } else {
            m_favorites.removeAll(m_folder);
            m_catalog.favorites.removeAll(m_folder);
        }
        m_tree->setFavorites(m_favorites);
        updateActions();
        setStatus(add ? QStringLiteral("Carpeta añadida a favoritos") : QStringLiteral("Carpeta quitada de favoritos"));
    });
}

/// Runs core commands one after another (summaries, PDFs, OCR…), keeping the window usable; what they save lands in the Inbox.
void MainWindow::runJobs(const QString &title, const QList<QStringList> &jobs)
{
    if (m_busy || jobs.isEmpty() || (jobs.first().size() < 2)) {
        return;
    }
    setBusy(true);
    auto saved = std::make_shared<QStringList>();
    auto summary = std::make_shared<QString>();
    auto errors = std::make_shared<QStringList>();
    auto step = std::make_shared<std::function<void(int)>>();
    *step = [this, title, jobs, saved, errors, summary, step](int index) {
        if (index >= jobs.size()) {
            setBusy(false);
            setStatus(!saved->isEmpty() ? saved->join(QStringLiteral("  ·  ")) : !summary->isEmpty() ? title + QStringLiteral(": ") + *summary : title + QStringLiteral(": nada que guardar"));
            if (!errors->isEmpty()) {
                QMessageBox::warning(this, title, errors->join(QStringLiteral("\n")));
            }
            if (m_center->currentIndex() == 0 && m_folder == m_inbox) {
                refreshFolder();
            }
            *step = nullptr; // breaks the reference cycle of the closure
            return;
        }
        setStatus(QStringLiteral("%1 (%2/%3)…").arg(title).arg(index + 1).arg(jobs.size()));
        m_core->run(jobs.at(index), this, [this, saved, errors, summary, step, index](int exitCode, const QByteArray &out, const QByteArray &err) {
            for (const QString &line : QString::fromUtf8(out).split(QLatin1Char('\n'), Qt::SkipEmptyParts)) {
                if (line.contains(QLatin1String("cambio(s)")) || line.trimmed().startsWith(QLatin1String("Terminado:"))) {
                    *summary = line.trimmed();
                }
                if (line.startsWith(QLatin1String("PDF:")) || line.startsWith(QLatin1String("Guardado en el Inbox:")) || line.startsWith(QLatin1String("Texto reconocido:")) || line.startsWith(QLatin1String("PDF con texto:"))) {
                    saved->append(QFileInfo(line.section(QLatin1Char(':'), 1).trimmed().section(QStringLiteral("  ("), 0, 0)).fileName());
                }
            }
            if (exitCode != 0) {
                const QStringList lines = QString::fromUtf8(err).split(QLatin1Char('\n'), Qt::SkipEmptyParts);
                errors->append(lines.isEmpty() ? QStringLiteral("Falló (código %1).").arg(exitCode) : lines.last().trimmed());
            }
            (*step)(index + 1);
        });
    };
    (*step)(0);
}

// ---- search ----

void MainWindow::search(const QString &query)
{
    if (m_center->currentIndex() == 3) {
        m_dt->search(query); // with DEVONthink in view the search box searches there
        return;
    }
    if (query.isEmpty()) {
        showFolderView();
        return;
    }
    m_lastQuery = query;
    m_history.removeAll(query);
    m_history.prepend(query);
    while (m_history.size() > 40) {
        m_history.removeLast();
    }
    m_historyModel->setStringList(m_history);
    QSettings().setValue(QStringLiteral("search/history"), m_history);
    const bool byName = m_searchKind->currentData().toInt() == ByName;
    QStringList arguments = {byName ? QStringLiteral("names") : QStringLiteral("search"), QStringLiteral("--json"), QStringLiteral("--max"), QStringLiteral("100")};
    const int scope = m_scope->currentData().toInt();
    const BaseInfo base = m_tree->baseFor(m_folder);
    if (scope != AllBases && !base.name.isEmpty()) {
        arguments << QStringLiteral("--base") << base.name;
        if (scope == ThisFolder && m_folder != base.root && m_folder.startsWith(base.root + QLatin1Char('/'))) {
            arguments << QStringLiteral("--folder") << m_folder.mid(base.root.length() + 1);
        }
    }
    if (byName) {
        arguments << query.split(QLatin1Char(' '), Qt::SkipEmptyParts); // the core wants the words apart: all of them must be in the path
    } else {
        arguments << query;
    }
    runSearch(arguments, query);
}

void MainWindow::runSavedSearch(const QString &name)
{
    for (const SavedSearchInfo &saved : std::as_const(m_savedSearches)) {
        if (saved.name == name) {
            m_searchBox->blockSignals(true);
            m_searchBox->setText(saved.query);
            m_searchBox->blockSignals(false);
            m_lastQuery = saved.query;
        }
    }
    runSearch({QStringLiteral("searches"), QStringLiteral("run"), name, QStringLiteral("--json"), QStringLiteral("--max"), QStringLiteral("100")}, name);
}

void MainWindow::runSearch(const QStringList &arguments, const QString &label)
{
    setStatus(QStringLiteral("Buscando «%1»…").arg(label));
    m_core->run(arguments, this, [this, label](int exitCode, const QByteArray &out, const QByteArray &err) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (exitCode != 0 || reply.isEmpty()) {
            const QString message = QString::fromUtf8(err).trimmed();
            setStatus(message.isEmpty() ? QStringLiteral("La búsqueda no devolvió resultados.") : message);
            return;
        }
        m_results->setResults(reply);
        m_center->setCurrentIndex(1);
        m_preview->clear();
        const int total = reply.value(QStringLiteral("total")).toInt();
        const int shown = reply.value(QStringLiteral("hits")).toArray().size();
        setStatus(QStringLiteral("«%1»: %2 resultado(s)%3").arg(label).arg(total).arg(shown < total ? QStringLiteral(" (se muestran %1)").arg(shown) : QString()));
        if (shown > 0) {
            m_results->setCurrentRow(0);
        }
        updateActions();
    });
}

void MainWindow::saveSearch()
{
    const QString query = m_searchBox->text().trimmed();
    if (query.isEmpty()) {
        setStatus(QStringLiteral("Escribe primero la búsqueda que quieres guardar."));
        return;
    }
    if (m_searchKind->currentData().toInt() == ByName) {
        setStatus(QStringLiteral("Solo las búsquedas por contenido se pueden guardar."));
        return;
    }
    bool ok = false;
    const QString name = QInputDialog::getText(this, QStringLiteral("Guardar búsqueda"), QStringLiteral("Nombre de la búsqueda:"), QLineEdit::Normal, query, &ok).trimmed();
    if (!ok || name.isEmpty()) {
        return;
    }
    QStringList arguments = {QStringLiteral("searches"), QStringLiteral("add"), name, query};
    const int scope = m_scope->currentData().toInt();
    const BaseInfo base = m_tree->baseFor(m_folder);
    if (scope != AllBases && !base.name.isEmpty()) {
        arguments << QStringLiteral("--base") << base.name;
        if (scope == ThisFolder && m_folder != base.root && m_folder.startsWith(base.root + QLatin1Char('/'))) {
            arguments << QStringLiteral("--folder") << m_folder.mid(base.root.length() + 1);
        }
    }
    m_core->run(arguments, this, [this, name](int exitCode, const QByteArray &, const QByteArray &err) {
        if (exitCode != 0) {
            setStatus(QString::fromUtf8(err).trimmed());
            return;
        }
        setStatus(QStringLiteral("Búsqueda «%1» guardada").arg(name));
        loadSearches();
    });
}

void MainWindow::showSyntaxHelp()
{
    QMessageBox box(this);
    box.setWindowTitle(QStringLiteral("Sintaxis de búsqueda"));
    box.setIcon(QMessageBox::Information);
    box.setTextFormat(Qt::RichText);
    box.setText(QStringLiteral(
        "<b>Sintaxis de búsqueda</b> (sin distinguir mayúsculas ni acentos)<ul>"
        "<li><code>faro verne</code> — todas las palabras (AND por defecto)</li>"
        "<li><code>\"el faro del fin\"</code> — la frase exacta</li>"
        "<li><code>faro OR zorro</code> — cualquiera de las dos</li>"
        "<li><code>faro NOT zorro</code> o <code>faro -zorro</code> — sin esa palabra; <code>+faro</code> la exige</li>"
        "<li><code>(faro OR zorro) verne</code> — agrupar con paréntesis</li>"
        "<li><code>zor*</code>, <code>*orro</code>, <code>z?rro</code> — comodines</li>"
        "<li><code>zorro~</code> — palabras parecidas; <code>\"faro mundo\"~3</code> — cercanas</li>"
        "<li><code>faro^2 verne</code> — da más peso a una palabra</li>"
        "<li><code>name:faro</code> / <code>content:faro</code> — solo en el nombre o solo en el texto</li>"
        "<li><code>ext:pdf</code> — por tipo de fichero</li></ul>"));
    box.exec();
}

void MainWindow::backToFolder()
{
    m_searchBox->blockSignals(true);
    m_searchBox->clear();
    m_searchBox->blockSignals(false);
    showFolderView();
}

void MainWindow::goToResultFolder()
{
    const QString path = m_results->currentPath();
    if (path.isEmpty()) {
        return;
    }
    backToFolder();
    openFolder(QFileInfo(path).absolutePath());
    selectFile(path);
}

// ---- small things ----

void MainWindow::setStatus(const QString &message)
{
    m_status->setText(message);
}

void MainWindow::setBusy(bool busy)
{
    m_busy = busy;
    m_progress->setVisible(busy);
    updateActions();
}

void MainWindow::grabPicker(const QString &file, const QString &output)
{
    auto *picker = new FolderPicker(QStringLiteral("Mover a…"), m_catalog, {file}, m_core, this);
    picker->setAttribute(Qt::WA_DeleteOnClose);
    picker->show();
    QTimer::singleShot(5000, picker, [picker, output] {
        picker->grab().save(output);
        picker->close();
    });
}

void MainWindow::closeEvent(QCloseEvent *event)
{
    if (m_audioDialog && m_audioDialog->running() && (m_quitting || !m_tray)) {
        if (QMessageBox::question(this, QStringLiteral("Audio"), QStringLiteral("Se está procesando audio. ¿Salir y cancelarlo?")) != QMessageBox::Yes) {
            event->ignore();
            m_quitting = false;
            return;
        }
    }
    if (!m_quitting && m_tray && m_tray->isVisible() && QSettings().value(QStringLiteral("tray/closeToTray"), true).toBool()) {
        QSettings().setValue(QStringLiteral("window/geometry"), saveGeometry());
        hide();
        if (!QSettings().value(QStringLiteral("tray/hintShown"), false).toBool()) {
            QSettings().setValue(QStringLiteral("tray/hintShown"), true);
            m_tray->showMessage(QStringLiteral("Anaquel sigue activo"), QStringLiteral("Está en la bandeja del sistema. Para salir de verdad: clic derecho en el icono › Salir."), QSystemTrayIcon::Information, 6000);
        }
        event->ignore();
        return;
    }
    if (!m_preview->confirmLeave()) {
        event->ignore();
        return;
    }
    m_preview->rememberPosition(true);
    QSettings().setValue(QStringLiteral("window/geometry"), saveGeometry());
    QMainWindow::closeEvent(event);
}

void MainWindow::testTransfer(bool move, const QString &file, const QString &destination)
{
    selectFile(file);
    performTransfer(move, destination, {file});
}

void MainWindow::testUndo()
{
    undo();
}

void MainWindow::testFavorite()
{
    m_favoriteAction->trigger();
}

void MainWindow::testDrop(const QString &file, const QString &folder)
{
    handleDrop({QUrl::fromLocalFile(file)}, folder, Qt::NoModifier);
}

void MainWindow::testDrag()
{
    // What a drag of the selection would carry, and whether the view lets the user start one
    QAbstractItemView *view = m_dir->view();
    QModelIndexList nameColumn;
    for (const QModelIndex &index : view->selectionModel()->selectedIndexes()) {
        if (index.column() == 0) {
            nameColumn << index;
        }
    }
    const QMimeData *data = view->model()->mimeData(nameColumn);
    QStringList urls;
    if (data) {
        for (const QUrl &url : data->urls()) {
            urls << url.toLocalFile();
        }
    }
    fprintf(stderr, "arrastrar-activado: %d modo: %d seleccion: %d filas: %d tipos: %s direcciones: %s\n", int(view->dragEnabled()), int(view->dragDropMode()), int(m_dir->selectedItems().size()),
            int(view->selectionModel()->selectedRows().size()), qPrintable(data ? data->formats().join(QLatin1Char(',')) : QString()), qPrintable(urls.join(QLatin1Char(' '))));
}

// ---------------- the strip (bases, indexes, web capture, rules) and the rail ----------------

void MainWindow::buildStrip()
{
    auto *bar = addToolBar(QStringLiteral("Bases"));
    bar->setMovable(false);
    bar->setObjectName(QStringLiteral("strip"));
    bar->setToolButtonStyle(Qt::ToolButtonTextBesideIcon);
    bar->setIconSize(QSize(18, 18));

    bar->addAction(icon("folder-add", "list-add"), QStringLiteral("Añadir base"), this, &MainWindow::addBase)->setToolTip(QStringLiteral("Añadir una carpeta como base de datos"));
    bar->addAction(icon("folder-remove", "list-remove"), QStringLiteral("Quitar base"), this, &MainWindow::removeBase)
        ->setToolTip(QStringLiteral("Quitar la base seleccionada de la lista (no borra nada)"));
    bar->addSeparator();
    bar->addAction(icon("database-index", "view-list-details"), QStringLiteral("Índices"), this, [this] { openIndexes(); })->setToolTip(QStringLiteral("Crear y actualizar los índices de búsqueda"));
    m_updateAction = bar->addAction(icon("view-refresh"), QStringLiteral("Actualizar índices"), this, &MainWindow::toggleBackgroundIndex);
    m_updateAction->setToolTip(QStringLiteral("Actualizar todos los índices en segundo plano (otro clic la pausa)"));
    bar->addSeparator();
    bar->addAction(icon("internet-web-browser", "applications-internet"), QStringLiteral("Captura web"), this, &MainWindow::captureWeb)
        ->setToolTip(QStringLiteral("Guardar una página web como PDF y/o Markdown en el Inbox"));
    bar->addAction(icon("audio-input-microphone"), QStringLiteral("Nota de audio"), this, &MainWindow::recordAudioNote)->setToolTip(QStringLiteral("Grabar una nota de voz: al cerrar la ventana se guarda como NotaAudio - fecha.wav en el Inbox"));
    bar->addSeparator();
    bar->addAction(m_pagesAction);
    bar->addAction(m_mergeAction);
    auto *notesButton = new QToolButton(bar);
    notesButton->setDefaultAction(m_notesAction);
    notesButton->setPopupMode(QToolButton::InstantPopup);
    notesButton->setToolButtonStyle(Qt::ToolButtonTextBesideIcon);
    auto *notesMenu = new QMenu(notesButton);
    notesMenu->addAction(QStringLiteral("Sacar las anotaciones a Markdown (Nombre - notas.md)"), this, [this] {
        const QStringList files = selectedFiles();
        if (files.size() == 1) runJobs(QStringLiteral("Sacando las anotaciones"), {{QStringLiteral("pdf-notes"), files.first(), QStringLiteral("--markdown"), QStringLiteral("--inbox")}});
    });
    notesMenu->addAction(QStringLiteral("Extraer las páginas con anotaciones (Nombre - notas.pdf)"), this, [this] {
        const QStringList files = selectedFiles();
        if (files.size() == 1) runJobs(QStringLiteral("Extrayendo las páginas anotadas"), {{QStringLiteral("pdf-notes"), files.first(), QStringLiteral("--extract-pages")}});
    });
    notesMenu->addSeparator();
    notesMenu->addAction(QStringLiteral("Todas las anotaciones…"), this, &MainWindow::showAllAnnotations);
    notesButton->setMenu(notesMenu);
    bar->addWidget(notesButton);
    bar->addSeparator();
    bar->addAction(icon("system-run", "media-playback-start"), QStringLiteral("Reglas"), this, &MainWindow::runRules)
        ->setToolTip(QStringLiteral("Ejecutar las reglas sobre los ficheros seleccionados (se crean con «anaquel-core rules add»)"));
    if (auto *rulesButton = qobject_cast<QToolButton *>(bar->widgetForAction(bar->actions().last()))) {
        rulesButton->setContextMenuPolicy(Qt::CustomContextMenu);
        connect(rulesButton, &QWidget::customContextMenuRequested, this, [this, rulesButton](const QPoint &pos) {
            m_core->run({QStringLiteral("rules"), QStringLiteral("list"), QStringLiteral("--json")}, this, [this, rulesButton, pos](int, const QByteArray &out, const QByteArray &) {
                const QJsonArray rules = QJsonDocument::fromJson(out).object().value(QStringLiteral("rules")).toArray();
                QMenu menu(this);
                menu.addSection(QStringLiteral("Ejecutar solo una regla"));
                for (const QJsonValue &value : rules) {
                    const QString name = value.toObject().value(QStringLiteral("name")).toString();
                    menu.addAction(name, this, [this, name] {
                        const QStringList files = selectedFiles();
                        if (files.isEmpty()) {
                            setStatus(QStringLiteral("Selecciona antes los ficheros."));
                            return;
                        }
                        runJobs(QStringLiteral("Ejecutando «%1»").arg(name), {QStringList{QStringLiteral("rules"), QStringLiteral("run"), QStringLiteral("--only"), name} + files});
                    });
                }
                if (rules.isEmpty()) menu.addAction(QStringLiteral("No hay reglas"))->setEnabled(false);
                menu.exec(rulesButton->mapToGlobal(pos));
            });
        });
    }

    auto *spacer = new QWidget(bar);
    spacer->setSizePolicy(QSizePolicy::Expanding, QSizePolicy::Preferred);
    bar->addWidget(spacer);
    m_layoutAction = bar->addAction(icon("view-split-top-bottom", "view-split-left-right"), QStringLiteral("Disposición"));
    m_layoutAction->setCheckable(true);
    m_layoutAction->setToolTip(QStringLiteral("Vista previa debajo de la lista (útil en pantallas estrechas) o a su derecha"));
    connect(m_layoutAction, &QAction::toggled, this, &MainWindow::setVerticalLayout);
    bar->addAction(icon("help-keybord", "input-keyboard"), QStringLiteral("Atajos"), this, &MainWindow::showShortcuts)->setToolTip(QStringLiteral("Chuleta de atajos de teclado"));
    bar->addAction(icon("application-exit"), QStringLiteral("Salir"), this, &MainWindow::quitApplication)->setToolTip(QStringLiteral("Salir de Anaquel del todo (Ctrl+Q); la X de la ventana la deja en la bandeja"));
}

void MainWindow::buildRail()
{
    auto *rail = new QToolBar(QStringLiteral("Panel"), this);
    rail->setObjectName(QStringLiteral("rail"));
    rail->setMovable(false);
    rail->setToolButtonStyle(Qt::ToolButtonIconOnly);
    rail->setIconSize(QSize(26, 26));
    addToolBar(Qt::LeftToolBarArea, rail);

    rail->addAction(icon("mail-folder-inbox"), QStringLiteral("Inbox"), this, [this] { backToFolder(); openFolder(m_inbox); })->setToolTip(QStringLiteral("Ir al Inbox"));
    rail->addAction(icon("application-rss+xml", "rss"), QStringLiteral("Feeds"), this, [this] { showFeeds(m_feeds->currentSource()); })->setToolTip(QStringLiteral("Ir a los feeds"));
    rail->addAction(icon("waveform", "audio-x-generic"), QStringLiteral("Audio"), this, &MainWindow::processAudio)
        ->setToolTip(QStringLiteral("Procesar los audios (los seleccionados o los de la carpeta de entrada): limpiar, transcribir y resumir; el resultado va al Inbox"));
    rail->addAction(icon("document-edit-verify", "emblem-checked"), QStringLiteral("Verificar"), this, [this] {
        auto *dialog = new VerifyDialog(m_core, this);
        dialog->setAttribute(Qt::WA_DeleteOnClose);
        dialog->show();
    })->setToolTip(QStringLiteral("Verificar ficheros: detectar lo nuevo, cambiado o borrado en las bases"));
    rail->addAction(icon("document-edit"), QStringLiteral("Anotar PDF"), this, &MainWindow::annotatePdf)
        ->setToolTip(QStringLiteral("Anotar PDF: abre el PDF seleccionado en Okular, que anota y guarda en el propio PDF"));
    rail->addAction(icon("edit-select-all", "dialog-question"), QStringLiteral("Preguntar a la selección"), this, [this] { askQuestion(true); })
        ->setToolTip(QStringLiteral("Preguntar a la selección: la IA responde solo con los ficheros seleccionados, sin buscar antes"));
    rail->addAction(icon("dialog-question"), QStringLiteral("Preguntar"), this, [this] { askQuestion(false); })
        ->setToolTip(QStringLiteral("Preguntar a tus documentos: la IA responde con pasajes de los índices y cita las fuentes"));
    rail->addAction(icon("edit-copy"), QStringLiteral("Duplicados"), this, [this] {
        auto *dialog = new DuplicatesDialog(m_core, this);
        dialog->setAttribute(Qt::WA_DeleteOnClose);
        connect(dialog, &DuplicatesDialog::filesChanged, this, [this] { refreshFolder(); loadCatalog(); });
        dialog->show();
    })->setToolTip(QStringLiteral("Duplicados: busca ficheros con el mismo contenido en los índices y envía los sobrantes a la papelera"));

    auto *spacer = new QWidget(rail);
    spacer->setSizePolicy(QSizePolicy::Preferred, QSizePolicy::Expanding);
    rail->addWidget(spacer);

    rail->addAction(icon("help-about"), QStringLiteral("Acerca de"), this, &MainWindow::showAbout)->setToolTip(QStringLiteral("Acerca de Anaquel"));
    rail->addAction(icon("configure"), QStringLiteral("Configuración"), this, [this] { openSettings(); })->setToolTip(QStringLiteral("Inteligencia artificial, carpeta monitorizada y audio"));
    rail->addAction(icon("view-list-text", "text-x-log"), QStringLiteral("Registro"), this, [this] {
        auto *dialog = new LogDialog(this);
        dialog->setAttribute(Qt::WA_DeleteOnClose);
        dialog->show();
    })->setToolTip(QStringLiteral("Ver lo que han registrado los servicios de Anaquel"));
}

void MainWindow::addBase()
{
    const QString folder = QFileDialog::getExistingDirectory(this, QStringLiteral("Carpeta que será una base"), QDir::homePath());
    if (folder.isEmpty()) {
        return;
    }
    m_core->run({QStringLiteral("bases"), QStringLiteral("add"), folder}, this, [this, folder](int exitCode, const QByteArray &out, const QByteArray &err) {
        if (exitCode != 0) {
            QMessageBox::warning(this, QStringLiteral("Añadir base"), lastLineOf(err, out));
            return;
        }
        loadBases();
        if (QMessageBox::question(this, QStringLiteral("Añadir base"), QStringLiteral("Base añadida. ¿Crear ahora su índice de búsqueda?\n(Primero los nombres, y el contenido después; se puede pausar.)")) == QMessageBox::Yes) {
            openIndexes(folder);
        }
    });
}

void MainWindow::removeBase()
{
    const BaseInfo base = m_tree->baseFor(m_folder);
    if (base.name.isEmpty() || base.isInbox) {
        setStatus(QStringLiteral("Abre primero una carpeta de la base que quieres quitar."));
        return;
    }
    // As in the Windows app: the base leaves the list and its index is deleted (an update brings it back); no file of the base is touched
    if (QMessageBox::question(this, QStringLiteral("Quitar base"),
                              QStringLiteral("¿Quitar «%1» de las bases?\n\nSe borra su índice de búsqueda (se puede reconstruir con una actualización). "
                                             "No se borra ningún fichero de la carpeta.").arg(base.name)) != QMessageBox::Yes) {
        return;
    }
    m_core->run({QStringLiteral("bases"), QStringLiteral("remove"), base.root, QStringLiteral("--json")}, this, [this, base](int exitCode, const QByteArray &out, const QByteArray &err) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (reply.isEmpty()) {
            QMessageBox::warning(this, QStringLiteral("Quitar base"), lastLineOf(err, out));
            return;
        }
        if (exitCode != 0) {
            QMessageBox::warning(this, QStringLiteral("Quitar base"), reply.value(QStringLiteral("problem")).toString());
        }
        setStatus(QStringLiteral("Base «%1» quitada").arg(base.name) + (reply.value(QStringLiteral("indexDeleted")).toBool() ? QStringLiteral(" y su índice borrado") : QString()));
        if (m_folder == base.root || m_folder.startsWith(base.root + QLatin1Char('/'))) {
            openFolder(m_inbox); // the folder shown belonged to the base that is gone from the list
        }
        loadBases();
    });
}

void MainWindow::openIndexes(const QString &onlyRoot)
{
    auto *dialog = new IndexesDialog(m_core, m_baseList, this, onlyRoot);
    dialog->setAttribute(Qt::WA_DeleteOnClose);
    connect(dialog, &IndexesDialog::indexesChanged, this, [this] { loadBases(); });
    dialog->show();
}

/// «Actualizar índices»: every index in the background, with its progress in the status bar; another click pauses (what is done stays).
void MainWindow::toggleBackgroundIndex()
{
    if (m_indexProcess) {
        ::kill(static_cast<pid_t>(m_indexProcess->processId()), SIGINT);
        setStatus(QStringLiteral("Pausando la actualización de los índices…"));
        return;
    }
    m_indexProcess = m_core->spawn({QStringLiteral("index"), QStringLiteral("--known"), QStringLiteral("--names-first")}, this);
    m_updateAction->setText(QStringLiteral("Pausar índices"));
    m_updateAction->setIcon(icon("media-playback-pause"));
    m_progress->show();
    connect(m_indexProcess, &QProcess::readyReadStandardError, this, [this] {
        QString text = QString::fromUtf8(m_indexProcess->readAllStandardError());
        text.replace(QLatin1Char('\r'), QLatin1Char('\n'));
        const QStringList lines = text.split(QLatin1Char('\n'), Qt::SkipEmptyParts);
        if (!lines.isEmpty()) {
            setStatus(QStringLiteral("Índices: ") + lines.last().trimmed());
        }
    });
    connect(m_indexProcess, &QProcess::finished, this, [this](int exitCode) {
        setStatus(exitCode == 130 ? QStringLiteral("Índices en pausa: lo hecho está guardado") : exitCode == 0 ? QStringLiteral("Índices al día") : QStringLiteral("Los índices terminaron con avisos"));
        m_indexProcess->deleteLater();
        m_indexProcess = nullptr;
        m_updateAction->setText(QStringLiteral("Actualizar índices"));
        m_updateAction->setIcon(icon("view-refresh"));
        m_progress->setVisible(m_busy);
        loadBases();
    });
}

void MainWindow::captureWeb()
{
    WebCaptureDialog dialog(m_core, this);
    connect(&dialog, &WebCaptureDialog::captured, this, [this] {
        if (m_center->currentIndex() == 0 && m_folder == m_inbox) {
            refreshFolder();
        }
    });
    dialog.exec();
}

void MainWindow::runRules()
{
    const QStringList files = selectedFiles();
    if (files.isEmpty()) {
        setStatus(QStringLiteral("Selecciona primero los ficheros a los que aplicar las reglas."));
        return;
    }
    runJobs(QStringLiteral("Aplicando las reglas"), {QStringList{QStringLiteral("rules"), QStringLiteral("run")} + files});
}

void MainWindow::processAudio()
{
    // The selected audios, or (with none selected) the ones in the input folder of the audio settings
    static const QStringList extensions = {QStringLiteral("m4a"), QStringLiteral("mp3"), QStringLiteral("wav"), QStringLiteral("flac"), QStringLiteral("ogg"), QStringLiteral("opus"),
                                           QStringLiteral("aac"), QStringLiteral("wma"), QStringLiteral("mp4"), QStringLiteral("aiff")};
    QStringList audios;
    for (const QString &file : selectedFiles()) {
        if (extensions.contains(QFileInfo(file).suffix().toLower())) {
            audios << file;
        }
    }
    if (!m_audioDialog) {
        m_audioDialog = new AudioDialog(m_core, this);
        m_audioDialog->setAttribute(Qt::WA_DeleteOnClose, false);
        connect(m_audioDialog, &AudioDialog::finished, this, [this] {
            if (m_center->currentIndex() == 0 && m_folder == m_inbox) {
                refreshFolder();
            }
        });
    }
    m_audioDialog->addFiles(audios);
    m_audioDialog->show();
    m_audioDialog->raise();
    m_audioDialog->activateWindow();
}

void MainWindow::annotatePdf()
{
    QString pdf;
    for (const QString &file : selectedFiles()) {
        if (QFileInfo(file).suffix().compare(QLatin1String("pdf"), Qt::CaseInsensitive) == 0) {
            pdf = file;
            break;
        }
    }
    if (pdf.isEmpty()) {
        pdf = QFileDialog::getOpenFileName(this, QStringLiteral("PDF que se anota"), m_folder.isEmpty() ? QDir::homePath() : m_folder, QStringLiteral("PDF (*.pdf)"));
    }
    if (!pdf.isEmpty() && !QProcess::startDetached(QStringLiteral("okular"), {pdf})) {
        setStatus(QStringLiteral("No se pudo abrir Okular (¿está instalado?)."));
    }
}

void MainWindow::askQuestion(bool selectionOnly)
{
    const QStringList files = selectionOnly ? selectedFiles() : QStringList();
    if (selectionOnly && files.isEmpty()) {
        setStatus(QStringLiteral("Selecciona primero los ficheros a los que quieres preguntar."));
        return;
    }
    auto *dialog = new AskDialog(m_core, files, m_inbox, this);
    dialog->setAttribute(Qt::WA_DeleteOnClose);
    dialog->show();
}

void MainWindow::showAbout()
{
    showAboutDialog(m_core, this);
}

namespace {
}

void MainWindow::grabDialog(const QString &name, const QString &output)
{
    QDialog *dialog = nullptr;
    if (name == QLatin1String("indexes-run")) {
        QString root;
        for (const BaseInfo &base : std::as_const(m_baseList)) {
            if (!base.isInbox) {
                root = base.root;
                break;
            }
        }
        dialog = new IndexesDialog(m_core, m_baseList, this, root);
    } else if (name.startsWith(QLatin1String("ask:"))) {
        auto *ask = new AskDialog(m_core, {}, m_inbox, this);
        ask->askNow(name.mid(4));
        dialog = ask;
    } else if (name == QLatin1String("indexes")) {
        dialog = new IndexesDialog(m_core, m_baseList, this);
    } else if (name == QLatin1String("ask")) {
        dialog = new AskDialog(m_core, {}, m_inbox, this);
    } else if (name == QLatin1String("verify")) {
        dialog = new VerifyDialog(m_core, this);
    } else if (name == QLatin1String("duplicates")) {
        dialog = new DuplicatesDialog(m_core, this);
    } else if (name == QLatin1String("web")) {
        dialog = new WebCaptureDialog(m_core, this);
    } else if (name == QLatin1String("settings")) {
        dialog = new SettingsDialog(m_core, this);
        if (const auto *tabs = dialog->findChild<QTabWidget *>()) {
            const_cast<QTabWidget *>(tabs)->setCurrentIndex(qEnvironmentVariableIntValue("ANAQUEL_TEST_TAB"));
        }
    } else if (name == QLatin1String("audio")) {
        auto *audioTest = new AudioDialog(m_core, this);
        audioTest->addFiles(qEnvironmentVariable("ANAQUEL_TEST_AUDIO").split(QLatin1Char(':'), Qt::SkipEmptyParts));
        for (auto *check : audioTest->findChildren<QCheckBox *>()) {
            if (check->text() != QStringLiteral("Limpiar el ruido")) {
                check->setChecked(false);
            }
        }
        QTimer::singleShot(500, audioTest, [audioTest] {
            for (auto *push : audioTest->findChildren<QPushButton *>()) {
                if (push->text() == QStringLiteral("Procesar")) {
                    push->click();
                }
            }
        });
        if (qEnvironmentVariableIsSet("ANAQUEL_TEST_CANCEL")) {
            QTimer::singleShot(4500, audioTest, [audioTest] {
                for (auto *push : audioTest->findChildren<QPushButton *>()) {
                    if (push->text() == QStringLiteral("Cancelar")) {
                        push->click();
                    }
                }
            });
        }
        dialog = audioTest;
    } else if (name == QLatin1String("about")) {
        showAboutDialog(m_core, this);
        QTimer::singleShot(2500, this, [this, output] {
            for (QDialog *open : findChildren<QDialog *>()) {
                if (open->isVisible()) {
                    open->grab().save(output);
                    open->close();
                }
            }
            QApplication::quit();
        });
        return;
    } else if (name == QLatin1String("pages")) {
        dialog = new PdfPagesDialog(m_core, qEnvironmentVariable("ANAQUEL_TEST_PDF"), m_inbox, this);
    } else if (name == QLatin1String("summary")) {
        dialog = new SummaryDialog(m_core, QStringLiteral("prueba"), qEnvironmentVariable("ANAQUEL_TEST_SUMMARY").split(QLatin1Char('|')), this);
    } else if (name == QLatin1String("annotations")) {
        auto *annotations = new AnnotationsDialog(m_core, qEnvironmentVariable("ANAQUEL_TEST_FOLDER"), m_inbox, this);
        QTimer::singleShot(500, annotations, [annotations] {
            for (auto *push : annotations->findChildren<QPushButton *>()) {
                if (push->text() == QStringLiteral("Buscar anotaciones")) push->click();
            }
        });
        dialog = annotations;
    } else if (name == QLatin1String("log")) {
        dialog = new LogDialog(this);
    }
    if (!dialog) {
        return;
    }
    dialog->setAttribute(Qt::WA_DeleteOnClose);
    dialog->show();
    QTimer::singleShot(name.startsWith(QLatin1String("ask:")) ? 105000 : 8000, dialog, [dialog, output] {
        dialog->grab().save(output);
        dialog->close();
    });
}

void MainWindow::showFeeds(const QString &name)
{
    m_searchBox->blockSignals(true);
    m_searchBox->clear();
    m_searchBox->blockSignals(false);
    m_preview->clear();
    m_center->setCurrentIndex(2);
    updateActions();
    m_feeds->showSource(name);
}

void MainWindow::loadFeeds()
{
    m_core->run({QStringLiteral("feeds"), QStringLiteral("list"), QStringLiteral("--json")}, this, [this](int exitCode, const QByteArray &out, const QByteArray &) {
        if (exitCode != 0) {
            return;
        }
        QList<FeedInfo> feeds;
        m_feedNames.clear();
        for (const auto &v : QJsonDocument::fromJson(out).object().value(QStringLiteral("sources")).toArray()) {
            feeds.append({v.toObject().value(QStringLiteral("name")).toString(), -1});
            m_feedNames << feeds.last().name;
        }
        m_tree->setFeeds(feeds);
    });
}

void MainWindow::addFeedSource()
{
    bool ok = false;
    const QString url = QInputDialog::getText(this, QStringLiteral("Añadir fuente"), QStringLiteral("Dirección del feed RSS o Atom:"), QLineEdit::Normal, QString(), &ok).trimmed();
    if (!ok || url.isEmpty()) {
        return;
    }
    const QString name = QInputDialog::getText(this, QStringLiteral("Añadir fuente"), QStringLiteral("Nombre de la fuente:"), QLineEdit::Normal, QUrl(url).host(), &ok).trimmed();
    if (!ok || name.isEmpty()) {
        return;
    }
    m_core->run({QStringLiteral("feeds"), QStringLiteral("add"), name, url}, this, [this, name](int exitCode, const QByteArray &out, const QByteArray &err) {
        if (exitCode != 0) {
            QMessageBox::warning(this, QStringLiteral("Añadir fuente"), lastLineOf(err, out));
            return;
        }
        loadFeeds();
        setStatus(QStringLiteral("Fuente «%1» añadida").arg(name));
    });
}

void MainWindow::feedAction(const QString &text)
{
    m_feeds->triggerAction(text);
}

void MainWindow::testNameSearch()
{
    m_searchKind->setCurrentIndex(ByName);
}

void MainWindow::testStepMatch(int delta)
{
    m_preview->stepMatch(delta);
}

// ---------------- tray, quit and autostart ----------------

void MainWindow::setupTray()
{
    if (!QSystemTrayIcon::isSystemTrayAvailable()) {
        return;
    }
    m_tray = new QSystemTrayIcon(windowIcon().isNull() ? QIcon::fromTheme(QStringLiteral("anaquel"), QIcon::fromTheme(QStringLiteral("folder-documents"))) : windowIcon(), this);
    m_tray->setToolTip(QStringLiteral("Anaquel"));
    auto *menu = new QMenu(this);
    menu->addAction(QStringLiteral("Mostrar Anaquel"), this, [this] { showFromTray(); });
    menu->addSeparator();
    auto *closeToTray = menu->addAction(QStringLiteral("Cerrar la ventana la deja en la bandeja"));
    closeToTray->setCheckable(true);
    closeToTray->setChecked(QSettings().value(QStringLiteral("tray/closeToTray"), true).toBool());
    connect(closeToTray, &QAction::toggled, this, [](bool on) { QSettings().setValue(QStringLiteral("tray/closeToTray"), on); });
    auto *autostart = menu->addAction(QStringLiteral("Iniciar con la sesión"));
    autostart->setCheckable(true);
    autostart->setChecked(autostartEnabled());
    connect(autostart, &QAction::toggled, this, [](bool on) { setAutostart(on); });
    menu->addSeparator();
    menu->addAction(QIcon::fromTheme(QStringLiteral("application-exit")), QStringLiteral("Salir"), this, [this] { quitApplication(); });
    m_tray->setContextMenu(menu);
    connect(m_tray, &QSystemTrayIcon::activated, this, [this](QSystemTrayIcon::ActivationReason reason) {
        if (reason == QSystemTrayIcon::Trigger || reason == QSystemTrayIcon::DoubleClick) {
            if (isVisible() && isActiveWindow()) {
                hide();
            } else {
                showFromTray();
            }
        }
    });
    m_tray->show();
}

void MainWindow::showFromTray()
{
    showNormal();
    raise();
    activateWindow();
}

void MainWindow::quitApplication()
{
    if (!m_preview->confirmLeave()) {
        return;
    }
    m_quitting = true;
    QApplication::quit();
}

static QString autostartFile()
{
    return QStandardPaths::writableLocation(QStandardPaths::GenericConfigLocation) + QStringLiteral("/autostart/anaquel.desktop");
}

bool MainWindow::autostartEnabled()
{
    return QFileInfo::exists(autostartFile());
}

void MainWindow::setAutostart(bool enabled)
{
    const QString path = autostartFile();
    if (!enabled) {
        QFile::remove(path);
        return;
    }
    QDir().mkpath(QFileInfo(path).absolutePath());
    QFile file(path);
    if (file.open(QIODevice::WriteOnly | QIODevice::Truncate)) {
        file.write(QByteArrayLiteral("[Desktop Entry]\nType=Application\nName=Anaquel\nComment=Documentos indexados y a mano\nIcon=anaquel\nExec=")
                   + QApplication::applicationFilePath().toUtf8() + QByteArrayLiteral(" --background\nX-GNOME-Autostart-enabled=true\n"));
    }
}

// ---------------- dragging files out of the list ----------------

bool MainWindow::eventFilter(QObject *watched, QEvent *event)
{
    // The reading keys of the feeds (J, K, W…) work wherever the focus is in the window, except in a box where text is typed
    if (event->type() == QEvent::KeyPress && m_feeds && m_center && m_center->currentWidget() == m_feeds && isActiveWindow() && QApplication::activeModalWidget() == nullptr) {
        QWidget *focus = QApplication::focusWidget();
        const bool typing = qobject_cast<QLineEdit *>(focus) || qobject_cast<QAbstractSpinBox *>(focus) || (qobject_cast<QPlainTextEdit *>(focus) && !static_cast<QPlainTextEdit *>(focus)->isReadOnly())
                            || (qobject_cast<QTextEdit *>(focus) && !static_cast<QTextEdit *>(focus)->isReadOnly());
        if (!typing && m_feeds->handleKey(static_cast<QKeyEvent *>(event))) {
            return true;
        }
    }
    auto *viewport = qobject_cast<QWidget *>(watched);
    auto *view = viewport ? qobject_cast<QAbstractItemView *>(viewport->parent()) : nullptr;
    if (!view || view->parent() == nullptr || !m_dir || (view != m_dir->view())) {
        return QMainWindow::eventFilter(watched, event);
    }
    if (event->type() == QEvent::MouseButtonPress) {
        auto *mouse = static_cast<QMouseEvent *>(event);
        if (mouse->button() == Qt::LeftButton) {
            m_dragStart = mouse->position().toPoint();
            m_dragPressed = true;
        }
    } else if (event->type() == QEvent::MouseButtonRelease) {
        m_dragPressed = false;
    } else if (event->type() == QEvent::MouseMove && m_dragPressed) {
        auto *mouse = static_cast<QMouseEvent *>(event);
        if (!(mouse->buttons() & Qt::LeftButton) || (mouse->position().toPoint() - m_dragStart).manhattanLength() < QApplication::startDragDistance()) {
            return QMainWindow::eventFilter(watched, event);
        }
        // Only an item already under the pointer starts a drag (a drag on empty space is the rubber band)
        const QModelIndex under = view->indexAt(m_dragStart);
        if (!under.isValid()) {
            return QMainWindow::eventFilter(watched, event);
        }
        m_dragPressed = false;
        QList<QUrl> urls;
        const KFileItemList selected = m_dir->selectedItems();
        for (const KFileItem &item : selected) {
            urls << QUrl::fromLocalFile(item.localPath());
        }
        if (urls.isEmpty()) {
            return QMainWindow::eventFilter(watched, event);
        }
        auto *mime = new QMimeData;
        mime->setUrls(urls);
        auto *drag = new QDrag(view);
        drag->setMimeData(mime);
        drag->exec(Qt::CopyAction | Qt::MoveAction, Qt::MoveAction);
        return true;
    }
    return QMainWindow::eventFilter(watched, event);
}

/// Test: presses on the selected file, moves to the first row of the tree and releases, with synthetic mouse events (works on the offscreen platform).
void MainWindow::testRealDrag()
{
    QAbstractItemView *view = m_dir->view();
    QModelIndexList rows;
    for (const QModelIndex &index : view->selectionModel()->selectedIndexes()) {
        if (index.column() == 0) {
            rows << index;
        }
    }
    if (rows.isEmpty() || !windowHandle()) {
        fprintf(stderr, "realdrag: no hay seleccion\n");
        return;
    }
    const QPoint from = view->viewport()->mapTo(this, view->visualRect(rows.first()).center());
    const QModelIndex target = m_tree->model()->index(0, 0);
    const QPoint to = m_tree->viewport()->mapTo(this, m_tree->visualRect(target).center());
    QWindow *window = windowHandle();
    fprintf(stderr, "realdrag: de %d,%d a %d,%d\n", from.x(), from.y(), to.x(), to.y());
    QTest::mousePress(window, Qt::LeftButton, Qt::NoModifier, from);
    for (int step = 1; step <= 12; ++step) {
        const QPoint p = from + (to - from) * step / 12;
        QTimer::singleShot(80 * step + 100, this, [window, p] { QTest::mouseMove(window, p); });
    }
    QTimer::singleShot(80 * 13 + 100, this, [window, to] { QTest::mouseRelease(window, Qt::LeftButton, Qt::NoModifier, to); });
    QTimer::singleShot(100, this, [window, from] { QTest::mouseMove(window, from + QPoint(20, 0)); });
}

// ---------------- organise the pages of a PDF ----------------

void MainWindow::organizePages()
{
    const QStringList files = selectedFiles();
    if (files.size() != 1) {
        return;
    }
    const QString path = files.first();
    auto *dialog = new PdfPagesDialog(m_core, path, m_inbox, this);
    dialog->setAttribute(Qt::WA_DeleteOnClose);
    // The preview shows the new pages and the index learns the change (the same call the editor of the Inbox uses)
    connect(dialog, &PdfPagesDialog::fileChanged, this, [this](const QString &changed) {
        m_preview->showFile(changed, {}, true);
        m_core->run({QStringLiteral("reindex"), changed, changed, QStringLiteral("--copy")}, this, [](int, const QByteArray &, const QByteArray &) {});
    });
    connect(dialog, &PdfPagesDialog::extracted, this, [this](const QString &created) {
        setStatus(QStringLiteral("Creado en el Inbox: ") + QFileInfo(created).fileName());
        m_core->run({QStringLiteral("reindex"), created, created, QStringLiteral("--copy")}, this, [](int, const QByteArray &, const QByteArray &) {});
        if (m_center->currentIndex() == 0 && m_folder == m_inbox) {
            refreshFolder();
        }
    });
    dialog->show();
}

// ---------------- Inbox shortcut, layout, cheat sheet, new document ----------------

void MainWindow::goToInbox()
{
    backToFolder();
    openFolder(m_inbox);
}

void MainWindow::setVerticalLayout(bool vertical)
{
    const QList<int> sizes = m_bodySplit->sizes();
    m_bodySplit->setOrientation(vertical ? Qt::Vertical : Qt::Horizontal);
    m_bodySplit->setSizes(vertical ? QList<int>{380, 340} : QList<int>{560, 480});
    Q_UNUSED(sizes)
    QSettings().setValue(QStringLiteral("layout/vertical"), vertical);
}

void MainWindow::showShortcuts()
{
    auto *dialog = new QDialog(this);
    dialog->setAttribute(Qt::WA_DeleteOnClose);
    dialog->setWindowTitle(QStringLiteral("Atajos de teclado"));
    auto *layout = new QVBoxLayout(dialog);
    auto *text = new QLabel(dialog);
    text->setTextFormat(Qt::RichText);
    text->setText(QStringLiteral(
        "<table cellpadding='3'>"
        "<tr><td colspan='2'><b>Archivar</b></td></tr>"
        "<tr><td>Ctrl+Mayús+M</td><td>Mover a otra carpeta</td></tr>"
        "<tr><td>Ctrl+Mayús+C</td><td>Copiar a otra carpeta</td></tr>"
        "<tr><td>Ctrl+Mayús+G</td><td>Ir a una carpeta</td></tr>"
        "<tr><td>Ctrl+Mayús+Z</td><td>Deshacer lo último movido o copiado</td></tr>"
        "<tr><td>Ctrl+Mayús+I</td><td>Ir al Inbox</td></tr>"
        "<tr><td>Ctrl+D</td><td>Carpeta a favoritos</td></tr>"
        "<tr><td colspan='2'><b>Buscar</b></td></tr>"
        "<tr><td>Ctrl+F · Ctrl+Mayús+F</td><td>Buscar por contenido · por nombre</td></tr>"
        "<tr><td>F3 · Mayús+F3</td><td>Coincidencia siguiente · anterior</td></tr>"
        "<tr><td colspan='2'><b>Editar (textos del Inbox)</b></td></tr>"
        "<tr><td>Ctrl+S</td><td>Guardar</td></tr>"
        "<tr><td colspan='2'><b>Feeds (con el panel de feeds a la vista)</b></td></tr>"
        "<tr><td>J · K</td><td>Entrada siguiente · anterior</td></tr>"
        "<tr><td>G · Mayús+G</td><td>Primera · última</td></tr>"
        "<tr><td>M · W · R · O</td><td>Leída · artículo completo · recargar · abrir original</td></tr>"
        "<tr><td>S · T · P · F</td><td>Resumir · traducir · PDF · guardar</td></tr>"
        "<tr><td colspan='2'><b>Ventana</b></td></tr>"
        "<tr><td>F1</td><td>Manual</td></tr>"
        "<tr><td>Ctrl+W</td><td>Enviar a la bandeja</td></tr>"
        "<tr><td>Ctrl+Q</td><td>Salir del todo</td></tr>"
        "</table>"));
    layout->addWidget(text);
    auto *close = new QPushButton(QStringLiteral("Cerrar"), dialog);
    layout->addWidget(close, 0, Qt::AlignRight);
    connect(close, &QPushButton::clicked, dialog, &QDialog::accept);
    dialog->show();
}

/// Creates an empty text or Markdown file in the folder shown (UTF-8, a name that is not taken yet) and selects it.
void MainWindow::newDocument(const QString &extension)
{
    if (m_folder.isEmpty() || m_center->currentIndex() != 0) {
        return;
    }
    const QDir dir(m_folder);
    QString name = QStringLiteral("Nuevo documento.") + extension;
    for (int n = 2; dir.exists(name); ++n) {
        name = QStringLiteral("Nuevo documento (%1).%2").arg(n).arg(extension);
    }
    QFile file(dir.filePath(name));
    if (!file.open(QIODevice::WriteOnly)) {
        setStatus(QStringLiteral("No se pudo crear ") + name);
        return;
    }
    file.close();
    setStatus(QStringLiteral("Creado: ") + name);
    QTimer::singleShot(600, this, [this, path = dir.filePath(name)] { selectFile(path); });
    if (m_folder.startsWith(m_inbox)) {
        m_core->run({QStringLiteral("reindex"), dir.filePath(name), dir.filePath(name), QStringLiteral("--copy")}, this, [](int, const QByteArray &, const QByteArray &) {});
    }
}

/// The summary in an editable window; the core saves it in the Inbox and the window writes back what is edited when it closes.
void MainWindow::openSummary(const QString &title, const QStringList &arguments)
{
    auto *dialog = new SummaryDialog(m_core, title, arguments, this);
    connect(dialog, &SummaryDialog::saved, this, [this](const QString &path) {
        m_core->run({QStringLiteral("reindex"), path, path, QStringLiteral("--copy")}, this, [](int, const QByteArray &, const QByteArray &) {});
        if (m_center->currentIndex() == 0 && m_folder == m_inbox) {
            refreshFolder();
        }
    });
    dialog->show();
}

void MainWindow::setupGlobalShortcut()
{
    auto *action = new QAction(QStringLiteral("Mostrar u ocultar Anaquel"), this);
    action->setObjectName(QStringLiteral("toggle-window"));
    action->setProperty("componentDisplayName", QStringLiteral("Anaquel"));
    connect(action, &QAction::triggered, this, [this] {
        if (isVisible() && isActiveWindow()) {
            hide();
        } else {
            showFromTray();
        }
    });
    const QList<QKeySequence> wanted = {QKeySequence(Qt::CTRL | Qt::ALT | Qt::Key_W)};
    KGlobalAccel::self()->setDefaultShortcut(action, wanted);
    // «Autoloading» keeps what the user chose in System Settings; the default applies the first time
    KGlobalAccel::self()->setShortcut(action, wanted, KGlobalAccel::Autoloading);
}

void MainWindow::mergePdfs()
{
    const QStringList files = selectedFiles();
    if (files.size() < 2) {
        return;
    }
    runJobs(QStringLiteral("Uniendo los PDF"), {QStringList{QStringLiteral("pdf-merge")} + files});
}

/// The documents of the indexes most like the selected one; double click goes to it.
void MainWindow::showSimilar()
{
    const QStringList files = selectedFiles();
    if (files.size() != 1) {
        return;
    }
    const QString path = files.first();
    auto *dialog = new QDialog(this);
    dialog->setAttribute(Qt::WA_DeleteOnClose);
    dialog->setWindowTitle(QStringLiteral("Relacionados y parecidos a «%1»").arg(QFileInfo(path).fileName()));
    dialog->resize(640, 360);
    auto *layout = new QVBoxLayout(dialog);
    auto *status = new QLabel(QStringLiteral("Buscando documentos parecidos…"), dialog);
    layout->addWidget(status);
    auto *list = new QListWidget(dialog);
    layout->addWidget(list, 1);
    auto *close = new QPushButton(QStringLiteral("Cerrar"), dialog);
    layout->addWidget(close, 0, Qt::AlignRight);
    connect(close, &QPushButton::clicked, dialog, &QDialog::accept);
    connect(list, &QListWidget::itemActivated, this, [this, dialog](QListWidgetItem *item) {
        const QString target = item->data(Qt::UserRole).toString();
        backToFolder();
        openFolder(QFileInfo(target).absolutePath());
        QTimer::singleShot(600, this, [this, target] { selectFile(target); });
        dialog->accept();
    });
    // What it was made from and what was made from it (summaries, OCR copies, translations, notes…) come first
    m_core->run({QStringLiteral("related"), path, QStringLiteral("--json")}, dialog, [list](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        int row = 0;
        auto add = [&](const QJsonArray &items, const QString &label) {
            for (const QJsonValue &value : items) {
                const QJsonObject item = value.toObject();
                const QString target = item.value(QStringLiteral("path")).toString();
                auto *entry = new QListWidgetItem(QStringLiteral("%1 (%2): %3").arg(label, item.value(QStringLiteral("kind")).toString(), QFileInfo(target).fileName()));
                entry->setData(Qt::UserRole, target);
                entry->setToolTip(target);
                QFont font = entry->font();
                font.setBold(true);
                entry->setFont(font);
                list->insertItem(row++, entry);
            }
        };
        add(reply.value(QStringLiteral("origins")).toArray(), QStringLiteral("Origen"));
        add(reply.value(QStringLiteral("derivatives")).toArray(), QStringLiteral("Hecho a partir de este"));
    });
    m_core->run({QStringLiteral("similar"), path, QStringLiteral("--json"), QStringLiteral("--max"), QStringLiteral("12")}, dialog, [status, list](int exitCode, const QByteArray &out, const QByteArray &err) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (exitCode != 0 || reply.isEmpty()) {
            status->setText(QString::fromUtf8(err).trimmed().section(QLatin1Char('\n'), -1));
            return;
        }
        const QJsonArray documents = reply.value(QStringLiteral("documents")).toArray();
        for (const QJsonValue &value : documents) {
            const QJsonObject document = value.toObject();
            auto *item = new QListWidgetItem(QFileInfo(document.value(QStringLiteral("path")).toString()).fileName() + QStringLiteral("   —   ") + QFileInfo(document.value(QStringLiteral("path")).toString()).absolutePath(), list);
            item->setData(Qt::UserRole, document.value(QStringLiteral("path")).toString());
        }
        status->setText(documents.isEmpty() ? QStringLiteral("No hay documentos parecidos en los índices.") : QStringLiteral("%1 documento(s) parecidos (doble clic para ir a él):").arg(documents.size()));
    });
    dialog->show();
}

void MainWindow::recordAudioNote()
{
    auto *dialog = new AudioNoteDialog(m_inbox, this);
    connect(dialog, &AudioNoteDialog::saved, this, [this](const QString &path) {
        setStatus(QStringLiteral("Nota de audio guardada en el Inbox: ") + QFileInfo(path).fileName());
        m_core->run({QStringLiteral("reindex"), path, path, QStringLiteral("--copy")}, this, [](int, const QByteArray &, const QByteArray &) {});
        if (m_center->currentIndex() == 0 && m_folder == m_inbox) {
            refreshFolder();
        }
    });
    dialog->show();
}

void MainWindow::copyLink()
{
    const QStringList files = selectedFiles();
    if (files.size() != 1) {
        return;
    }
    QStringList arguments = {QStringLiteral("related"), files.first(), QStringLiteral("--link")};
    const int page = files.first().endsWith(QLatin1String(".pdf"), Qt::CaseInsensitive) ? m_preview->currentPdfPage() : 0;
    if (page > 1) {
        arguments << QStringLiteral("--page") << QString::number(page);
    }
    m_core->run(arguments, this, [this](int exitCode, const QByteArray &out, const QByteArray &err) {
        const QString link = QString::fromUtf8(out).trimmed();
        if (exitCode != 0 || link.isEmpty()) {
            setStatus(QString::fromUtf8(err).trimmed().section(QLatin1Char('\n'), -1));
            return;
        }
        QApplication::clipboard()->setText(link);
        setStatus(QStringLiteral("Enlace copiado: ") + link);
    });
}

void MainWindow::openLink(const QString &url)
{
    static const QRegularExpression pattern(QStringLiteral("^anaquel://doc/([0-9a-fA-F-]{36})/?(?:#page=(\\d+))?$"));
    const auto match = pattern.match(url.trimmed());
    if (!match.hasMatch()) {
        setStatus(QStringLiteral("Enlace no válido: ") + url);
        return;
    }
    const int page = match.captured(2).toInt();
    m_core->run({QStringLiteral("related"), QStringLiteral("--id"), match.captured(1), QStringLiteral("--json")}, this, [this, page](int, const QByteArray &out, const QByteArray &) {
        const QString path = QJsonDocument::fromJson(out).object().value(QStringLiteral("path")).toString();
        if (path.isEmpty()) {
            setStatus(QStringLiteral("Ese documento no está en este equipo (¿se borró o falta un alias?)."));
            return;
        }
        backToFolder();
        openFolder(QFileInfo(path).isDir() ? path : QFileInfo(path).absolutePath());
        if (QFileInfo(path).isFile()) {
            if (page > 1) {
                m_preview->requestPdfPage(page);
            }
            QTimer::singleShot(700, this, [this, path] { selectFile(path); });
        }
    });
}

/// The manual of the app (the one of the Windows version, shared): F1.
void MainWindow::showManual()
{
    const QString file = QStandardPaths::locate(QStandardPaths::GenericDataLocation, QStringLiteral("anaquel/MANUAL.md"));
    if (file.isEmpty()) {
        setStatus(QStringLiteral("No se encuentra el manual (anaquel/MANUAL.md en los datos compartidos)."));
        return;
    }
    QFile source(file);
    if (!source.open(QIODevice::ReadOnly)) {
        return;
    }
    auto *dialog = new QDialog(this);
    dialog->setAttribute(Qt::WA_DeleteOnClose);
    dialog->setWindowTitle(QStringLiteral("Manual de Anaquel"));
    dialog->resize(820, 640);
    auto *layout = new QVBoxLayout(dialog);
    auto *browser = new QTextBrowser(dialog);
    browser->setOpenExternalLinks(true);
    browser->setMarkdown(QString::fromUtf8(source.readAll()));
    layout->addWidget(browser);
    auto *close = new QPushButton(QStringLiteral("Cerrar"), dialog);
    layout->addWidget(close, 0, Qt::AlignRight);
    connect(close, &QPushButton::clicked, dialog, &QDialog::accept);
    dialog->show();
}

void MainWindow::showAllAnnotations()
{
    auto *dialog = new AnnotationsDialog(m_core, m_folder, m_inbox, this);
    connect(dialog, &AnnotationsDialog::openRequested, this, [this](const QString &path, int page) {
        backToFolder();
        openFolder(QFileInfo(path).absolutePath());
        if (page > 1) {
            m_preview->requestPdfPage(page);
        }
        QTimer::singleShot(700, this, [this, path] { selectFile(path); });
    });
    connect(dialog, &AnnotationsDialog::exported, this, [this](const QString &path) {
        m_core->run({QStringLiteral("reindex"), path, path, QStringLiteral("--copy")}, this, [](int, const QByteArray &, const QByteArray &) {});
        if (m_center->currentIndex() == 0 && m_folder == m_inbox) {
            refreshFolder();
        }
    });
    dialog->show();
}

void MainWindow::testScroll(int height)
{
    m_preview->testScrollMarkdown(height);
    QTimer::singleShot(1500, this, [this] { m_preview->rememberPosition(true); });
}

void MainWindow::openSettings(const QString &tab)
{
    SettingsDialog dialog(m_core, this);
    if (!tab.isEmpty()) {
        dialog.showTab(tab);
    }
    dialog.exec();
    m_feeds->loadStyles(); // the feed options (mark as read, styles) may have changed
    // The connection to DEVONthink may have changed: the branch is read again the next time it is opened
    m_tree->resetDevonthink();
    loadDevonthink();
    if (m_center->currentIndex() == 3) {
        showFolderView();
    }
}

// ---- DEVONthink ----

void MainWindow::loadDevonthink()
{
    m_core->run({QStringLiteral("devonthink"), QStringLiteral("settings")}, this, [this](int exitCode, const QByteArray &out, const QByteArray &) {
        m_tree->setDevonthinkEnabled(exitCode == 0 && QJsonDocument::fromJson(out).object().value(QStringLiteral("enabled")).toBool());
    });
}

void MainWindow::loadDevonthinkChildren(const QString &key, const QString &database)
{
    const bool root = key.isEmpty();
    setBusy(true);
    m_core->run(root ? QStringList{QStringLiteral("devonthink"), QStringLiteral("databases")} : QStringList{QStringLiteral("devonthink"), QStringLiteral("children"), key}, this,
                [this, key, database, root](int exitCode, const QByteArray &out, const QByteArray &err) {
        setBusy(false);
        if (exitCode != 0) {
            const QString message = QString::fromUtf8(err.isEmpty() ? out : err).trimmed();
            setStatus(message.section(QLatin1Char('\n'), -1));
            m_tree->setDevonthinkChildren(key, {}, message.isEmpty() ? QStringLiteral("error") : message);
            return;
        }
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        QList<BaseTree::DevonthinkNode> nodes;
        if (root) {
            for (const auto &value : reply.value(QStringLiteral("databases")).toArray()) {
                const QJsonObject d = value.toObject();
                nodes.append({d.value(QStringLiteral("rootUuid")).toString(), d.value(QStringLiteral("name")).toString(), d.value(QStringLiteral("uuid")).toString(), true});
            }
        } else {
            for (const auto &value : reply.value(QStringLiteral("items")).toArray()) {
                const QJsonObject e = value.toObject();
                if (e.value(QStringLiteral("isGroup")).toBool()) {
                    nodes.append({e.value(QStringLiteral("uuid")).toString(), e.value(QStringLiteral("name")).toString(), database, false});
                }
            }
        }
        m_tree->setDevonthinkChildren(key, nodes, QString());
    });
}

void MainWindow::showDevonthink(const QString &kind, const QString &uuid, const QString &title, const QString &database)
{
    m_searchBox->blockSignals(true);
    m_searchBox->clear();
    m_searchBox->blockSignals(false);
    m_preview->clear();
    m_center->setCurrentIndex(3);
    updateActions();
    if (kind == QLatin1String("root")) {
        m_dt->showRoot();
    } else {
        m_dt->showGroup(uuid, title, database, kind == QLatin1String("db"));
    }
}

void MainWindow::convertToEpub()
{
    const QStringList files = selectedFiles();
    if (files.isEmpty()) {
        return;
    }
    QStringList arguments = QStringList{QStringLiteral("epub")} + files;
    // Several files of one type may become one book or one book each; different types, or a single file, are converted one by one
    bool sameType = files.size() > 1;
    for (const QString &file : files) {
        sameType = sameType && QFileInfo(file).suffix().compare(QFileInfo(files.first()).suffix(), Qt::CaseInsensitive) == 0;
    }
    if (sameType) {
        QMessageBox box(QMessageBox::Question, QStringLiteral("Convertir a ePub"),
                        QStringLiteral("Has elegido %1 ficheros del mismo tipo (.%2). ¿Quieres hacer un solo ePub con todos, en el orden de la lista, o uno por fichero?")
                            .arg(files.size()).arg(QFileInfo(files.first()).suffix().toLower()),
                        QMessageBox::NoButton, this);
        QPushButton *one = box.addButton(QStringLiteral("Un solo ePub"), QMessageBox::AcceptRole);
        QPushButton *each = box.addButton(QStringLiteral("Uno por fichero"), QMessageBox::AcceptRole);
        box.addButton(QMessageBox::Cancel);
        box.exec();
        if (box.clickedButton() == one) {
            arguments << QStringLiteral("--single");
        } else if (box.clickedButton() != each) {
            return;
        }
    }
    runJobs(QStringLiteral("Convirtiendo a ePub"), {arguments});
}
