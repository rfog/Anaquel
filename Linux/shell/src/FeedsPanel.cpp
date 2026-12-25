#include "FeedsPanel.h"

#include "CoreClient.h"

#include <QAction>
#include <QApplication>
#include <QGuiApplication>
#include <QSignalBlocker>
#include <utility>
#include <QComboBox>
#include <QDateTime>
#include <QDesktopServices>
#include <QFileInfo>
#include <QFont>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QKeyEvent>
#include <QListWidget>
#include <QToolBar>
#include <QUrl>
#include <QVBoxLayout>

namespace {
QIcon icon(const char *name, const char *fallback = "applications-other")
{
    return QIcon::fromTheme(QString::fromLatin1(name), QIcon::fromTheme(QString::fromLatin1(fallback)));
}
}

FeedsPanel::FeedsPanel(CoreClient *core, QWidget *parent)
    : QWidget(parent)
    , m_core(core)
{
    auto *layout = new QVBoxLayout(this);
    layout->setContentsMargins(0, 0, 0, 0);
    layout->setSpacing(0);

    auto *bar = new QToolBar(this);
    bar->setIconSize(QSize(18, 18));
    bar->setToolButtonStyle(Qt::ToolButtonIconOnly);
    layout->addWidget(bar);
    connect(qApp, &QGuiApplication::applicationStateChanged, this, [this](Qt::ApplicationState state) {
        if (state == Qt::ApplicationActive) {
            refreshOnActivate();
        }
    });

    bar->addAction(icon("view-refresh"), QStringLiteral("Recargar"), this, &FeedsPanel::reload)->setToolTip(QStringLiteral("Volver a descargar las entradas de esta fuente (R)"));
    m_showRead = bar->addAction(icon("mail-mark-read"), QStringLiteral("Leídas"));
    m_showRead->setCheckable(true);
    m_showRead->setToolTip(QStringLiteral("Mostrar también las entradas ya leídas"));
    connect(m_showRead, &QAction::toggled, this, &FeedsPanel::reload);
    bar->addSeparator();

    m_profile = new QComboBox(this);
    m_profile->addItem(QStringLiteral("A4"));
    m_profile->addItem(QStringLiteral("A5 lectura"));
    m_profile->setToolTip(QStringLiteral("Perfil de página del PDF"));
    bar->addWidget(m_profile);
    m_css = new QComboBox(this);
    m_css->setToolTip(QStringLiteral("Estilo adicional (CSS) del PDF: el de Configuración, o uno de la lista"));
    m_css->setMinimumContentsLength(12);
    bar->addWidget(m_css);
    auto *cssFolder = bar->addAction(icon("folder-open"), QStringLiteral("Carpeta de estilos"));
    cssFolder->setToolTip(QStringLiteral("Abrir la carpeta de los estilos CSS (la compartida si hay configuración compartida)"));
    connect(cssFolder, &QAction::triggered, this, [this] {
        if (!m_cssFolder.isEmpty()) {
            QDesktopServices::openUrl(QUrl::fromLocalFile(m_cssFolder));
        }
    });
    connect(m_css, QOverload<int>::of(&QComboBox::activated), this, [this] { openArticle(); });
    loadStyles();

    m_fullArticle = bar->addAction(icon("download", "document-open-remote"), QStringLiteral("Artículo completo"));
    m_fullArticle->setCheckable(true);
    m_fullArticle->setToolTip(QStringLiteral("Descargar el artículo completo cuando el feed solo trae un resumen (W): vale para ver, resumir, traducir y guardar"));
    connect(m_fullArticle, &QAction::toggled, this, &FeedsPanel::openArticle);
    bar->addSeparator();

    auto add = [this, bar](const QString &text, const QIcon &ic, const QString &tip, auto slot) {
        QAction *action = bar->addAction(ic, text, this, slot);
        action->setToolTip(tip);
        m_entryActions << action;
        return action;
    };
    add(QStringLiteral("Resumen"), icon("view-list-text", "text-x-generic"), QStringLiteral("Resumen con IA, guardado directamente en el Inbox (S)"), [this] {
        const int i = current();
        if (i >= 0) {
            QStringList summaryArguments = {QStringLiteral("feeds"), QStringLiteral("summarize"), m_entries[i].source, m_entries[i].code, QStringLiteral("--inbox")};
            if (m_fullArticle->isChecked()) {
                summaryArguments << QStringLiteral("--full");
            }
            Q_EMIT summaryRequested(m_entries[i].title, summaryArguments);
        }
    });
    add(QStringLiteral("Traducir"), icon("preferences-desktop-locale", "applications-education-language"), QStringLiteral("Traducir el artículo al español y verlo a la derecha (T); «Original» vuelve al texto de la fuente"), [this] {
        const int i = current();
        if (i >= 0) {
            act(QStringLiteral("Traduciendo"), {QStringLiteral("feeds"), QStringLiteral("translate"), m_entries[i].source, m_entries[i].code}, true, false);
        }
    });
    add(QStringLiteral("Original"), icon("document-revert", "edit-undo"), QStringLiteral("Volver a ver el texto original de la entrada"), [this] { openArticle(); });
    add(QStringLiteral("PDF"), icon("application-pdf"), QStringLiteral("Crear el PDF del artículo en el Inbox y marcarlo como leído (P)"), [this] {
        const int i = current();
        if (i >= 0) {
            QStringList pdfArguments = {QStringLiteral("feeds"), QStringLiteral("pdf"), m_entries[i].source, m_entries[i].code, QStringLiteral("--profile"), m_profile->currentText()};
            if (!m_css->currentData().toString().isEmpty()) {
                pdfArguments << QStringLiteral("--css") << m_css->currentData().toString();
            }
            act(QStringLiteral("Creando el PDF"), pdfArguments, false, true);
        }
    });
    add(QStringLiteral("Guardar"), icon("document-save"), QStringLiteral("Guardar el artículo como página HTML, con el estilo elegido, en el Inbox (F)"), [this] {
        const int i = current();
        if (i >= 0) {
            QStringList htmlArguments = {QStringLiteral("feeds"), QStringLiteral("html"), m_entries[i].source, m_entries[i].code, QStringLiteral("--inbox")};
            if (!m_css->currentData().toString().isEmpty()) {
                htmlArguments << QStringLiteral("--css") << m_css->currentData().toString();
            }
            act(QStringLiteral("Guardando"), htmlArguments, false, false);
        }
    });
    add(QStringLiteral("Leída"), icon("mail-mark-read"), QStringLiteral("Marcar la entrada como leída o como no leída (M)"), [this] { toggleRead(); });
    add(QStringLiteral("Abrir"), icon("internet-web-browser", "applications-internet"), QStringLiteral("Abrir la entrada original en el navegador (O)"), [this] {
        const int i = current();
        if (i >= 0 && !m_entries[i].link.isEmpty()) {
            QDesktopServices::openUrl(QUrl(m_entries[i].link));
        }
    });

    m_list = new QListWidget(this);
    m_list->setAlternatingRowColors(true);
    m_list->setSelectionMode(QAbstractItemView::SingleSelection);
    layout->addWidget(m_list, 1);
    connect(m_list, &QListWidget::currentRowChanged, this, [this](int row) {
        for (QAction *action : std::as_const(m_entryActions)) {
            action->setEnabled(row >= 0 && !m_busy);
        }
        if (row >= 0) {
            openArticle();
        }
    });
    for (QAction *action : std::as_const(m_entryActions)) {
        action->setEnabled(false);
    }
}

