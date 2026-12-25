#include "PreviewPane.h"

#include <QWebEnginePage>
#include <QWebEngineScript>
#include <QWebEngineScriptCollection>
#include <QUuid>
#include <functional>
#include <QWebEngineSettings>
#include <QWebEngineView>

#include "CoreClient.h"

#include <KActionCollection>
#include <KParts/PartLoader>
#include <KParts/ReadOnlyPart>

#include <QAction>
#include <QDesktopServices>
#include <QDir>
#include <QJsonDocument>
#include <QJsonObject>
#include <QProcess>
#include <QMenu>
#include <QMetaMethod>
#include <QSettings>
#include <QToolBar>
#include <QToolButton>
#include <QFile>
#include <QMessageBox>
#include <QPlainTextEdit>
#include <QPushButton>
#include <QSaveFile>
#include <QStackedWidget>
#include <QHBoxLayout>
#include <QToolButton>
#include <QFontMetrics>
#include <QFileInfo>
#include <QImageReader>
#include <QLabel>
#include <QMimeDatabase>
#include <QPixmap>
#include <QPushButton>
#include <QScrollArea>
#include <QStackedWidget>
#include <QTextBrowser>
#include <QTextEdit>
#include <QTextCursor>
#include <QTextDocument>
#include <QVBoxLayout>

namespace {
constexpr qint64 MaxTextBytes = 1024 * 1024;

bool isOkularFormat(const QString &mime)
{
    static const QStringList formats = {
        QStringLiteral("application/pdf"), QStringLiteral("image/vnd.djvu"), QStringLiteral("image/vnd.djvu+multipage"),
        QStringLiteral("application/epub+zip"), QStringLiteral("application/postscript"), QStringLiteral("application/x-cbz"),
        QStringLiteral("application/vnd.comicbook+zip"),
    };
    return formats.contains(mime);
}
}

PreviewPane::PreviewPane(CoreClient *core, QWidget *parent)
    : QWidget(parent)
    , m_core(core)
{
    auto *layout = new QVBoxLayout(this);
    layout->setContentsMargins(0, 0, 0, 0);
    m_stack = new QStackedWidget(this);
    layout->addWidget(m_stack);

    auto *emptyPage = new QWidget(this);
    auto *emptyLayout = new QVBoxLayout(emptyPage);
    m_empty = new QLabel(QStringLiteral("Elige un fichero para verlo aquí."), emptyPage);
    m_empty->setAlignment(Qt::AlignCenter);
    m_empty->setWordWrap(true);
    emptyLayout->addStretch();
    emptyLayout->addWidget(m_empty);
    emptyLayout->addStretch();
    m_stack->addWidget(emptyPage);

    m_text = new QTextBrowser(this);
    m_text->setOpenLinks(false); // a link in a document is never followed from the preview
    connect(m_text, &QTextBrowser::anchorClicked, this, [](const QUrl &url) {
        if (url.scheme() == QLatin1String("http") || url.scheme() == QLatin1String("https") || url.scheme() == QLatin1String("mailto")) {
            QDesktopServices::openUrl(url);
        }
    });
    // The text page: a bar with the matches of the search above the text
    auto *textPage = new QWidget(this);
    auto *textLayout = new QVBoxLayout(textPage);
    textLayout->setContentsMargins(0, 0, 0, 0);
    textLayout->setSpacing(0);
    m_matchBar = new QWidget(textPage);
    auto *barLayout = new QHBoxLayout(m_matchBar);
    barLayout->setContentsMargins(6, 2, 6, 2);
    barLayout->addWidget(new QLabel(QStringLiteral("Coincidencias:"), m_matchBar));
    m_previousMatch = new QToolButton(m_matchBar);
    m_previousMatch->setArrowType(Qt::UpArrow);
    m_previousMatch->setToolTip(QStringLiteral("Coincidencia anterior (Mayús+F3)"));
    m_nextMatch = new QToolButton(m_matchBar);
    m_nextMatch->setArrowType(Qt::DownArrow);
    m_nextMatch->setToolTip(QStringLiteral("Coincidencia siguiente (F3)"));
    m_matchLabel = new QLabel(m_matchBar);
    barLayout->addWidget(m_previousMatch);
    barLayout->addWidget(m_nextMatch);
    barLayout->addWidget(m_matchLabel);
    barLayout->addStretch();
    m_matchBar->hide();
    // Editing (only text files of the Inbox): a bar with Edit, Save and Discard above the text, and the editor taking the place of the reader
    m_editBar = new QWidget(textPage);
    auto *editLayout = new QHBoxLayout(m_editBar);
    editLayout->setContentsMargins(6, 2, 6, 2);
    m_editToggle = new QToolButton(m_editBar);
    m_editToggle->setText(QStringLiteral("Editar"));
    m_editToggle->setIcon(QIcon::fromTheme(QStringLiteral("document-edit")));
    m_editToggle->setToolButtonStyle(Qt::ToolButtonTextBesideIcon);
    m_editToggle->setCheckable(true);
    m_editToggle->setToolTip(QStringLiteral("Pasar entre lectura y edición"));
    m_saveButton = new QPushButton(QIcon::fromTheme(QStringLiteral("document-save")), QStringLiteral("Guardar"), m_editBar);
    m_saveButton->setShortcut(QKeySequence::Save);
    m_saveButton->setToolTip(QStringLiteral("Guardar los cambios (Ctrl+S)"));
    m_discardButton = new QPushButton(QIcon::fromTheme(QStringLiteral("edit-undo")), QStringLiteral("Descartar"), m_editBar);
    m_dirtyLabel = new QLabel(m_editBar);
    editLayout->addWidget(m_editToggle);
    editLayout->addWidget(m_saveButton);
    editLayout->addWidget(m_discardButton);
    editLayout->addWidget(m_dirtyLabel);
    editLayout->addStretch();
    m_editBar->hide();
    m_editor = new QPlainTextEdit(textPage);
    m_textStack = new QStackedWidget(textPage);
    m_textStack->addWidget(m_text);
    m_textStack->addWidget(m_editor);
    textLayout->addWidget(m_editBar);
    textLayout->addWidget(m_matchBar);
    textLayout->addWidget(m_textStack, 1);
    m_stack->addWidget(textPage);
    connect(m_previousMatch, &QToolButton::clicked, this, [this] { stepMatch(-1); });
    connect(m_editToggle, &QToolButton::clicked, this, [this](bool on) { setEditing(on); });
    connect(m_saveButton, &QPushButton::clicked, this, [this] { save(); });
    connect(m_discardButton, &QPushButton::clicked, this, [this] {
        const QString path = m_editPath;
        setDirty(false);
        setEditing(false);
        showFile(path);
    });
    connect(m_editor, &QPlainTextEdit::textChanged, this, [this] {
        if (m_editing) {
            setDirty(true);
        }
    });
    connect(m_nextMatch, &QToolButton::clicked, this, [this] { stepMatch(1); });

    m_image = new QLabel(this);
    m_image->setAlignment(Qt::AlignCenter);
    m_imageScroll = new QScrollArea(this);
    m_imageScroll->setWidget(m_image);
    m_imageScroll->setWidgetResizable(true);
    m_stack->addWidget(m_imageScroll);

    m_documentHost = new QWidget(this);
    m_documentLayout = new QVBoxLayout(m_documentHost);
    m_documentLayout->setContentsMargins(0, 0, 0, 0);
    m_stack->addWidget(m_documentHost);

    setMinimumWidth(240);
}

