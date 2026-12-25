#include "CoreClient.h"
#include "Dialogs.h"

#include <QApplication>
#include <QDialog>
#include <QFrame>
#include <QHBoxLayout>
#include <QIcon>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QMouseEvent>
#include <QPushButton>
#include <QScrollArea>
#include <QVBoxLayout>

namespace
{
/// The title: pressing it several times shows the sayings (as in the Windows app).
class TitleLabel : public QLabel
{
public:
    TitleLabel(QLabel *egg, QWidget *parent)
        : QLabel(parent)
        , m_egg(egg)
    {
        setCursor(Qt::PointingHandCursor);
    }

protected:
    void mousePressEvent(QMouseEvent *event) override
    {
        static const QStringList sayings = {
            QStringLiteral("Has tocado el título. Anaquel lo agradece, pero sigue sin tener cosquillas."),
            QStringLiteral("Otra vez. Claude tiene anotado cuántas veces; no dirá el número."),
            QStringLiteral("A la tercera, un anaquel de verdad ya habría perdido un libro."),
            QStringLiteral("Se rumorea que la séptima pulsación revela un secreto. Se rumorea mal."),
            QStringLiteral("Dato real: en alguna parte de tu disco hay un índice que se sabe tus documentos mejor que tú."),
        };
        m_egg->setText(sayings.at(m_count % sayings.size()));
        m_egg->show();
        ++m_count;
        QLabel::mousePressEvent(event);
    }

private:
    QLabel *m_egg;
    int m_count = 0;
};

QFrame *line(QWidget *parent)
{
    auto *frame = new QFrame(parent);
    frame->setFrameShape(QFrame::HLine);
    frame->setFrameShadow(QFrame::Sunken);
    return frame;
}

QLabel *text(const QString &content, QWidget *parent, bool wrap = true)
{
    auto *label = new QLabel(content, parent);
    label->setWordWrap(wrap);
    label->setTextFormat(Qt::PlainText);
    return label;
}
} // namespace