int FeedsPanel::current() const
{
    const int row = m_list->currentRow();
    return row >= 0 && row < m_entries.size() ? row : -1;
}

void FeedsPanel::showSource(const QString &name)
{
    m_source = name;
    reload();
}

void FeedsPanel::reload()
{
    m_loading = true;
    loadStyles();
    QStringList arguments = {QStringLiteral("feeds"), QStringLiteral("fetch")};
    if (!m_source.isEmpty()) {
        arguments << m_source;
    }
    arguments << QStringLiteral("--json") << QStringLiteral("--max") << QStringLiteral("100");
    if (!m_showRead->isChecked()) {
        arguments << QStringLiteral("--unread");
    }
    Q_EMIT status(QStringLiteral("Descargando %1…").arg(m_source.isEmpty() ? QStringLiteral("los feeds") : QStringLiteral("«%1»").arg(m_source)));
    Q_EMIT busyChanged(true);
    m_core->run(arguments, this, [this](int exitCode, const QByteArray &out, const QByteArray &err) {
        Q_EMIT busyChanged(false);
        m_loading = false;
        m_lastLoad.restart();
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (reply.isEmpty()) {
            const QStringList lines = QString::fromUtf8(err).split(QLatin1Char('\n'), Qt::SkipEmptyParts);
            Q_EMIT status(lines.isEmpty() ? QStringLiteral("No se pudo descargar el feed (código %1).").arg(exitCode) : lines.last().trimmed());
            return;
        }
        fill(reply.value(QStringLiteral("sources")).toArray());
    });
}