void PreviewPane::clear()
{
    m_current.clear();
    m_stack->setCurrentIndex(Empty);
}

void PreviewPane::showMessage(const QString &message)
{
    m_empty->setText(message);
    m_stack->setCurrentIndex(Empty);
}

void PreviewPane::showFile(const QString &path, const QStringList &terms, bool force)
{
    if (path != m_okularPath) {
        rememberPosition();
    }
    if (path != m_mdPath) {
        rememberMarkdown(false);
    }
    if (m_editing && path == m_editPath) {
        return; // the file being edited is not reloaded under the user
    }
    if (!confirmLeave()) {
        return;
    }
    setEditing(false);
    m_editBar->hide();
    m_current = path;
    m_terms = terms;
    const QFileInfo info(path);
    if (!info.exists() || !info.isFile()) {
        showMessage(QStringLiteral("Este fichero ya no existe en el disco."));
        return;
    }

    const QMimeType mime = QMimeDatabase().mimeTypeForFile(path);
    const QString name = mime.name();

    if (isOkularFormat(name) && showInOkular(path, terms)) {
        return;
    }
    if (name.startsWith(QLatin1String("image/")) && !name.startsWith(QLatin1String("image/vnd.djvu")) && showImage(path)) {
        return;
    }

    const QString suffix = info.suffix().toLower();
    const bool markdown = suffix == QLatin1String("md") || suffix == QLatin1String("markdown");
    const bool html = name == QLatin1String("text/html");
    if (html && terms.isEmpty()) {
        showHtmlFile(path);
        return;
    }
    if (markdown || html || mime.inherits(QStringLiteral("text/plain"))) {
        QFile file(path);
        if (file.open(QIODevice::ReadOnly)) {
            const QByteArray bytes = file.read(MaxTextBytes);
            const QString text = QString::fromUtf8(bytes);
            if (markdown) {
                m_text->setMarkdown(text);
                if (terms.isEmpty()) {
                    showMarkdownPage(path);
                }
            } else if (html) {
                m_text->setSearchPaths({info.absolutePath()});
                m_text->setHtml(text);
            } else {
                m_text->setPlainText(text);
            }
            m_stack->setCurrentIndex(Text);
            markTerms(terms);
            configureEditing(path);
            return;
        }
    }

    showExtracted(path, terms);
}

