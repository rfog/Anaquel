#include "BasePicker.h"

#include "CoreClient.h"

#include <QHBoxLayout>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QListWidget>
#include <QPushButton>
#include <QSettings>
#include <QVBoxLayout>

namespace
{
constexpr int RootRole = Qt::UserRole + 1;
}

BasePicker::BasePicker(CoreClient *core, const QString &key, bool onlyIndexed, bool withInbox, QWidget *parent)
    : QWidget(parent)
    , m_key(QStringLiteral("bases-choice/") + key)
{
    auto *layout = new QVBoxLayout(this);
    layout->setContentsMargins(0, 0, 0, 0);
    auto *head = new QHBoxLayout;
    head->addWidget(new QLabel(QStringLiteral("Bases (clic para marcar o desmarcar varias):"), this));
    head->addStretch();
    m_toggle = new QPushButton(this);
    head->addWidget(m_toggle);
    layout->addLayout(head);
    m_list = new QListWidget(this);
    m_list->setSelectionMode(QAbstractItemView::MultiSelection);
    m_list->setMaximumHeight(120);
    layout->addWidget(m_list);

    // One button for both ways: with something selected it clears the selection, with nothing selected it selects everything
    connect(m_toggle, &QPushButton::clicked, this, [this] {
        if (m_list->selectedItems().isEmpty()) {
            m_list->selectAll();
        } else {
            m_list->clearSelection();
        }
    });
    connect(m_list, &QListWidget::itemSelectionChanged, this, [this] {
        updateToggle();
        if (!m_loading) {
            save();
            Q_EMIT selectionChanged();
        }
    });
    updateToggle();

    core->run({QStringLiteral("where"), QStringLiteral("--json")}, this, [this, onlyIndexed, withInbox](int, const QByteArray &out, const QByteArray &) {
        const QJsonArray bases = QJsonDocument::fromJson(out).object().value(QStringLiteral("bases")).toArray();
        const QSettings settings;
        const QStringList chosen = settings.value(m_key).toStringList();
        // A remembered choice only counts while it still names a base that exists (bases come and go); otherwise everything starts selected
        bool remembered = false;
        for (const QJsonValue &value : bases) {
            remembered = remembered || chosen.contains(value.toObject().value(QStringLiteral("name")).toString());
        }
        for (const QJsonValue &value : bases) {
            const QJsonObject base = value.toObject();
            if ((base.value(QStringLiteral("isInbox")).toBool() && !withInbox) || (onlyIndexed && !base.value(QStringLiteral("indexed")).toBool()) || !base.value(QStringLiteral("exists")).toBool()) {
                continue;
            }
            const QString name = base.value(QStringLiteral("name")).toString();
            auto *item = new QListWidgetItem(name, m_list);
            item->setData(RootRole, base.value(QStringLiteral("root")).toString());
            item->setToolTip(base.value(QStringLiteral("root")).toString());
            item->setSelected(!remembered || chosen.contains(name));
        }
        m_list->setMaximumHeight(qBound(48, m_list->count() * 22 + 8, 120));
        m_loading = false;
        updateToggle();
        Q_EMIT selectionChanged();
    });
}

void BasePicker::updateToggle()
{
    m_toggle->setText(m_list->selectedItems().isEmpty() ? QStringLiteral("Seleccionar todas") : QStringLiteral("Quitar la selección"));
}

QStringList BasePicker::selectedNames() const
{
    QStringList names;
    for (auto *item : m_list->selectedItems()) names << item->text();
    return names;
}

QStringList BasePicker::selectedRoots() const
{
    QStringList roots;
    for (auto *item : m_list->selectedItems()) roots << item->data(RootRole).toString();
    return roots;
}

bool BasePicker::allSelected() const
{
    return m_list->count() > 0 && m_list->selectedItems().size() == m_list->count();
}

QStringList BasePicker::nameArguments() const
{
    QStringList arguments;
    if (!allSelected()) {
        for (const QString &name : selectedNames()) {
            arguments << QStringLiteral("--base") << name;
        }
    }
    return arguments;
}

void BasePicker::save()
{
    QSettings().setValue(m_key, selectedNames());
}