void FeedsPanel::fill(const QJsonArray &sources)
{
    const bool quiet = std::exchange(m_quiet, false);
    const int before = current();
    const QString keepSource = before >= 0 ? m_entries[before].source : QString();
    const QString keepCode = before >= 0 ? m_entries[before].code : QString();
    m_entries.clear();
    m_list->blockSignals(true);
    m_list->clear();
    int total = 0;
    int unread = 0;
    for (const auto &value : sources) {
        const QJsonObject source = value.toObject();
        Q_EMIT unreadChanged(source.value(QStringLiteral("name")).toString(), source.value(QStringLiteral("unread")).toInt());
        unread += source.value(QStringLiteral("unread")).toInt();
        for (const auto &e : source.value(QStringLiteral("entries")).toArray()) {
            const QJsonObject entry = e.toObject();
            Entry item;
            item.source = source.value(QStringLiteral("name")).toString();
            item.code = entry.value(QStringLiteral("code")).toString();
            item.title = entry.value(QStringLiteral("title")).toString();
            item.link = entry.value(QStringLiteral("link")).toString();
            item.published = entry.value(QStringLiteral("published")).toString();
            item.read = entry.value(QStringLiteral("read")).toBool();
            m_entries << item;
        }
        total += source.value(QStringLiteral("total")).toInt();
    }
    // With several sources the entries are merged, oldest first like the app does; entries with no date go last
    std::stable_sort(m_entries.begin(), m_entries.end(), [](const Entry &a, const Entry &b) {
        if (a.published.isEmpty() != b.published.isEmpty()) {
            return !a.published.isEmpty();
        }
        return a.published < b.published;
    });
    for (const Entry &entry : std::as_const(m_entries)) {
        auto *item = new QListWidgetItem(m_list);
        Q_UNUSED(entry)
        refreshItem(item);
    }
    m_list->blockSignals(false);
    Q_EMIT status(QStringLiteral("%1 entrada(s) mostradas · %2 sin leer de %3").arg(m_entries.size()).arg(unread).arg(total));
    if (!m_entries.isEmpty()) {
        if (quiet) {
            for (int i = 0; i < m_entries.size(); ++i) {
                if (m_entries[i].source == keepSource && m_entries[i].code == keepCode) {
                    // Same entry still there: select it without reopening the article, so the reading position stays
                    QSignalBlocker blocker(m_list);
                    m_list->setCurrentRow(i);
                    return;
                }
            }
        }
        m_list->setCurrentRow(0); // the first one is opened, as the app does
        m_list->setFocus();
    } else {
        Q_EMIT articleReady(QStringLiteral("# Sin entradas\n\nNo hay entradas sin leer. Con el botón «Leídas» se ven también las ya leídas."));
    }
}

void FeedsPanel::refreshItem(QListWidgetItem *item)
{
    const int row = m_list->row(item);
    if (row < 0 || row >= m_entries.size()) {
        return;
    }
    const Entry &entry = m_entries[row];
    QDateTime when = QDateTime::fromString(entry.published, Qt::ISODate);
    const QString date = when.isValid() ? when.toLocalTime().toString(QStringLiteral("yyyy-MM-dd")) : QString();
    item->setText(entry.title + QStringLiteral("\n") + (m_source.isEmpty() ? entry.source + QStringLiteral(" · ") : QString()) + date);
    QFont font = item->font();
    font.setBold(!entry.read);
    item->setFont(font);
    item->setIcon(icon(entry.read ? "mail-read" : "mail-unread"));
}

