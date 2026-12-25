#include "PdfPagesDialog.h"

#include "CoreClient.h"

#include <QFileDialog>
#include <QFileInfo>
#include <QHBoxLayout>
#include <QIcon>
#include <QInputDialog>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QLineEdit>
#include <QListWidget>
#include <QMessageBox>
#include <QPainter>
#include <QPdfDocument>
#include <QPushButton>
#include <QTimer>
#include <QVBoxLayout>

namespace
{
constexpr QSize ThumbSize(120, 160);
constexpr int PageRole = Qt::UserRole + 1;

QIcon icon(const char *name, const char *fallback = nullptr)
{
    QIcon found = QIcon::fromTheme(QString::fromLatin1(name));
    return found.isNull() && fallback ? QIcon::fromTheme(QString::fromLatin1(fallback)) : found;
}
}

PdfPagesDialog::PdfPagesDialog(CoreClient *core, const QString &path, const QString &inbox, QWidget *parent)
    : QDialog(parent)
    , m_core(core)
    , m_path(path)
    , m_inbox(inbox)
    , m_document(new QPdfDocument(this))
    , m_renderTimer(new QTimer(this))
{
    setWindowTitle(QStringLiteral("Organizar páginas — %1").arg(QFileInfo(path).fileName()));
    resize(760, 560);
    auto *layout = new QVBoxLayout(this);
    layout->addWidget(new QLabel(QStringLiteral("Elige las páginas (Ctrl o Mayús para varias, Ctrl+A todas). Girar cambia el PDF en su sitio sin recomprimir nada; extraer crea un PDF nuevo en el Inbox y no toca el original."), this));
    static_cast<QLabel *>(layout->itemAt(0)->widget())->setWordWrap(true);

    m_list = new QListWidget(this);
    m_list->setViewMode(QListView::IconMode);
    m_list->setIconSize(ThumbSize);
    m_list->setGridSize(QSize(ThumbSize.width() + 24, ThumbSize.height() + 36));
    m_list->setResizeMode(QListView::Adjust);
    m_list->setMovement(QListView::Snap);
    m_list->setDragDropMode(QAbstractItemView::InternalMove);
    m_list->setSelectionMode(QAbstractItemView::ExtendedSelection);
    m_list->setWordWrap(false);
    layout->addWidget(m_list, 1);

    m_status = new QLabel(this);
    m_status->setWordWrap(true);
    layout->addWidget(m_status);

    auto *buttons = new QHBoxLayout;
    m_left = new QPushButton(icon("object-rotate-left"), QStringLiteral("Girar a la izquierda"), this);
    m_right = new QPushButton(icon("object-rotate-right"), QStringLiteral("Girar a la derecha"), this);
    m_half = new QPushButton(icon("object-flip-vertical", "view-refresh"), QStringLiteral("180°"), this);
    m_extract = new QPushButton(icon("document-export", "edit-copy"), QStringLiteral("Extraer al Inbox…"), this);
    m_before = new QPushButton(icon("go-previous"), QStringLiteral("Antes"), this);
    m_before->setToolTip(QStringLiteral("Mover las páginas elegidas una posición hacia el principio (también se pueden arrastrar)"));
    m_after = new QPushButton(icon("go-next"), QStringLiteral("Después"), this);
    m_after->setToolTip(QStringLiteral("Mover las páginas elegidas una posición hacia el final"));
    m_remove = new QPushButton(icon("edit-delete"), QStringLiteral("Quitar"), this);
    m_remove->setToolTip(QStringLiteral("Dejar fuera las páginas elegidas de la versión reordenada (el PDF no cambia hasta guardarla)"));
    m_saveArranged = new QPushButton(icon("document-save-as", "document-save"), QStringLiteral("Guardar reordenado en el Inbox…"), this);
    m_saveArranged->setToolTip(QStringLiteral("Crea un PDF nuevo con las páginas en el orden que ves, sin las quitadas; el original no se toca"));
    auto *close = new QPushButton(QStringLiteral("Cerrar"), this);
    buttons->addWidget(m_left);
    buttons->addWidget(m_right);
    buttons->addWidget(m_half);
    buttons->addSpacing(16);
    buttons->addWidget(m_extract);
    buttons->addSpacing(16);
    buttons->addWidget(m_before);
    buttons->addWidget(m_after);
    buttons->addWidget(m_remove);
    buttons->addWidget(m_saveArranged);
    buttons->addStretch();
    buttons->addWidget(close);
    layout->addLayout(buttons);

    connect(m_left, &QPushButton::clicked, this, [this] { rotate(-90); });
    connect(m_right, &QPushButton::clicked, this, [this] { rotate(90); });
    connect(m_half, &QPushButton::clicked, this, [this] { rotate(180); });
    connect(m_extract, &QPushButton::clicked, this, &PdfPagesDialog::extract);
    connect(m_before, &QPushButton::clicked, this, [this] { moveSelected(-1); });
    connect(m_after, &QPushButton::clicked, this, [this] { moveSelected(1); });
    connect(m_remove, &QPushButton::clicked, this, &PdfPagesDialog::removeSelected);
    connect(m_saveArranged, &QPushButton::clicked, this, &PdfPagesDialog::saveArranged);
    connect(close, &QPushButton::clicked, this, &QDialog::accept);
    connect(m_list, &QListWidget::itemSelectionChanged, this, &PdfPagesDialog::updateButtons);
    m_renderTimer->setInterval(0);
    connect(m_renderTimer, &QTimer::timeout, this, &PdfPagesDialog::renderNext);

    updateButtons();
    // A protected PDF asks for its password first (it is only kept for this window)
    m_core->run({QStringLiteral("pdf-info"), m_path, QStringLiteral("--json")}, this, [this](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject info = QJsonDocument::fromJson(out).object();
        if (info.value(QStringLiteral("needsPassword")).toBool() || info.value(QStringLiteral("problem")).toString() == QLatin1String("PasswordRequired")) {
            bool ok = false;
            m_password = QInputDialog::getText(this, windowTitle(), QStringLiteral("Este PDF está protegido. Contraseña:"), QLineEdit::Password, QString(), &ok);
            if (!ok) {
                m_status->setText(QStringLiteral("Sin la contraseña no se pueden ver las páginas."));
                return;
            }
        }
        if (info.value(QStringLiteral("signed")).toBool()) {
            m_status->setText(QStringLiteral("Este PDF está firmado: girar solo se permite guardando una copia (extraer sí se puede)."));
        }
        load();
    });
}

