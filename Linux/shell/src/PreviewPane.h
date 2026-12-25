#pragma once

#include <QDateTime>
#include <QList>
#include <QStringConverter>
#include <QStringList>
#include <QTextCursor>
#include <QTextEdit>
#include <QWidget>

class CoreClient;
class QLabel;
class QPushButton;
class QScrollArea;
class QPlainTextEdit;
class QStackedWidget;
class QTextCursor;
class QToolButton;
class QStackedWidget;
class QTextBrowser;
class QVBoxLayout;
namespace KParts { class ReadOnlyPart; }

/// The right panel. PDFs (and the other formats Okular reads) are shown by the Okular KPart; images, plain text, Markdown and HTML by Qt;
/// anything else as the text the index extractors read, asked from the core.
class PreviewPane : public QWidget
{
    Q_OBJECT
public:
    PreviewPane(CoreClient *core, QWidget *parent = nullptr);

    /// \a terms are marked in text previews (the words of a search).
    /// \a force skips the size guard (the «Previsualizar de todos modos» button).
    void showFile(const QString &path, const QStringList &terms = {}, bool force = false);
    void clear();

    /// Shows a Markdown text (a feed article), without the YAML header the core writes before it.
    void showMarkdown(const QString &markdown);
    /// A page (the article of a feed with its style): rich text, links open in the browser.
    void showHtml(const QString &html);
    /// A saved .html page from the list, with its own style (no scripts).
    void showHtmlFile(const QString &path);
    /// Plain text with no search words (the text of a DEVONthink record, or the reason it has none).
    void showText(const QString &text);

    /// Moves to the next (+1) or the previous (-1) match of the search words in a text preview, going round at the ends.
    void stepMatch(int delta);

    /// The Inbox: only text files in it can be edited here.
    void setInbox(const QString &inbox) { m_inbox = inbox; }

    /// Asks what to do with unsaved edits (Save or Discard). False means the change of file or the exit must not go on.
    bool confirmLeave();

    /// Remembers the page of the PDF being read (only those of the Inbox are kept, in the same file as the Windows app);  blocking waits for the core, for the moment of closing.
    void rememberPosition(bool blocking = false);

    /// The page of the PDF in view (0 when none is open) and a page to go to as soon as the next PDF has loaded.
    int currentPdfPage() const;

    /// Test: scrolls the Markdown page to this height (what the reading position follows).
    void testScrollMarkdown(int y);

    void requestPdfPage(int page) { m_forcedPage = page; }

Q_SIGNALS:
    /// A link of a page that is for the app (anaquel://doc/…), not for the browser.
    void linkClicked(const QUrl &url);

private:
    enum Page { Empty, Text, Image, Document, Web };

    void showMessage(const QString &message);
    void showPlainText(const QString &text, const QStringList &terms);
    bool showImage(const QString &path);
    bool showInOkular(const QString &path, const QStringList &terms = {});
    void buildPdfBar();
    void applyViewDefaults();
    void tryResume();
    void showExtracted(const QString &path, const QStringList &terms);
    void markTerms(const QStringList &terms);
    bool isEditable(const QString &path) const;
    void configureEditing(const QString &path);
    void setEditing(bool editing);
    bool save();
    void setDirty(bool dirty);
    void showMatch(int index);
    void updateMatchBar();

    CoreClient *m_core;
    QStackedWidget *m_stack;
    QLabel *m_empty;
    QStringList m_terms;
    QTextBrowser *m_text;
    class QWebEngineView *m_web = nullptr;
    class QWebEngineView *m_mdWeb = nullptr;
    void ensureMdWeb();
    void showMarkdownPage(const QString &path);
    void rememberMarkdown(bool blocking);
    QString m_mdPath;
    QString m_mdToken;
    int m_mdBlock = -1;
    int m_mdTotal = 0;
    double m_mdWithin = 0;
    void ensureWeb();
    QWidget *m_editBar;
    QStackedWidget *m_textStack;
    QPlainTextEdit *m_editor;
    QToolButton *m_editToggle;
    QPushButton *m_saveButton;
    QPushButton *m_discardButton;
    QLabel *m_dirtyLabel;
    QString m_inbox;
    QString m_editPath;
    QStringConverter::Encoding m_encoding = QStringConverter::Utf8;
    bool m_bom = false;
    bool m_crlf = false;
    bool m_editing = false;
    bool m_dirty = false;
    qint64 m_stampSize = 0;
    QDateTime m_stampTime;
    QWidget *m_matchBar;
    QLabel *m_matchLabel;
    QToolButton *m_previousMatch;
    QToolButton *m_nextMatch;
    QList<QTextCursor> m_matches;
    QList<QTextEdit::ExtraSelection> m_marks;
    int m_matchIndex = -1;
    QScrollArea *m_imageScroll;
    QLabel *m_image;
    QWidget *m_documentHost;
    QVBoxLayout *m_documentLayout;
    class QToolBar *m_pdfBar = nullptr;
    QString m_okularPath;
    int m_resumePage = 0;
    int m_forcedPage = 0;
    int m_forced = 0;
    bool m_resumeKnown = false;
    bool m_docReady = false;
    bool m_searching = false;
    KParts::ReadOnlyPart *m_okular = nullptr;
    bool m_okularTried = false;
    QString m_current;
};