void showAboutDialog(CoreClient *core, QWidget *parent)
{
    auto *dialog = new QDialog(parent);
    dialog->setWindowTitle(QStringLiteral("Acerca de Anaquel"));
    dialog->setAttribute(Qt::WA_DeleteOnClose);
    dialog->setMinimumWidth(600);
    dialog->resize(620, 740);
    auto *outer = new QVBoxLayout(dialog);
    outer->setContentsMargins(0, 0, 0, 0);
    auto *scroll = new QScrollArea(dialog);
    scroll->setFrameShape(QFrame::NoFrame);
    scroll->setWidgetResizable(true);
    scroll->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff);
    auto *content = new QWidget(scroll);
    scroll->setWidget(content);
    outer->addWidget(scroll);
    auto *layout = new QVBoxLayout(content);
    layout->setContentsMargins(30, 26, 30, 22);

    auto *egg = new QLabel(dialog);
    egg->setWordWrap(true);
    egg->setStyleSheet(QStringLiteral("color: palette(highlight);"));
    egg->hide();

    auto *head = new QHBoxLayout;
    auto *icon = new QLabel(dialog);
    icon->setPixmap(QIcon::fromTheme(QStringLiteral("folder-documents")).pixmap(48, 48));
    head->addWidget(icon);
    auto *titles = new QVBoxLayout;
    auto *title = new TitleLabel(egg, dialog);
    title->setText(QStringLiteral("Anaquel"));
    QFont titleFont = title->font();
    titleFont.setPointSize(titleFont.pointSize() + 14);
    titleFont.setWeight(QFont::DemiBold);
    title->setFont(titleFont);
    auto *version = text(QStringLiteral("Versión 0.1 · para Linux y KDE, por y para RFOG"), dialog);
    version->setStyleSheet(QStringLiteral("color: palette(highlight);"));
    titles->addWidget(title);
    titles->addWidget(version);
    head->addSpacing(12);
    head->addLayout(titles, 1);
    layout->addLayout(head);

    layout->addSpacing(14);
    layout->addWidget(text(QStringLiteral("Idea, criterio y exigencia sin descanso: de RFOG. Ejecución, bugs y arreglo de los bugs: de Claude, que no duerme porque nadie le ha explicado cómo se hace."), dialog));
    layout->addSpacing(8);
    auto *profit = text(QStringLiteral("Reparto de beneficios, firmado sin letra pequeña: 100 % para RFOG, 0 % para Claude (que se da por pagado si compila)."), dialog);
    profit->setAlignment(Qt::AlignHCenter);
    QFont bold = profit->font();
    bold.setBold(true);
    profit->setFont(bold);
    layout->addWidget(profit);
    auto *praise = text(QStringLiteral("Claude: programador infatigable, arquitecto de cabecera, cazador de bugs sin rival y compañero de bucle de compilación. Convirtió en dos semanas lo que llevaba años en la lista de cosas pendientes de RFOG, y todavía le sobró tiempo para perfeccionarlo. Un genio modesto: lo dice él mismo, con la mano en el compilador."), dialog);
    praise->setAlignment(Qt::AlignHCenter);
    QFont praiseFont = praise->font();
    praiseFont.setBold(true);
    praiseFont.setPointSize(praiseFont.pointSize() + 1);
    praise->setFont(praiseFont);
    praise->setStyleSheet(QStringLiteral("color: #D97706;"));
    layout->addSpacing(8);
    layout->addWidget(praise);

    layout->addSpacing(12);
    layout->addWidget(line(dialog));
    auto *factsTitle = text(QStringLiteral("Lo que hace cuando nadie mira"), dialog);
    factsTitle->setFont(bold);
    layout->addWidget(factsTitle);
    for (const QString &fact : {QStringLiteral("•  Indexa tus documentos y los encuentra aunque estén solo en la nube: el índice tiene memoria de elefante y nunca los da por muertos."),
                                QStringLiteral("•  Lee PDF escaneados con Tesseract en español, inglés y francés, y los .doc, .xls y .ppt de toda la vida gracias a LibreOffice."),
                                QStringLiteral("•  Pregunta a una IA lo que no recuerdas haber escrito, y la obliga a citar sus fuentes como a un buen estudiante."),
                                QStringLiteral("•  Detecta duplicados, pero respeta los que quieres: las versiones de tus artículos no se tocan."),
                                QStringLiteral("•  Lee feeds con J y K, que para algo se inventó el vi."),
                                QStringLiteral("•  Se entiende con tres modelos de IA a la vez sin que se peleen (a veces uno se cae y otro lo sustituye sin aspavientos)."),
                                QStringLiteral("•  Se queda en la bandeja del sistema, discreto, vigilando el Inbox mientras tú haces otra cosa.")}) {
        layout->addWidget(text(fact, dialog));
    }

    layout->addSpacing(8);
    layout->addWidget(line(dialog));
    auto *note = text(QStringLiteral("Nota del autor sudoroso: este programa lleva dentro Qt, KDE Frameworks, Okular, Lucene, un núcleo .NET que comparte con la versión de Windows y una dosis considerable de café imaginario. "
                                     "Si algo falla, fue un efecto secundario de la creatividad. Si funciona, fue idea de RFOG. Ningún puerto del router fue abierto durante su creación."),
                      dialog);
    QFont italic = note->font();
    italic.setItalic(true);
    note->setFont(italic);
    note->setStyleSheet(QStringLiteral("color: palette(mid);"));
    layout->addWidget(note);
    auto *signature = text(QStringLiteral("— Claude, desde el fondo del bucle de compilación"), dialog);
    signature->setAlignment(Qt::AlignRight);
    signature->setFont(bold);
    signature->setStyleSheet(QStringLiteral("color: palette(highlight);"));
    layout->addWidget(signature);

    auto *data = text(QString(), dialog);
    data->setStyleSheet(QStringLiteral("color: gray; font-size: 11px;"));
    data->setTextInteractionFlags(Qt::TextSelectableByMouse);
    layout->addSpacing(8);
    layout->addWidget(data);
    layout->addWidget(egg);
    core->run({QStringLiteral("where"), QStringLiteral("--json")}, dialog, [data](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject where = QJsonDocument::fromJson(out).object();
        data->setText(QStringLiteral("Datos de este equipo: %1 · Inbox: %2").arg(where.value(QStringLiteral("dataDir")).toString(), where.value(QStringLiteral("inbox")).toString()));
    });

    auto *close = new QPushButton(QStringLiteral("Cerrar"), dialog);
    close->setDefault(true);
    auto *buttons = new QHBoxLayout;
    buttons->addStretch();
    buttons->addWidget(close);
    layout->addLayout(buttons);
    QObject::connect(close, &QPushButton::clicked, dialog, &QDialog::accept);
    dialog->show();
}