bool PreviewPane::showImage(const QString &path)
{
    QImageReader reader(path);
    reader.setAutoTransform(true);
    const QImage image = reader.read();
    if (image.isNull()) {
        return false;
    }
    // Large photos are scaled down once; the panel scrolls when what is left is still bigger than it
    m_image->setPixmap(QPixmap::fromImage(image.width() > 1600 ? image.scaledToWidth(1600, Qt::SmoothTransformation) : image));
    m_stack->setCurrentIndex(Image);
    return true;
}

bool PreviewPane::showInOkular(const QString &path, const QStringList &terms)
{
    if (!m_okularTried) {
        m_okularTried = true;
        const KPluginMetaData metaData(QStringLiteral("kf6/parts/okularpart"));
        if (auto result = KParts::PartLoader::instantiatePart<KParts::ReadOnlyPart>(metaData, m_documentHost, this)) {
            m_okular = result.plugin;
            if (qEnvironmentVariableIsSet("ANAQUEL_DUMP_ACTIONS")) {
                for (int i = 0; i < m_okular->metaObject()->methodCount(); ++i) {
                    const QMetaMethod method = m_okular->metaObject()->method(i);
                    if (method.methodType() != QMetaMethod::Signal) fprintf(stderr, "okular-metodo: %s\n", method.methodSignature().constData());
                }
                for (QAction *a : m_okular->actionCollection()->actions()) {
                    fprintf(stderr, "okular-accion: %s | %s | checkable=%d | menu=%d\n", qPrintable(a->objectName()), qPrintable(a->text()), int(a->isCheckable()), int(a->menu() != nullptr));
                }
            }
            buildPdfBar();
            m_documentLayout->addWidget(m_okular->widget());
            // Okular opens with its thumbnails panel, which is too much for a preview: start without it (the user can still show it)
            if (QAction *panel = m_okular->actionCollection()->action(QStringLiteral("show_leftpanel"))) {
                if (panel->isChecked()) {
                    panel->trigger();
                }
            }
        }
    }
    if (!m_okular) {
        return false; // Okular is not installed: the text the index reads is shown instead
    }
    // The part starts a search for this text as soon as the document is open (what «okular --find» does), which jumps to the first match
    if (!terms.isEmpty()) {
        QMetaObject::invokeMethod(m_okular, "enableStartWithFind", Q_ARG(QString, terms.join(QLatin1Char(' '))));
    }
    m_okularPath = path;
    m_docReady = false;
    m_resumeKnown = false;
    m_resumePage = 0;
    m_searching = !terms.isEmpty();
    m_forced = m_forcedPage; // a link to a page wins over where the reading stopped
    m_forcedPage = 0;
    m_core->run({QStringLiteral("pdf-position"), path, QStringLiteral("--json")}, this, [this, path](int, const QByteArray &out, const QByteArray &) {
        if (path != m_okularPath) {
            return;
        }
        m_resumePage = m_forced > 0 ? m_forced : QJsonDocument::fromJson(out).object().value(QStringLiteral("page")).toInt();
        m_resumeKnown = true;
        tryResume();
    });
    if (!m_okular->openUrl(QUrl::fromLocalFile(path))) {
        return false;
    }
    m_stack->setCurrentIndex(Document);
    return true;
}

void PreviewPane::showExtracted(const QString &path, const QStringList &terms)
{
    showMessage(QStringLiteral("Leyendo el texto…"));
    m_core->run({QStringLiteral("extract"), path, QStringLiteral("--max-chars"), QStringLiteral("400000")}, this,
                [this, path, terms](int exitCode, const QByteArray &out, const QByteArray &) {
                    if (path != m_current) {
                        return; // another file was chosen while the core was reading this one
                    }
                    if (exitCode != 0 || out.trimmed().isEmpty()) {
                        showMessage(QStringLiteral("Sin vista previa para este tipo de fichero."));
                        return;
                    }
                    showPlainText(QString::fromUtf8(out), terms);
                });
}

void PreviewPane::showPlainText(const QString &text, const QStringList &terms)
{
    m_text->setPlainText(text);
    m_stack->setCurrentIndex(Text);
    markTerms(terms);
}

/// Marks the search words in the text. The core folds them (lower case, no accents) and Qt cannot ignore accents, so a word
/// with an accent in the document is not marked; the search list above shows those matches anyway.
void PreviewPane::markTerms(const QStringList &terms)
{
    m_matches.clear();
    m_marks.clear();
    m_matchIndex = -1;
    QTextCharFormat format;
    format.setBackground(QColor(255, 235, 59, 160));
    format.setForeground(Qt::black);

    for (const QString &term : terms) {
        if (term.isEmpty() || m_matches.size() > 3000) {
            continue;
        }
        QTextCursor cursor(m_text->document());
        while (!(cursor = m_text->document()->find(term, cursor)).isNull() && m_matches.size() <= 3000) {
            m_matches.append(cursor);
        }
    }
    // In reading order, whichever word each one is
    std::sort(m_matches.begin(), m_matches.end(), [](const QTextCursor &a, const QTextCursor &b) { return a.selectionStart() < b.selectionStart(); });
    for (const QTextCursor &match : std::as_const(m_matches)) {
        m_marks.append({match, format});
    }
    m_text->setExtraSelections(m_marks);
    if (m_matches.isEmpty()) {
        updateMatchBar();
        return;
    }
    showMatch(0);
}

