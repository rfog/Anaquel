#include "DevonthinkPanel.h"

#include "CoreClient.h"

#include <QApplication>
#include <QClipboard>
#include <QFont>
#include <QHBoxLayout>
#include <QIcon>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QKeyEvent>
#include <QLabel>
#include <QListWidget>
#include <QMenu>
#include <QToolButton>
#include <QVBoxLayout>

namespace {
constexpr int UuidRole = Qt::UserRole + 1;
constexpr int GroupRole = Qt::UserRole + 2;
constexpr int DatabaseRole = Qt::UserRole + 3;
constexpr int UrlRole = Qt::UserRole + 4;

QString lastLineOf(const QByteArray &text)
{
    const QStringList lines = QString::fromUtf8(text).trimmed().split(QLatin1Char('\n'));
    return lines.isEmpty() ? QString() : lines.last().trimmed();
}
}

DevonthinkPanel::DevonthinkPanel(CoreClient *core, QWidget *parent)
    : QWidget(parent)
    , m_core(core)
{
    auto *layout = new QVBoxLayout(this);
    layout->setContentsMargins(0, 0, 0, 0);
    layout->setSpacing(0);

    auto *bar = new QHBoxLayout;
    bar->setContentsMargins(6, 4, 6, 4);
    m_backButton = new QToolButton(this);
    m_backButton->setIcon(QIcon::fromTheme(QStringLiteral("go-up")));
    m_backButton->setToolTip(QStringLiteral("Volver al grupo anterior (Retroceso)"));
    m_backButton->setAutoRaise(true);
    auto *reload = new QToolButton(this);
    reload->setIcon(QIcon::fromTheme(QStringLiteral("view-refresh")));
    reload->setToolTip(QStringLiteral("Volver a leer de DEVONthink"));
    reload->setAutoRaise(true);
    m_title = new QLabel(this);
    QFont font = m_title->font();
    font.setBold(true);
    m_title->setFont(font);
    bar->addWidget(m_backButton);
    bar->addWidget(m_title, 1);
    bar->addWidget(reload);
    layout->addLayout(bar);

    m_list = new QListWidget(this);
    m_list->setContextMenuPolicy(Qt::CustomContextMenu);
    m_list->setUniformItemSizes(true);
    layout->addWidget(m_list, 1);

    connect(m_backButton, &QToolButton::clicked, this, &DevonthinkPanel::goBack);
    connect(reload, &QToolButton::clicked, this, &DevonthinkPanel::reload);
    connect(m_list, &QListWidget::itemActivated, this, &DevonthinkPanel::enter);
    connect(m_list, &QListWidget::currentItemChanged, this, [this] { previewCurrent(); });
    connect(m_list, &QListWidget::customContextMenuRequested, this, [this](const QPoint &position) {
        QListWidgetItem *item = m_list->itemAt(position);
        if (!item) {
            return;
        }
        QMenu menu(this);
        if (item->data(GroupRole).toBool()) {
            menu.addAction(QIcon::fromTheme(QStringLiteral("folder-open")), QStringLiteral("Entrar en el grupo"), this, [this, item] { enter(item); });
        }
        const QString url = item->data(UrlRole).toString();
        menu.addAction(QIcon::fromTheme(QStringLiteral("edit-copy")), QStringLiteral("Copiar enlace de DEVONthink"), this, [url] { QApplication::clipboard()->setText(url); });
        menu.exec(m_list->viewport()->mapToGlobal(position));
    });
}

void DevonthinkPanel::showRoot()
{
    m_history.clear();
    m_current = State();
    m_current.root = true;
    m_current.title = QStringLiteral("DEVONthink");
    m_query.clear();
    load();
}

void DevonthinkPanel::showGroup(const QString &uuid, const QString &title, const QString &databaseUuid, bool isDatabase)
{
    m_history.clear();
    m_current = State{uuid, title, databaseUuid, false, isDatabase};
    m_query.clear();
    load();
}

void DevonthinkPanel::reload()
{
    load();
}

void DevonthinkPanel::search(const QString &query)
{
    m_query = query.trimmed();
    load();
}

void DevonthinkPanel::load()
{
    const int id = ++m_listId;
    m_backButton->setEnabled(!m_history.isEmpty());
    const bool searching = !m_query.isEmpty();
    m_title->setText(searching ? QStringLiteral("Buscar «%1» en %2").arg(m_query, m_current.title) : m_current.title);
    m_list->clear();
    Q_EMIT status(QStringLiteral("Leyendo de DEVONthink…"));
    Q_EMIT busyChanged(true);

    QStringList arguments = {QStringLiteral("devonthink")};
    if (searching) {
        arguments << QStringLiteral("search") << m_query;
        if (!m_current.root && !m_current.database.isEmpty()) {
            arguments << QStringLiteral("--db") << m_current.database;
        }
        if (!m_current.root && !m_current.isDatabase && !m_current.uuid.isEmpty()) {
            arguments << QStringLiteral("--group") << m_current.uuid;
        }
    } else if (m_current.root) {
        arguments << QStringLiteral("databases");
    } else {
        arguments << QStringLiteral("children") << m_current.uuid;
    }
    m_core->run(arguments, this, [this, id, searching](int exitCode, const QByteArray &out, const QByteArray &err) {
        if (id != m_listId) {
            return; // an older answer, another click came after it
        }
        Q_EMIT busyChanged(false);
        if (exitCode != 0) {
            Q_EMIT status(lastLineOf(err.isEmpty() ? out : err));
            Q_EMIT textReady(QString::fromUtf8(err.isEmpty() ? out : err).trimmed());
            return;
        }
        fill(out, searching);
    });
}