void FeedsPanel::openArticle()
{
    const int i = current();
    if (i < 0) {
        return;
    }
    QStringList arguments = {QStringLiteral("feeds"), QStringLiteral("html"), m_entries[i].source, m_entries[i].code};
    if (m_fullArticle->isChecked()) {
        arguments << QStringLiteral("--full");
    }
    if (!m_css->currentData().toString().isEmpty()) {
        arguments << QStringLiteral("--css") << m_css->currentData().toString();
    }
    const QString code = m_entries[i].code;
    Q_EMIT status(m_fullArticle->isChecked() ? QStringLiteral("Descargando el artículo completo…") : QStringLiteral("Abriendo la entrada…"));
    m_core->run(arguments, this, [this, code](int exitCode, const QByteArray &out, const QByteArray &err) {
        const int now = current();
        if (now < 0 || m_entries[now].code != code) {
            return; // another entry was chosen while this one was loading
        }
        if (exitCode != 0) {
            const QStringList lines = QString::fromUtf8(err).split(QLatin1Char('\n'), Qt::SkipEmptyParts);
            Q_EMIT articleReady(QStringLiteral("# No se pudo abrir\n\n") + (lines.isEmpty() ? QString() : lines.last()));
            Q_EMIT status(lines.isEmpty() ? QString() : lines.last().trimmed());
            return;
        }
        Q_EMIT articleHtmlReady(QString::fromUtf8(out));
        Q_EMIT status(m_entries[now].title);
    });
}

/// An action on the entry in focus (summary, translation, PDF…): the window stays usable while the core works, and what it saves goes to the Inbox.
void FeedsPanel::act(const QString &title, const QStringList &arguments, bool showOutput, bool marksRead)
{
    const int i = current();
    if (i < 0 || m_busy) {
        return;
    }
    QStringList full = arguments;
    if (m_fullArticle->isChecked()) {
        full << QStringLiteral("--full"); // every action works on the full article when that button is on
    }
    m_busy = true;
    for (QAction *action : std::as_const(m_entryActions)) {
        action->setEnabled(false);
    }
    Q_EMIT busyChanged(true);
    Q_EMIT status(title + QStringLiteral("… (puede tardar)"));
    const QString code = m_entries[i].code;
    m_core->run(full, this, [this, title, showOutput, marksRead, code](int exitCode, const QByteArray &out, const QByteArray &err) {
        m_busy = false;
        for (QAction *action : std::as_const(m_entryActions)) {
            action->setEnabled(current() >= 0);
        }
        Q_EMIT busyChanged(false);
        if (exitCode != 0) {
            const QStringList lines = QString::fromUtf8(err).split(QLatin1Char('\n'), Qt::SkipEmptyParts);
            Q_EMIT status(title + QStringLiteral(": ") + (lines.isEmpty() ? QStringLiteral("falló") : lines.last().trimmed()));
            return;
        }
        if (showOutput) {
            Q_EMIT articleReady(QString::fromUtf8(out));
            Q_EMIT status(title + QStringLiteral(": hecho"));
            return;
        }
        QString saved;
        for (const QString &line : QString::fromUtf8(out).split(QLatin1Char('\n'), Qt::SkipEmptyParts)) {
            if (line.startsWith(QLatin1String("PDF:")) || line.startsWith(QLatin1String("Guardado en el Inbox:"))) {
                saved = QFileInfo(line.section(QLatin1Char(':'), 1).trimmed().section(QStringLiteral("  ("), 0, 0)).fileName();
            }
        }
        Q_EMIT status(saved.isEmpty() ? title + QStringLiteral(": hecho") : QStringLiteral("Guardado en el Inbox: ") + saved);
        Q_EMIT filesCreated();
        if (marksRead) {
            for (int row = 0; row < m_entries.size(); ++row) {
                if (m_entries[row].code == code) {
                    m_entries[row].read = true;
                    refreshItem(m_list->item(row));
                }
            }
        }
    });
}