void PreviewPane::showMatch(int index)
{
    if (m_matches.isEmpty()) {
        return;
    }
    m_matchIndex = (index % m_matches.size() + m_matches.size()) % m_matches.size();
    QTextCharFormat current;
    current.setBackground(QColor(255, 152, 0)); // the one in focus stands out from the rest
    current.setForeground(Qt::black);
    QList<QTextEdit::ExtraSelection> marks = m_marks;
    marks.append({m_matches.at(m_matchIndex), current});
    m_text->setExtraSelections(marks);

    QTextCursor place = m_matches.at(m_matchIndex);
    place.clearSelection();
    m_text->setTextCursor(place);
    m_text->ensureCursorVisible();
    updateMatchBar();
}

void PreviewPane::updateMatchBar()
{
    m_matchBar->setVisible(!m_matches.isEmpty());
    m_matchLabel->setText(QStringLiteral("%1 de %2%3").arg(m_matchIndex + 1).arg(m_matches.size()).arg(m_matches.size() > 3000 ? QStringLiteral("+") : QString()));
}

void PreviewPane::stepMatch(int delta)
{
    if (!m_matches.isEmpty() && m_stack->currentIndex() == Text) {
        showMatch(m_matchIndex + delta);
    }
}

namespace
{
/// Links of the page open in the browser of the desktop; the page itself never navigates away.
class QuietPage : public QWebEnginePage
{
public:
    using QWebEnginePage::QWebEnginePage;
    std::function<void(const QUrl &)> onLink;

protected:
    bool acceptNavigationRequest(const QUrl &url, NavigationType type, bool isMainFrame) override
    {
        if (type == NavigationTypeLinkClicked) {
            if (url.scheme() == QLatin1String("anaquel") && onLink) {
                onLink(url);
                return false;
            }
            if (url.hasFragment() && (url.scheme() == QLatin1String("about") || url.matches(this->url(), QUrl::RemoveFragment))) {
                return true; // the contents list of a page: a jump inside it
            }
            if (url.scheme() == QLatin1String("http") || url.scheme() == QLatin1String("https") || url.scheme() == QLatin1String("mailto")) {
                QDesktopServices::openUrl(url);
            }
            return false;
        }
        return QWebEnginePage::acceptNavigationRequest(url, type, isMainFrame);
    }
};
}

/// Chromium renders the page exactly as the PDF is made, with its CSS; scripts stay off, as in the Windows app (CSP without scripts).
void PreviewPane::ensureWeb()
{
    if (m_web) {
        return;
    }
    m_web = new QWebEngineView(this);
    auto *quiet = new QuietPage(m_web);
    quiet->onLink = [this](const QUrl &url) { Q_EMIT linkClicked(url); };
    m_web->setPage(quiet);
    m_web->settings()->setAttribute(QWebEngineSettings::JavascriptEnabled, false);
    m_web->settings()->setAttribute(QWebEngineSettings::LocalContentCanAccessRemoteUrls, true);
    m_web->settings()->setAttribute(QWebEngineSettings::PluginsEnabled, false);
    m_stack->addWidget(m_web); // index Web
}

void PreviewPane::showHtml(const QString &html)
{
    ensureWeb();
    m_current.clear();
    m_matches.clear();
    m_marks.clear();
    updateMatchBar();
    m_editBar->hide();
    m_web->setHtml(html);
    m_stack->setCurrentWidget(m_web);
}

void PreviewPane::showHtmlFile(const QString &path)
{
    ensureWeb();
    m_matches.clear();
    m_marks.clear();
    updateMatchBar();
    m_editBar->hide();
    m_web->setUrl(QUrl::fromLocalFile(path));
    m_stack->setCurrentWidget(m_web);
}

void PreviewPane::showMarkdown(const QString &markdown)
{
    QString text = markdown;
    if (text.startsWith(QLatin1String("---\n"))) {
        const int end = text.indexOf(QLatin1String("\n---\n"), 3);
        if (end > 0) {
            text = text.mid(end + 5);
        }
    }
    m_current.clear();
    m_text->setMarkdown(text.trimmed());
    m_matches.clear();
    m_marks.clear();
    updateMatchBar();
    m_text->moveCursor(QTextCursor::Start);
    m_text->setExtraSelections({});
    m_stack->setCurrentIndex(Text);
}

// ---------------- editing text files of the Inbox ----------------