void DevonthinkPanel::fill(const QByteArray &out, bool searching)
{
    const QJsonObject reply = QJsonDocument::fromJson(out).object();
    m_list->clear();
    auto add = [this](const QString &uuid, const QString &name, const QString &details, bool group, const QString &database, const QString &icon, const QString &tooltip) {
        auto *item = new QListWidgetItem(QIcon::fromTheme(icon), name + (details.isEmpty() ? QString() : QStringLiteral("\n") + details), m_list);
        item->setData(UuidRole, uuid);
        item->setData(GroupRole, group);
        item->setData(DatabaseRole, database);
        item->setData(UrlRole, QStringLiteral("x-devonthink-item://") + uuid);
        item->setToolTip(tooltip.isEmpty() ? name : tooltip);
    };
    int count = 0;
    if (m_current.root && !searching) {
        for (const auto &value : reply.value(QStringLiteral("databases")).toArray()) {
            const QJsonObject database = value.toObject();
            add(database.value(QStringLiteral("rootUuid")).toString(), database.value(QStringLiteral("name")).toString(), QStringLiteral("Base de datos"), true,
                database.value(QStringLiteral("uuid")).toString(), QStringLiteral("server-database"), QString());
            ++count;
        }
    } else {
        for (const auto &value : reply.value(QStringLiteral("items")).toArray()) {
            const QJsonObject entry = value.toObject();
            const bool group = entry.value(QStringLiteral("isGroup")).toBool();
            const QString kind = entry.value(QStringLiteral("kind")).toString();
            const QString icon = group ? (kind.contains(QLatin1String("nteligente"), Qt::CaseInsensitive) ? QStringLiteral("folder-saved-search") : QStringLiteral("folder"))
                                       : QStringLiteral("text-x-generic");
            const QString database = entry.value(QStringLiteral("databaseUuid")).toString();
            const QString location = entry.value(QStringLiteral("location")).toString();
            add(entry.value(QStringLiteral("uuid")).toString(), entry.value(QStringLiteral("name")).toString(), entry.value(QStringLiteral("details")).toString(), group,
                database.isEmpty() ? m_current.database : database, icon, entry.value(QStringLiteral("name")).toString() + QLatin1Char('\n') + entry.value(QStringLiteral("database")).toString() + location);
            ++count;
        }
    }
    if (searching) {
        const int total = reply.value(QStringLiteral("total")).toInt(count);
        Q_EMIT status(QStringLiteral("DEVONthink: %1 resultado(s)%2").arg(total).arg(total > count ? QStringLiteral(" (se muestran %1)").arg(count) : QString()));
    } else {
        Q_EMIT status(QStringLiteral("DEVONthink · %1: %2 elemento(s)").arg(m_current.title).arg(count));
    }
    Q_EMIT textReady(QString());
    if (count > 0) {
        m_list->setCurrentRow(0);
    }
}

void DevonthinkPanel::enter(QListWidgetItem *item)
{
    if (!item || !item->data(GroupRole).toBool()) {
        return;
    }
    m_history.append(m_current);
    // The database rows carry their own database; the others keep the one being browsed
    const QString database = item->data(DatabaseRole).toString();
    m_current = State{item->data(UuidRole).toString(), item->text().section(QLatin1Char('\n'), 0, 0), database.isEmpty() ? m_current.database : database, false, m_current.root};
    m_query.clear();
    load();
}

void DevonthinkPanel::goBack()
{
    if (m_history.isEmpty()) {
        return;
    }
    m_current = m_history.takeLast();
    m_query.clear();
    load();
}

void DevonthinkPanel::previewCurrent()
{
    QListWidgetItem *item = m_list->currentItem();
    const int id = ++m_textId;
    if (!item || item->data(GroupRole).toBool()) {
        Q_EMIT textReady(QString());
        return;
    }
    Q_EMIT status(QStringLiteral("Pidiendo el texto a DEVONthink…"));
    m_core->run({QStringLiteral("devonthink"), QStringLiteral("text"), item->data(UuidRole).toString()}, this, [this, id](int exitCode, const QByteArray &out, const QByteArray &err) {
        if (id != m_textId) {
            return;
        }
        if (exitCode != 0) {
            Q_EMIT textReady(QString::fromUtf8(err.isEmpty() ? out : err).trimmed());
            return;
        }
        Q_EMIT textReady(QString::fromUtf8(out));
    });
}

void DevonthinkPanel::keyPressEvent(QKeyEvent *event)
{
    if (event->key() == Qt::Key_Backspace) {
        goBack();
        return;
    }
    QWidget::keyPressEvent(event);
}