void PdfPagesDialog::load()
{
    if (!m_password.isEmpty()) {
        m_document->setPassword(m_password);
    }
    m_document->load(m_path);
    ++m_renderGeneration;
    m_renderTimer->stop();
    const QSet<int> keep = [this] {
        QSet<int> pages;
        for (auto *item : m_list->selectedItems()) pages.insert(item->data(PageRole).toInt());
        return pages;
    }();
    m_list->clear();
    const int count = m_document->pageCount();
    for (int page = 0; page < count; ++page) {
        auto *item = new QListWidgetItem(QStringLiteral("%1").arg(page + 1), m_list);
        item->setData(PageRole, page);
        item->setTextAlignment(Qt::AlignHCenter);
        QPixmap blank(ThumbSize);
        blank.fill(QColor(235, 235, 235));
        item->setIcon(QIcon(blank));
        item->setSelected(keep.contains(page));
    }
    m_nextToRender = 0;
    if (count > 0) {
        m_renderTimer->start();
    } else if (m_document->error() != QPdfDocument::Error::None) {
        m_status->setText(QStringLiteral("No se pudo abrir el PDF."));
    }
    updateButtons();
}

/// One thumbnail per timer tick, so a PDF of hundreds of pages does not freeze the window.
void PdfPagesDialog::renderNext()
{
    if (m_nextToRender >= m_list->count()) {
        m_renderTimer->stop();
        return;
    }
    const int page = m_nextToRender++;
    const QSizeF size = m_document->pagePointSize(page);
    if (size.isEmpty()) {
        return;
    }
    const double scale = qMin(ThumbSize.width() / size.width(), ThumbSize.height() / size.height());
    const QSize target(qMax(1, int(size.width() * scale)), qMax(1, int(size.height() * scale)));
    const QImage image = m_document->render(page, target);
    // The icon keeps the page's own shape inside the thumbnail frame
    QPixmap frame(ThumbSize);
    frame.fill(Qt::transparent);
    QPainter painter(&frame);
    painter.drawImage((ThumbSize.width() - image.width()) / 2, (ThumbSize.height() - image.height()) / 2, image);
    painter.setPen(QColor(150, 150, 150));
    painter.drawRect(QRect((ThumbSize.width() - image.width()) / 2, (ThumbSize.height() - image.height()) / 2, image.width() - 1, image.height() - 1));
    painter.end();
    if (auto *item = m_list->item(page)) {
        item->setIcon(QIcon(frame));
    }
}

QString PdfPagesDialog::selectedPages() const
{
    QList<int> pages;
    for (auto *item : m_list->selectedItems()) {
        pages << item->data(PageRole).toInt() + 1;
    }
    std::sort(pages.begin(), pages.end());
    QStringList parts;
    for (int i = 0; i < pages.size();) {
        int j = i;
        while (j + 1 < pages.size() && pages[j + 1] == pages[j] + 1) ++j;
        parts << (j > i ? QStringLiteral("%1-%2").arg(pages[i]).arg(pages[j]) : QString::number(pages[i]));
        i = j + 1;
    }
    return parts.join(QLatin1Char(','));
}