void FeedsPanel::toggleRead()
{
    const int i = current();
    if (i < 0) {
        return;
    }
    const bool nowRead = !m_entries[i].read;
    QStringList arguments = {QStringLiteral("feeds"), QStringLiteral("mark"), m_entries[i].source, m_entries[i].code};
    if (!nowRead) {
        arguments << QStringLiteral("--unread");
    }
    const QString code = m_entries[i].code;
    m_core->run(arguments, this, [this, code, nowRead](int exitCode, const QByteArray &, const QByteArray &) {
        if (exitCode != 0) {
            return;
        }
        for (int row = 0; row < m_entries.size(); ++row) {
            if (m_entries[row].code == code) {
                m_entries[row].read = nowRead;
                refreshItem(m_list->item(row));
            }
        }
    });
}

void FeedsPanel::step(int delta)
{
    const int row = qBound(0, m_list->currentRow() + delta, qMax(0, m_list->count() - 1));
    // The setting «marcar como leída al pasar»: going forward (J) marks the entry that is left, also on the last one or the only one, where the selection does not move
    const int leaving = m_list->currentRow();
    if (m_autoRead && delta > 0 && leaving >= 0 && leaving < m_entries.size() && !m_entries[leaving].read) {
        toggleRead();
    }
    m_list->setCurrentRow(row);
}

/// The reading keys of the app: J and K for the next and the previous entry, and one letter for each button.
bool FeedsPanel::handleKey(QKeyEvent *event)
{
    if (event->modifiers() & (Qt::ControlModifier | Qt::AltModifier)) {
        return false;
    }
    switch (event->key()) {
    case Qt::Key_J: step(1); return true;
    case Qt::Key_K: step(-1); return true;
    case Qt::Key_G: m_list->setCurrentRow(event->modifiers() & Qt::ShiftModifier ? m_list->count() - 1 : 0); return true;
    case Qt::Key_M: toggleRead(); return true;
    case Qt::Key_W: m_fullArticle->toggle(); return true;
    case Qt::Key_R: reload(); return true;
    case Qt::Key_S: triggerAction(QStringLiteral("Resumen")); return true;
    case Qt::Key_T: triggerAction(QStringLiteral("Traducir")); return true;
    case Qt::Key_P: triggerAction(QStringLiteral("PDF")); return true;
    case Qt::Key_F: triggerAction(QStringLiteral("Guardar")); return true;
    case Qt::Key_O:
        for (QAction *action : std::as_const(m_entryActions)) {
            if (action->text() == QLatin1String("Abrir")) {
                action->trigger();
            }
        }
        return true;
    default:
        break;
    }
    return false;
}

void FeedsPanel::keyPressEvent(QKeyEvent *event)
{
    if (!handleKey(event)) {
        QWidget::keyPressEvent(event);
    }
}

/// The stylesheets that can be picked (local and shared folders), as the core lists them.
void FeedsPanel::loadStyles()
{
    const QString previous = m_css->currentData().toString();
    m_core->run({QStringLiteral("feeds"), QStringLiteral("styles")}, this, [this, previous](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        m_cssFolder = reply.value(QStringLiteral("folder")).toString();
        m_autoRead = reply.value(QStringLiteral("autoRead")).toBool();
        m_css->clear();
        m_css->addItem(QStringLiteral("Estilo de Configuración"), QString());
        for (const QJsonValue &style : reply.value(QStringLiteral("styles")).toArray()) {
            m_css->addItem(style.toString(), style.toString());
        }
        const int at = m_css->findData(previous);
        m_css->setCurrentIndex(at < 0 ? 0 : at);
    });
}

void FeedsPanel::triggerAction(const QString &text)
{
    for (QAction *action : std::as_const(m_entryActions)) {
        if (action->text() == text) {
            action->trigger();
        }
    }
}

void FeedsPanel::refreshOnActivate()
{
    if (!isVisible() || m_loading || (m_lastLoad.isValid() && m_lastLoad.elapsed() < 60000)) {
        return;
    }
    m_quiet = true;
    reload();
}