bool PreviewPane::isEditable(const QString &path) const
{
    static const QStringList extensions = {QStringLiteral("txt"), QStringLiteral("md"), QStringLiteral("markdown"), QStringLiteral("log")};
    const QFileInfo info(path);
    return !m_inbox.isEmpty() && info.absoluteFilePath().startsWith(QDir::cleanPath(m_inbox) + QLatin1Char('/')) && extensions.contains(info.suffix().toLower())
           && info.size() <= 5 * 1024 * 1024; // bigger files are read only
}

void PreviewPane::configureEditing(const QString &path)
{
    m_editPath = path;
    m_editBar->setVisible(isEditable(path));
    m_editToggle->setChecked(false);
    m_saveButton->setEnabled(false);
    m_discardButton->setEnabled(false);
    m_dirtyLabel->clear();
}

void PreviewPane::setDirty(bool dirty)
{
    m_dirty = dirty;
    m_saveButton->setEnabled(dirty);
    m_discardButton->setEnabled(dirty);
    m_dirtyLabel->setText(dirty ? QStringLiteral("● sin guardar") : QString());
}

/// Reads the file with its own encoding (UTF-8 with or without BOM, UTF-16, or Latin-1 when the bytes are not UTF-8) and keeps its line endings.
void PreviewPane::setEditing(bool editing)
{
    if (editing == m_editing) {
        return;
    }
    if (!editing) {
        m_editing = false;
        m_textStack->setCurrentIndex(m_mdWeb && QFileInfo(m_editPath).suffix().toLower() == QLatin1String("md") ? 2 : 0);
        m_editToggle->setChecked(false);
        return;
    }
    QFile file(m_editPath);
    if (!isEditable(m_editPath) || !file.open(QIODevice::ReadOnly)) {
        m_editToggle->setChecked(false);
        return;
    }
    const QByteArray bytes = file.readAll();
    m_stampSize = file.size();
    m_stampTime = QFileInfo(m_editPath).lastModified();
    file.close();

    m_bom = false;
    QByteArray body = bytes;
    if (bytes.startsWith("\xEF\xBB\xBF")) {
        m_encoding = QStringConverter::Utf8;
        m_bom = true;
        body = bytes.mid(3);
    } else if (bytes.startsWith("\xFF\xFE")) {
        m_encoding = QStringConverter::Utf16LE;
        m_bom = true;
        body = bytes.mid(2);
    } else if (bytes.startsWith("\xFE\xFF")) {
        m_encoding = QStringConverter::Utf16BE;
        m_bom = true;
        body = bytes.mid(2);
    } else {
        QStringDecoder probe(QStringConverter::Utf8);
        const QString test = probe(body);
        Q_UNUSED(test)
        m_encoding = probe.hasError() ? QStringConverter::Latin1 : QStringConverter::Utf8;
    }
    QString text = QStringDecoder(m_encoding)(body);
    m_crlf = text.contains(QLatin1String("\r\n"));
    text.replace(QLatin1String("\r\n"), QLatin1String("\n"));

    m_editing = true;
    m_editor->setPlainText(text);
    setDirty(false);
    m_textStack->setCurrentIndex(1);
    m_editor->setFocus();
    m_editor->moveCursor(QTextCursor::End);
}

/// Writes through a temporary file next to the original and swaps it in one step; if the file changed outside since it was opened, it asks first.
bool PreviewPane::save()
{
    if (!m_editing || !m_dirty) {
        return true;
    }
    const QFileInfo now(m_editPath);
    if (now.size() != m_stampSize || now.lastModified() != m_stampTime) {
        if (QMessageBox::warning(this, QStringLiteral("Guardar"), QStringLiteral("«%1» ha cambiado fuera de Anaquel desde que se abrió.\n¿Sobrescribir esos cambios con los tuyos?").arg(now.fileName()),
                                 QMessageBox::Yes | QMessageBox::Cancel, QMessageBox::Cancel) != QMessageBox::Yes) {
            return false;
        }
    }
    QString text = m_editor->toPlainText();
    if (m_crlf) {
        text.replace(QLatin1Char('\n'), QLatin1String("\r\n"));
    }
    QByteArray bytes;
    if (m_bom) {
        bytes = m_encoding == QStringConverter::Utf8 ? QByteArray("\xEF\xBB\xBF") : m_encoding == QStringConverter::Utf16LE ? QByteArray("\xFF\xFE") : QByteArray("\xFE\xFF");
    }
    bytes += QByteArray(QStringEncoder(m_encoding)(text));

    QSaveFile out(m_editPath);
    if (!out.open(QIODevice::WriteOnly) || out.write(bytes) != bytes.size() || !out.commit()) {
        QMessageBox::warning(this, QStringLiteral("Guardar"), QStringLiteral("No se pudo guardar «%1».").arg(now.fileName()));
        return false;
    }
    const QFileInfo saved(m_editPath);
    m_stampSize = saved.size();
    m_stampTime = saved.lastModified();
    setDirty(false);
    m_core->run({QStringLiteral("reindex"), m_editPath, m_editPath, QStringLiteral("--copy")}, this, [](int, const QByteArray &, const QByteArray &) {}); // the index follows the change
    return true;
}