void PdfPagesDialog::updateButtons()
{
    const bool any = !m_list->selectedItems().isEmpty();
    for (auto *button : {m_before, m_after, m_remove}) {
        button->setEnabled(any);
    }
    for (auto *button : {m_left, m_right, m_half, m_extract}) {
        button->setEnabled(any);
    }
}

void PdfPagesDialog::rotate(int degrees)
{
    runRotate(degrees, selectedPages(), QString(), m_password);
}

void PdfPagesDialog::runRotate(int degrees, const QString &pagesText, const QString &copy, const QString &password)
{
    QStringList arguments = {QStringLiteral("pdf-rotate"), m_path, QStringLiteral("--pages"), pagesText, QStringLiteral("--degrees"), QString::number(degrees), QStringLiteral("--json")};
    if (!copy.isEmpty()) arguments << QStringLiteral("--out") << copy;
    if (!password.isEmpty()) arguments << QStringLiteral("--password") << password;
    m_status->setText(QStringLiteral("Girando…"));
    m_core->run(arguments, this, [this, degrees, pagesText, copy](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        if (reply.value(QStringLiteral("ok")).toBool()) {
            m_status->setText(reply.value(QStringLiteral("message")).toString());
            if (copy.isEmpty()) {
                load();
                Q_EMIT fileChanged(m_path);
            } else {
                Q_EMIT extracted(copy);
            }
            return;
        }
        const QString problem = reply.value(QStringLiteral("problem")).toString();
        m_status->setText(reply.value(QStringLiteral("message")).toString());
        if (copy.isEmpty() && (problem == QLatin1String("Signed") || problem == QLatin1String("ReadOnly"))) {
            const QString why = problem == QLatin1String("Signed") ? QStringLiteral("está firmado (girarlo invalidaría la firma)") : QStringLiteral("es de solo lectura");
            if (QMessageBox::question(this, windowTitle(), QStringLiteral("Este PDF %1.\n¿Guardar una copia girada en el Inbox?").arg(why)) == QMessageBox::Yes) {
                const QFileInfo info(m_path);
                runRotate(degrees, pagesText, m_inbox + QLatin1Char('/') + info.completeBaseName() + QStringLiteral(" (girado).pdf"), m_password);
            }
        }
    });
}

void PdfPagesDialog::extract()
{
    const QString pages = selectedPages();
    QStringList arguments = {QStringLiteral("pdf-extract"), m_path, QStringLiteral("--pages"), pages, QStringLiteral("--json")};
    if (!m_password.isEmpty()) arguments << QStringLiteral("--password") << m_password;
    m_status->setText(QStringLiteral("Extrayendo…"));
    m_core->run(arguments, this, [this](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        m_status->setText(reply.value(QStringLiteral("message")).toString());
        if (reply.value(QStringLiteral("ok")).toBool()) {
            Q_EMIT extracted(reply.value(QStringLiteral("output")).toString());
        }
    });
}

/// Pages are shown by their original number; the order on screen is the order of the new file.
void PdfPagesDialog::moveSelected(int delta)
{
    QList<int> rows;
    for (auto *item : m_list->selectedItems()) rows << m_list->row(item);
    std::sort(rows.begin(), rows.end());
    if (delta > 0) std::reverse(rows.begin(), rows.end());
    for (int row : rows) {
        const int target = row + delta;
        if (target < 0 || target >= m_list->count() || m_list->item(target)->isSelected()) {
            continue;
        }
        QListWidgetItem *item = m_list->takeItem(row);
        m_list->insertItem(target, item);
        item->setSelected(true);
    }
}

void PdfPagesDialog::removeSelected()
{
    for (auto *item : m_list->selectedItems()) {
        delete m_list->takeItem(m_list->row(item));
    }
    m_status->setText(QStringLiteral("%1 página(s) en la versión reordenada. El PDF no cambia hasta que la guardes.").arg(m_list->count()));
}

void PdfPagesDialog::saveArranged()
{
    QStringList order;
    for (int row = 0; row < m_list->count(); ++row) {
        order << QString::number(m_list->item(row)->data(PageRole).toInt() + 1);
    }
    if (order.isEmpty()) {
        m_status->setText(QStringLiteral("No queda ninguna página."));
        return;
    }
    QStringList arguments = {QStringLiteral("pdf-arrange"), m_path, QStringLiteral("--order"), order.join(QLatin1Char(',')), QStringLiteral("--json")};
    if (!m_password.isEmpty()) arguments << QStringLiteral("--password") << m_password;
    m_status->setText(QStringLiteral("Guardando la versión reordenada…"));
    m_core->run(arguments, this, [this](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject reply = QJsonDocument::fromJson(out).object();
        m_status->setText(reply.value(QStringLiteral("message")).toString());
        if (reply.value(QStringLiteral("ok")).toBool()) {
            Q_EMIT extracted(reply.value(QStringLiteral("output")).toString());
        }
    });
}