bool PreviewPane::confirmLeave()
{
    if (!m_editing || !m_dirty) {
        return true;
    }
    QMessageBox box(this);
    box.setWindowTitle(QStringLiteral("Cambios sin guardar"));
    box.setText(QStringLiteral("«%1» tiene cambios sin guardar.").arg(QFileInfo(m_editPath).fileName()));
    auto *saveButton = box.addButton(QStringLiteral("Guardar"), QMessageBox::AcceptRole);
    auto *discardButton = box.addButton(QStringLiteral("Descartar"), QMessageBox::DestructiveRole);
    box.addButton(QStringLiteral("Cancelar"), QMessageBox::RejectRole);
    box.exec();
    if (box.clickedButton() == saveButton) {
        return save();
    }
    if (box.clickedButton() == discardButton) {
        setDirty(false);
        return true;
    }
    return false;
}

// ---------------- the bar above the PDF viewer ----------------

/// A small bar with what is useful in a preview: search, how the pages are laid out, zoom, turning the view and the way the mouse acts. The buttons are Okular's own
/// actions, so their state (checked, enabled) follows the viewer.
void PreviewPane::buildPdfBar()
{
    m_pdfBar = new QToolBar(m_documentHost);
    connect(m_okular, &KParts::ReadOnlyPart::completed, this, [this] {
        applyViewDefaults();
        m_docReady = true;
        tryResume();
    });
    m_pdfBar->setIconSize(QSize(16, 16));
    m_pdfBar->setToolButtonStyle(Qt::ToolButtonIconOnly);
    m_documentLayout->addWidget(m_pdfBar);
    auto *collection = m_okular->actionCollection();
    auto add = [&](const char *name, const QString &tip, const QString &fallbackIcon) -> QAction * {
        QAction *action = collection->action(QString::fromLatin1(name));
        if (!action) {
            return nullptr;
        }
        if (action->icon().isNull()) {
            action->setIcon(QIcon::fromTheme(fallbackIcon));
        }
        if (!tip.isEmpty()) {
            action->setToolTip(tip);
        }
        m_pdfBar->addAction(action);
        return action;
    };
    add("edit_find", QStringLiteral("Buscar en el documento"), QStringLiteral("edit-find"));
    add("edit_find_prev", QStringLiteral("Coincidencia anterior"), QStringLiteral("go-up-search"));
    add("edit_find_next", QStringLiteral("Coincidencia siguiente"), QStringLiteral("go-down-search"));
    m_pdfBar->addSeparator();

    // How the pages are laid out: one page (with or without scrolling through the document) or two facing pages
    auto *modes = new QToolButton(m_pdfBar);
    modes->setIcon(QIcon::fromTheme(QStringLiteral("view-pages-single")));
    modes->setToolTip(QStringLiteral("Cómo se muestran las páginas"));
    modes->setPopupMode(QToolButton::InstantPopup);
    auto *modeMenu = new QMenu(modes);
    for (const char *name : {"view_render_mode_single", "view_render_mode_facing", "view_render_mode_facing_center_first", "view_render_mode_overview"}) {
        if (QAction *mode = collection->action(QString::fromLatin1(name))) {
            modeMenu->addAction(mode);
            connect(mode, &QAction::triggered, this, [name] { QSettings().setValue(QStringLiteral("pdf/mode"), QString::fromLatin1(name)); });
        }
    }
    modeMenu->addSeparator();
    if (QAction *continuous = collection->action(QStringLiteral("view_continuous"))) {
        modeMenu->addAction(continuous);
        connect(continuous, &QAction::triggered, this, [continuous] { QSettings().setValue(QStringLiteral("pdf/continuous"), continuous->isChecked()); });
    }
    modes->setMenu(modeMenu);
    m_pdfBar->addWidget(modes);
    m_pdfBar->addSeparator();

    add("view_zoom_out", QStringLiteral("Reducir"), QStringLiteral("zoom-out"));
    add("view_zoom_in", QStringLiteral("Ampliar"), QStringLiteral("zoom-in"));
    if (QAction *width = add("view_fit_to_width", QStringLiteral("Ajustar al ancho"), QStringLiteral("zoom-fit-width"))) {
        connect(width, &QAction::triggered, this, [width] { QSettings().setValue(QStringLiteral("pdf/fit"), width->isChecked() ? QStringLiteral("width") : QStringLiteral("none")); });
    }
    if (QAction *page = add("view_fit_to_page", QStringLiteral("Ajustar a la página"), QStringLiteral("zoom-fit-page"))) {
        connect(page, &QAction::triggered, this, [page] { QSettings().setValue(QStringLiteral("pdf/fit"), page->isChecked() ? QStringLiteral("page") : QStringLiteral("none")); });
    }
    m_pdfBar->addSeparator();
    add("view_orientation_rotate_ccw", QStringLiteral("Girar la vista a la izquierda (no cambia el fichero)"), QStringLiteral("object-rotate-left"));
    add("view_orientation_rotate_cw", QStringLiteral("Girar la vista a la derecha (no cambia el fichero)"), QStringLiteral("object-rotate-right"));
    m_pdfBar->addSeparator();
    add("mouse_textselect", QStringLiteral("Seleccionar texto"), QStringLiteral("edit-select-text"));
    add("mouse_drag", QStringLiteral("Mover el documento con el ratón"), QStringLiteral("transform-move"));
    add("show_leftpanel", QStringLiteral("Mostrar u ocultar miniaturas e índice"), QStringLiteral("view-sidetree"));
}

/// Each document opens the way the user left the bar (by default: one page, scrolling through the document, fitted to the width), not in Okular's own
/// two-page layout with the first page alone.
void PreviewPane::applyViewDefaults()
{
    auto *collection = m_okular->actionCollection();
    const QSettings settings;
    auto check = [collection](const QString &name, bool wanted) {
        if (QAction *action = collection->action(name)) {
            if (action->isChecked() != wanted) {
                action->trigger();
            }
        }
    };
    check(settings.value(QStringLiteral("pdf/mode"), QStringLiteral("view_render_mode_single")).toString(), true);
    check(QStringLiteral("view_continuous"), settings.value(QStringLiteral("pdf/continuous"), true).toBool());
    const QString fit = settings.value(QStringLiteral("pdf/fit"), QStringLiteral("width")).toString();
    check(QStringLiteral("view_fit_to_width"), fit == QLatin1String("width"));
    check(QStringLiteral("view_fit_to_page"), fit == QLatin1String("page"));
}

/// Goes back to the page where the reading stopped, once the document is open and the core has answered (a search that jumps to a match has priority).
void PreviewPane::tryResume()
{
    if (!m_docReady || !m_resumeKnown || m_searching || m_resumePage <= 1 || !m_okular) {
        return;
    }
    const int pages = [this] { uint n = 0; QMetaObject::invokeMethod(m_okular, "pages", Q_RETURN_ARG(uint, n)); return int(n); }();
    if (m_resumePage <= pages) {
        QMetaObject::invokeMethod(m_okular, "goToPage", Q_ARG(uint, uint(m_resumePage)));
    }
    m_resumePage = 0;
}

void PreviewPane::rememberPosition(bool blocking)
{
    rememberMarkdown(blocking);
    if (!m_okular || m_okularPath.isEmpty() || !m_docReady || m_stack->currentIndex() != Document) {
        return;
    }
    uint page = 0, total = 0;
    QMetaObject::invokeMethod(m_okular, "currentPage", Q_RETURN_ARG(uint, page));
    QMetaObject::invokeMethod(m_okular, "pages", Q_RETURN_ARG(uint, total));
    if (total == 0) {
        return;
    }
    const QStringList arguments = {QStringLiteral("pdf-position"), m_okularPath, QStringLiteral("--set"), QString::number(page), QStringLiteral("--total"), QString::number(total)};
    if (blocking) {
        QProcess::execute(m_core->program(), arguments);
    } else {
        m_core->run(arguments, this, [](int, const QByteArray &, const QByteArray &) {});
    }
}

int PreviewPane::currentPdfPage() const
{
    if (!m_okular || m_stack->currentIndex() != Document) {
        return 0;
    }
    uint page = 0;
    QMetaObject::invokeMethod(m_okular, "currentPage", Q_RETURN_ARG(uint, page));
    return int(page);
}

/// A Markdown note as a page (the core renders it with its style and a contents list), inside the text page so the edit bar stays above it.
void PreviewPane::ensureMdWeb()
{
    if (m_mdWeb) {
        return;
    }
    m_mdWeb = new QWebEngineView(this);
    auto *quiet = new QuietPage(m_mdWeb);
    quiet->onLink = [this](const QUrl &url) { Q_EMIT linkClicked(url); };
    m_mdWeb->setPage(quiet);
    // Scripts are on only for the one injected below (the page itself carries a policy that forbids scripts, and its HTML was sanitised): it follows where the reading is
    m_mdWeb->settings()->setAttribute(QWebEngineSettings::JavascriptEnabled, true);
    QWebEngineScript reading;
    reading.setName(QStringLiteral("aq-reading"));
    reading.setInjectionPoint(QWebEngineScript::DocumentReady);
    reading.setWorldId(QWebEngineScript::ApplicationWorld);
    reading.setRunsOnSubFrames(false);
    reading.setSourceCode(QStringLiteral(
        "(() => { const meta = document.querySelector('meta[name=\"aq-reading\"]'); if (!meta) return;"
        " const [tok, b, w] = meta.content.split('/'); const block = +b || 0, within = +w || 0;"
        " const blocks = () => Array.from(document.body.children).filter(e => e.tagName !== 'HEADER' && !e.classList.contains('aq-toc'));"
        " const bar = () => { const h = document.querySelector('body > header'); return h ? h.getBoundingClientRect().height : 0; };"
        " let moved = false;"
        " for (const ev of ['wheel', 'keydown', 'mousedown', 'touchstart']) window.addEventListener(ev, () => moved = true, { passive: true, capture: true });"
        " const restore = () => { if (moved || block <= 0) return; const list = blocks(); const el = list[Math.min(block, list.length) - 1]; if (!el) return;"
        "   const r = el.getBoundingClientRect(); window.scrollTo(0, r.top + window.scrollY - bar() + within * r.height); };"
        " const report = () => { const list = blocks(); if (!list.length) return; const line = bar() + 1; let i = 0;"
        "   for (; i < list.length - 1; i++) if (list[i].getBoundingClientRect().bottom > line) break;"
        "   const r = list[i].getBoundingClientRect(); const into = r.height > 0 ? Math.max(0, Math.min(1, (line - r.top) / r.height)) : 0;"
        "   document.title = 'mdpos:' + tok + '/' + (window.scrollY <= 0 ? 0 : i + 1) + '/' + list.length + '/' + into.toFixed(4); };"
        " let timer = 0; window.addEventListener('scroll', () => { clearTimeout(timer); timer = setTimeout(report, 250); }, { passive: true });"
        " restore(); window.addEventListener('load', restore); })();"));
    m_mdWeb->page()->scripts().insert(reading);
    connect(m_mdWeb->page(), &QWebEnginePage::titleChanged, this, [this](const QString &title) {
        if (!title.startsWith(QLatin1String("mdpos:"))) {
            return;
        }
        const QStringList parts = title.mid(6).split(QLatin1Char('/'));
        if (parts.size() == 4 && parts[0] == m_mdToken) {
            m_mdBlock = parts[1].toInt();
            m_mdTotal = parts[2].toInt();
            m_mdWithin = parts[3].toDouble();
        }
    });
    m_mdWeb->settings()->setAttribute(QWebEngineSettings::PluginsEnabled, false);
    m_textStack->addWidget(m_mdWeb); // index 2
}

void PreviewPane::showMarkdownPage(const QString &path)
{
    ensureMdWeb();
    rememberMarkdown(false); // the note that was open before
    m_mdPath.clear();
    m_core->run({QStringLiteral("md-position"), path, QStringLiteral("--json")}, this, [this, path](int, const QByteArray &spot, const QByteArray &) {
        if (path != m_current || m_editing) {
            return;
        }
        const QJsonObject place = QJsonDocument::fromJson(spot).object();
        const QString token = QUuid::createUuid().toString(QUuid::Id128);
        const QString reading = token + QLatin1Char('/') + QString::number(place.value(QStringLiteral("block")).toInt()) + QLatin1Char('/') + QString::number(place.value(QStringLiteral("within")).toDouble(), 'f', 4);
        m_core->run({QStringLiteral("markdown-page"), path, QStringLiteral("--reading"), reading}, this, [this, path, token](int exitCode, const QByteArray &out, const QByteArray &) {
            if (path != m_current || m_editing) {
                return;
            }
            if (exitCode == 0 && !out.isEmpty()) {
                m_mdPath = path;
                m_mdToken = token;
                m_mdBlock = -1; // nothing heard yet: leaving before the page reports keeps what was stored
                m_mdWeb->setHtml(QString::fromUtf8(out));
                m_textStack->setCurrentWidget(m_mdWeb);
            }
        });
    });
}

void PreviewPane::rememberMarkdown(bool blocking)
{
    if (m_mdPath.isEmpty() || m_mdBlock < 0 || m_mdTotal <= 0) {
        return;
    }
    const QStringList arguments = {QStringLiteral("md-position"), m_mdPath, QStringLiteral("--set"), QString::number(m_mdBlock), QStringLiteral("--total"), QString::number(m_mdTotal), QStringLiteral("--within"), QString::number(m_mdWithin, 'f', 4)};
    if (blocking) {
        QProcess::execute(m_core->program(), arguments);
    } else {
        m_core->run(arguments, this, [](int, const QByteArray &, const QByteArray &) {});
    }
    m_mdBlock = -1;
}

void PreviewPane::testScrollMarkdown(int y)
{
    if (m_mdWeb) {
        m_mdWeb->page()->runJavaScript(QStringLiteral("window.scrollTo(0, %1)").arg(y), QWebEngineScript::ApplicationWorld);
    }
}

void PreviewPane::showText(const QString &text)
{
    if (text.isEmpty()) {
        clear();
        return;
    }
    showPlainText(text, {});
}
