#include "Dialogs.h"
#include "CoreClient.h"

#include <QCheckBox>
#include <QClipboard>
#include <QApplication>
#include <QDesktopServices>
#include <QUrl>
#include <QComboBox>
#include <QDialogButtonBox>
#include <QFileDialog>
#include <QFormLayout>
#include <QHBoxLayout>
#include <QHeaderView>
#include <QInputDialog>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QLineEdit>
#include <QListWidget>
#include <QMessageBox>
#include <QProcess>
#include <QPlainTextEdit>
#include <QFontDatabase>
#include <QPushButton>
#include <QSpinBox>
#include <QTableWidget>
#include <QTabWidget>
#include <QVBoxLayout>

// The tabs of the Settings window that edit machine.json, the rules and the offline folders. Everything goes through «anaquel-core», like the rest of the shell.
namespace
{
QString lastLineOf(const QByteArray &text)
{
    const QStringList lines = QString::fromUtf8(text).trimmed().split(QLatin1Char('\n'));
    return lines.isEmpty() ? QString() : lines.last().trimmed();
}

QJsonObject jsonOf(const QByteArray &out)
{
    return QJsonDocument::fromJson(out).object();
}

QPushButton *button(const QString &text, const QString &icon, QWidget *parent)
{
    auto *b = new QPushButton(QIcon::fromTheme(icon), text, parent);
    return b;
}

// ---- rule editor ----
class RuleDialog : public QDialog
{
public:
    explicit RuleDialog(QWidget *parent)
        : QDialog(parent)
    {
        setWindowTitle(QStringLiteral("Nueva regla"));
        resize(520, 0);
        auto *form = new QFormLayout(this);
        name = new QLineEdit(this);
        ext = new QLineEdit(this);
        ext->setPlaceholderText(QStringLiteral("pdf, epub (vacío = cualquiera)"));
        nameContains = new QLineEdit(this);
        nameContains->setPlaceholderText(QStringLiteral("factura, recibo (cualquiera de ellas)"));
        regex = new QLineEdit(this);
        content = new QLineEdit(this);
        content->setPlaceholderText(QStringLiteral("palabras que debe contener el texto"));
        minKb = new QSpinBox(this);
        minKb->setRange(0, 100000000);
        minKb->setSuffix(QStringLiteral(" KB (0 = sin mínimo)"));
        maxKb = new QSpinBox(this);
        maxKb->setRange(0, 100000000);
        maxKb->setSuffix(QStringLiteral(" KB (0 = sin máximo)"));
        olderDays = new QSpinBox(this);
        olderDays->setRange(0, 36500);
        olderDays->setSuffix(QStringLiteral(" días (0 = da igual)"));
        action = new QComboBox(this);
        action->addItem(QStringLiteral("Mover a…"), QStringLiteral("Move"));
        action->addItem(QStringLiteral("Copiar a…"), QStringLiteral("Copy"));
        action->addItem(QStringLiteral("Renombrar como…"), QStringLiteral("Rename"));
        target = new QLineEdit(this);
        target->setPlaceholderText(QStringLiteral("{Nube}/Facturas/{yyyy}   ·   {yyyy}-{MM}-{dd} {name}.{ext}"));
        auto *browse = button(QStringLiteral("Carpeta…"), QStringLiteral("folder-open"), this);
        auto *targetRow = new QHBoxLayout;
        targetRow->addWidget(target, 1);
        targetRow->addWidget(browse);
        auto_ = new QCheckBox(QStringLiteral("Aplicarla sola a lo que llegue al Inbox"), this);
        stop = new QCheckBox(QStringLiteral("Regla final (las siguientes ya no ven el fichero)"), this);
        stop->setChecked(true);
        form->addRow(QStringLiteral("Nombre"), name);
        form->addRow(QStringLiteral("Tipos"), ext);
        form->addRow(QStringLiteral("El nombre contiene"), nameContains);
        form->addRow(QStringLiteral("Expresión regular"), regex);
        form->addRow(QStringLiteral("El texto contiene"), content);
        form->addRow(QStringLiteral("Tamaño mínimo"), minKb);
        form->addRow(QStringLiteral("Tamaño máximo"), maxKb);
        form->addRow(QStringLiteral("Creado hace más de"), olderDays);
        form->addRow(QStringLiteral("Acción"), action);
        form->addRow(QStringLiteral("Destino / patrón"), targetRow);
        form->addRow(auto_);
        form->addRow(stop);
        form->addRow(new QLabel(QStringLiteral("Marcadores: {yyyy} {yy} {MM} {dd} (fecha de creación), {name}, {ext}, {parent} y {Alias}/…"), this));
        auto *buttons = new QDialogButtonBox(QDialogButtonBox::Ok | QDialogButtonBox::Cancel, this);
        form->addRow(buttons);
        connect(buttons, &QDialogButtonBox::accepted, this, &QDialog::accept);
        connect(buttons, &QDialogButtonBox::rejected, this, &QDialog::reject);
        connect(browse, &QPushButton::clicked, this, [this] {
            const QString dir = QFileDialog::getExistingDirectory(this, QStringLiteral("Carpeta de destino"));
            if (!dir.isEmpty()) {
                target->setText(dir);
            }
        });
    }

    QStringList arguments() const
    {
        QStringList a = {QStringLiteral("rules"), QStringLiteral("add"), name->text().trimmed()};
        auto optional = [&a](const char *flag, const QString &value) {
            if (!value.trimmed().isEmpty()) {
                a << QString::fromLatin1(flag) << value.trimmed();
            }
        };
        optional("--ext", ext->text());
        optional("--name-contains", nameContains->text());
        optional("--regex", regex->text());
        optional("--content", content->text());
        if (minKb->value() > 0) a << QStringLiteral("--min-kb") << QString::number(minKb->value());
        if (maxKb->value() > 0) a << QStringLiteral("--max-kb") << QString::number(maxKb->value());
        if (olderDays->value() > 0) a << QStringLiteral("--older-days") << QString::number(olderDays->value());
        const QString kind = action->currentData().toString();
        a << QStringLiteral("--action") << kind;
        a << (kind == QLatin1String("Rename") ? QStringLiteral("--rename") : QStringLiteral("--dest")) << target->text().trimmed();
        if (auto_->isChecked()) a << QStringLiteral("--auto");
        if (!stop->isChecked()) a << QStringLiteral("--no-stop");
        return a;
    }

private:
    QLineEdit *name, *ext, *nameContains, *regex, *content, *target;
    QSpinBox *minKb, *maxKb, *olderDays;
    QComboBox *action;
    QCheckBox *auto_, *stop;
};
} // namespace

void addSettingsTabs(QTabWidget *tabs, CoreClient *core, QWidget *owner)
{
    // ================= Reglas =================
    auto *rules = new QWidget(owner);
    auto *rulesLayout = new QVBoxLayout(rules);
    rulesLayout->addWidget(new QLabel(QStringLiteral("Las reglas se prueban en orden sobre lo que ejecutas con «Ejecutar reglas» y, las marcadas «al llegar», sobre lo que entra en el Inbox (necesita el servicio del monitor)."), rules));
    static_cast<QLabel *>(rulesLayout->itemAt(0)->widget())->setWordWrap(true);
    auto *ruleTable = new QTableWidget(0, 4, rules);
    ruleTable->setHorizontalHeaderLabels({QStringLiteral("Nombre"), QStringLiteral("Activa"), QStringLiteral("Al llegar"), QStringLiteral("Qué hace")});
    ruleTable->horizontalHeader()->setStretchLastSection(true);
    ruleTable->setSelectionBehavior(QAbstractItemView::SelectRows);
    ruleTable->setSelectionMode(QAbstractItemView::SingleSelection);
    ruleTable->setEditTriggers(QAbstractItemView::NoEditTriggers);
    rulesLayout->addWidget(ruleTable, 1);
    auto *ruleStatus = new QLabel(rules);
    ruleStatus->setWordWrap(true);
    auto *ruleButtons = new QHBoxLayout;
    auto *ruleAdd = button(QStringLiteral("Nueva…"), QStringLiteral("list-add"), rules);
    auto *ruleToggle = button(QStringLiteral("Activar / desactivar"), QStringLiteral("dialog-ok-apply"), rules);
    auto *ruleRemove = button(QStringLiteral("Quitar"), QStringLiteral("list-remove"), rules);
    ruleButtons->addWidget(ruleAdd);
    ruleButtons->addWidget(ruleToggle);
    ruleButtons->addWidget(ruleRemove);
    ruleButtons->addStretch();
    rulesLayout->addLayout(ruleButtons);
    rulesLayout->addWidget(ruleStatus);
    tabs->addTab(rules, QStringLiteral("Reglas"));

    auto loadRules = [=] {
        core->run({QStringLiteral("rules"), QStringLiteral("list"), QStringLiteral("--json")}, owner, [=](int, const QByteArray &out, const QByteArray &) {
            const QJsonObject root = jsonOf(out);
            const QJsonArray items = root.value(QStringLiteral("rules")).toArray();
            ruleTable->setRowCount(items.size());
            for (int i = 0; i < items.size(); ++i) {
                const QJsonObject r = items.at(i).toObject();
                ruleTable->setItem(i, 0, new QTableWidgetItem(r.value(QStringLiteral("name")).toString()));
                ruleTable->setItem(i, 1, new QTableWidgetItem(r.value(QStringLiteral("enabled")).toBool() ? QStringLiteral("sí") : QStringLiteral("no")));
                ruleTable->setItem(i, 2, new QTableWidgetItem(r.value(QStringLiteral("auto")).toBool() ? QStringLiteral("sí") : QString()));
                QString text = r.value(QStringLiteral("description")).toString();
                if (!r.value(QStringLiteral("problem")).isNull() && !r.value(QStringLiteral("problem")).toString().isEmpty()) {
                    text += QStringLiteral("   ⚠ ") + r.value(QStringLiteral("problem")).toString();
                }
                ruleTable->setItem(i, 3, new QTableWidgetItem(text));
            }
            ruleTable->resizeColumnToContents(0);
            ruleAdd->setEnabled(!root.value(QStringLiteral("readOnly")).toBool());
            ruleStatus->setText(root.value(QStringLiteral("readOnly")).toBool() ? QStringLiteral("Las reglas vienen de la configuración compartida: aquí solo se ven.") : QString());
        });
    };
    auto selectedRule = [=]() -> QString {
        const int row = ruleTable->currentRow();
        return row < 0 ? QString() : ruleTable->item(row, 0)->text();
    };
    QObject::connect(ruleAdd, &QPushButton::clicked, owner, [=] {
        RuleDialog dialog(owner);
        while (dialog.exec() == QDialog::Accepted) {
            QProcess process;
            process.start(core->program(), dialog.arguments());
            process.waitForFinished(15000);
            if (process.exitCode() == 0) {
                loadRules();
                return;
            }
            QMessageBox::warning(owner, QStringLiteral("Regla"), lastLineOf(process.readAllStandardError()));
        }
    });
    QObject::connect(ruleToggle, &QPushButton::clicked, owner, [=] {
        const int row = ruleTable->currentRow();
        if (row < 0) return;
        const bool enabled = ruleTable->item(row, 1)->text() == QLatin1String("sí");
        core->run({QStringLiteral("rules"), enabled ? QStringLiteral("disable") : QStringLiteral("enable"), selectedRule()}, owner, [=](int, const QByteArray &, const QByteArray &) { loadRules(); });
    });
    QObject::connect(ruleRemove, &QPushButton::clicked, owner, [=] {
        const QString name = selectedRule();
        if (name.isEmpty() || QMessageBox::question(owner, QStringLiteral("Quitar regla"), QStringLiteral("¿Quitar la regla «%1»?").arg(name)) != QMessageBox::Yes) return;
        core->run({QStringLiteral("rules"), QStringLiteral("remove"), name}, owner, [=](int, const QByteArray &, const QByteArray &) { loadRules(); });
    });
    loadRules();

    // ================= Carpetas en local (offline) =================
    auto *offline = new QWidget(owner);
    auto *offlineLayout = new QVBoxLayout(offline);
    auto *offlineInfo = new QLabel(offline);
    offlineInfo->setWordWrap(true);
    offlineLayout->addWidget(offlineInfo);
    auto *offlineTable = new QTableWidget(0, 3, offline);
    offlineTable->setHorizontalHeaderLabels({QStringLiteral("Carpeta del remoto"), QStringLiteral("Copia local"), QStringLiteral("Última sincronización")});
    offlineTable->horizontalHeader()->setStretchLastSection(true);
    offlineTable->setSelectionBehavior(QAbstractItemView::SelectRows);
    offlineTable->setEditTriggers(QAbstractItemView::NoEditTriggers);
    offlineLayout->addWidget(offlineTable, 1);
    auto *offlineStatus = new QLabel(offline);
    offlineStatus->setWordWrap(true);
    auto *offlineButtons = new QHBoxLayout;
    auto *offlineAdd = button(QStringLiteral("Añadir carpeta…"), QStringLiteral("list-add"), offline);
    auto *offlineRemove = button(QStringLiteral("Quitar"), QStringLiteral("list-remove"), offline);
    auto *offlineSync = button(QStringLiteral("Sincronizar ahora"), QStringLiteral("view-refresh"), offline);
    offlineButtons->addWidget(offlineAdd);
    offlineButtons->addWidget(offlineRemove);
    offlineButtons->addWidget(offlineSync);
    offlineButtons->addStretch();
    offlineLayout->addLayout(offlineButtons);
    offlineLayout->addWidget(offlineStatus);
    tabs->addTab(offline, QStringLiteral("Carpetas en local"));

    auto loadOffline = [=] {
        core->run({QStringLiteral("offline"), QStringLiteral("status"), QStringLiteral("--json")}, owner, [=](int, const QByteArray &out, const QByteArray &) {
            const QJsonObject root = jsonOf(out);
            offlineInfo->setText(QStringLiteral("Carpetas del remoto «%1» que se mantienen sincronizadas en %2 (cada %3 min, con el temporizador de usuario). La primera sincronización de cada una pide confirmación.")
                                     .arg(root.value(QStringLiteral("remote")).toString(), root.value(QStringLiteral("root")).toString()).arg(root.value(QStringLiteral("interval")).toInt()));
            const QJsonArray folders = root.value(QStringLiteral("folders")).toArray();
            offlineTable->setRowCount(folders.size());
            for (int i = 0; i < folders.size(); ++i) {
                const QJsonObject f = folders.at(i).toObject();
                offlineTable->setItem(i, 0, new QTableWidgetItem(f.value(QStringLiteral("folder")).toString()));
                offlineTable->setItem(i, 1, new QTableWidgetItem(f.value(QStringLiteral("local")).toString()));
                offlineTable->setItem(i, 2, new QTableWidgetItem(f.value(QStringLiteral("synced")).toBool() ? f.value(QStringLiteral("last")).toString() + QStringLiteral(" — ") + f.value(QStringLiteral("result")).toString() : QStringLiteral("sin sincronizar todavía")));
            }
            offlineTable->resizeColumnToContents(0);
            offlineTable->resizeColumnToContents(1);
        });
    };
    QObject::connect(offlineAdd, &QPushButton::clicked, owner, [=] {
        bool ok = false;
        const QString folder = QInputDialog::getText(owner, QStringLiteral("Añadir carpeta"), QStringLiteral("Ruta dentro del remoto (p. ej. Documentos o Drive/Trabajos):"), QLineEdit::Normal, QString(), &ok).trimmed();
        if (!ok || folder.isEmpty()) return;
        offlineStatus->setText(QStringLiteral("Comprobando la carpeta…"));
        core->run({QStringLiteral("offline"), QStringLiteral("add"), folder}, owner, [=](int code, const QByteArray &out, const QByteArray &err) {
            offlineStatus->setText(code == 0 ? lastLineOf(out) : lastLineOf(err));
            loadOffline();
        });
    });
    QObject::connect(offlineRemove, &QPushButton::clicked, owner, [=] {
        const int row = offlineTable->currentRow();
        if (row < 0) return;
        const QString folder = offlineTable->item(row, 0)->text();
        if (QMessageBox::question(owner, QStringLiteral("Quitar"), QStringLiteral("¿Dejar de mantener «%1» en local? La copia local no se borra.").arg(folder)) != QMessageBox::Yes) return;
        core->run({QStringLiteral("offline"), QStringLiteral("remove"), folder}, owner, [=](int, const QByteArray &, const QByteArray &) { loadOffline(); });
    });
    QObject::connect(offlineSync, &QPushButton::clicked, owner, [=] {
        const int row = offlineTable->currentRow();
        QStringList arguments = {QStringLiteral("offline"), QStringLiteral("sync")};
        if (row >= 0) arguments << offlineTable->item(row, 0)->text();
        offlineStatus->setText(QStringLiteral("Sincronizando… (puede tardar; la ventana sigue usable)"));
        core->run(arguments, owner, [=](int code, const QByteArray &out, const QByteArray &err) {
            const QString all = QString::fromUtf8(out + err);
            if (code != 0 && all.contains(QLatin1String("--yes"))) {
                if (QMessageBox::question(owner, QStringLiteral("Primera sincronización"), all.trimmed() + QStringLiteral("\n\n¿Continuar? Une el remoto y la copia local sin borrar nada.")) == QMessageBox::Yes) {
                    QStringList again = arguments;
                    again << QStringLiteral("--yes");
                    offlineStatus->setText(QStringLiteral("Sincronizando por primera vez…"));
                    core->run(again, owner, [=](int c2, const QByteArray &o2, const QByteArray &e2) {
                        offlineStatus->setText(c2 == 0 ? QStringLiteral("Sincronizado.") : lastLineOf(e2.isEmpty() ? o2 : e2));
                        loadOffline();
                    });
                } else {
                    offlineStatus->clear();
                }
                return;
            }
            offlineStatus->setText(code == 0 ? QStringLiteral("Sincronizado.") : lastLineOf(err.isEmpty() ? out : err));
            loadOffline();
        });
    });
    loadOffline();

    // ================= Web =================
    auto *web = new QWidget(owner);
    auto *webLayout = new QVBoxLayout(web);
    auto *webInfo = new QLabel(QStringLiteral("Interfaz web de solo lectura para buscar desde el móvil. HTTP sin cifrar: úsala en tu red local o por VPN, nunca abierta a internet."), web);
    webInfo->setWordWrap(true);
    webLayout->addWidget(webInfo);
    auto *webForm = new QFormLayout;
    auto *webEnabled = new QCheckBox(QStringLiteral("Activar la interfaz web (servicio de usuario anaquel-web)"), web);
    auto *webLan = new QComboBox(web);
    webLan->addItem(QStringLiteral("Mi red local"), true);
    webLan->addItem(QStringLiteral("Solo este equipo"), false);
    auto *webPort = new QSpinBox(web);
    webPort->setRange(1024, 65535);
    auto *webDownloads = new QCheckBox(QStringLiteral("Permitir descargar los ficheros"), web);
    auto *webUploads = new QCheckBox(QStringLiteral("Permitir enviar ficheros y notas al Inbox (móvil, extensión del navegador)"), web);
    auto *webInbox = new QCheckBox(QStringLiteral("Permitir ordenar el Inbox desde la web (mover, renombrar, a la papelera) con la contraseña"), web);
    auto *webTokenButton = button(QStringLiteral("Crear clave de subida…"), QStringLiteral("password-show-on"), web);
    webTokenButton->setToolTip(QStringLiteral("Para atajos y la extensión, que no pueden iniciar sesión: «Authorization: Bearer CLAVE». Se muestra una sola vez"));
    auto *webPublished = new QListWidget(web);
    webPublished->setToolTip(QStringLiteral("Solo los índices marcados se pueden buscar desde la web"));
    auto *webPassword = new QLabel(web);
    auto *webPasswordButton = button(QStringLiteral("Cambiar contraseña…"), QStringLiteral("dialog-password"), web);
    auto *passwordRow = new QHBoxLayout;
    passwordRow->addWidget(webPassword, 1);
    passwordRow->addWidget(webPasswordButton);
    webForm->addRow(webEnabled);
    webForm->addRow(QStringLiteral("Alcance"), webLan);
    webForm->addRow(QStringLiteral("Puerto"), webPort);
    webForm->addRow(webDownloads);
    webForm->addRow(webUploads);
    webForm->addRow(webInbox);
    webForm->addRow(QString(), webTokenButton);
    webForm->addRow(QStringLiteral("Índices publicados"), webPublished);
    webForm->addRow(QStringLiteral("Contraseña"), passwordRow);
    webLayout->addLayout(webForm);
    auto *webStatus = new QLabel(web);
    webStatus->setWordWrap(true);
    auto *webSave = button(QStringLiteral("Guardar y aplicar"), QStringLiteral("document-save"), web);
    auto *webButtons = new QHBoxLayout;
    webButtons->addStretch();
    webButtons->addWidget(webSave);
    webLayout->addLayout(webButtons);
    webLayout->addWidget(webStatus);
    webLayout->addStretch();
    tabs->addTab(web, QStringLiteral("Web"));

    // ================= General (Inbox, alias, límites) =================
    auto *general = new QWidget(owner);
    auto *generalLayout = new QVBoxLayout(general);
    auto *generalForm = new QFormLayout;
    auto *inbox = new QLineEdit(general);
    auto *inboxBrowse = button(QStringLiteral("Cambiar…"), QStringLiteral("folder-open"), general);
    auto *inboxDefault = button(QStringLiteral("Por defecto"), QStringLiteral("edit-undo"), general);
    auto *inboxRow = new QHBoxLayout;
    inbox->setReadOnly(true);
    inboxRow->addWidget(inbox, 1);
    inboxRow->addWidget(inboxBrowse);
    inboxRow->addWidget(inboxDefault);
    auto *shared = new QLineEdit(general);
    shared->setPlaceholderText(QStringLiteral("vacío = sin configuración compartida con Windows"));
    auto *sharedBrowse = button(QStringLiteral("Elegir…"), QStringLiteral("folder-open"), general);
    auto *sharedRow = new QHBoxLayout;
    sharedRow->addWidget(shared, 1);
    sharedRow->addWidget(sharedBrowse);
    auto *namesFirst = new QCheckBox(QStringLiteral("Indexar primero los nombres y luego el contenido (bases enormes o en la nube)"), general);
    generalForm->addRow(QStringLiteral("Inbox"), inboxRow);
    generalForm->addRow(QStringLiteral("Carpeta compartida"), sharedRow);
    generalForm->addRow(namesFirst);
    generalLayout->addLayout(generalForm);

    generalLayout->addWidget(new QLabel(QStringLiteral("Alias de este equipo (la misma ruta lógica {Alias}/… vale en todos los equipos):"), general));
    auto *aliasTable = new QTableWidget(0, 2, general);
    aliasTable->setHorizontalHeaderLabels({QStringLiteral("Alias"), QStringLiteral("Carpeta en este equipo")});
    aliasTable->horizontalHeader()->setStretchLastSection(true);
    aliasTable->setEditTriggers(QAbstractItemView::NoEditTriggers);
    aliasTable->setSelectionBehavior(QAbstractItemView::SelectRows);
    aliasTable->setMaximumHeight(110);
    generalLayout->addWidget(aliasTable);
    auto *aliasButtons = new QHBoxLayout;
    auto *aliasAdd = button(QStringLiteral("Añadir / cambiar…"), QStringLiteral("list-add"), general);
    auto *aliasRemove = button(QStringLiteral("Quitar"), QStringLiteral("list-remove"), general);
    aliasButtons->addWidget(aliasAdd);
    aliasButtons->addWidget(aliasRemove);
    aliasButtons->addStretch();
    generalLayout->addLayout(aliasButtons);

    generalLayout->addWidget(new QLabel(QStringLiteral("Límites de lectura al indexar y previsualizar (0 = sin límite):"), general));
    auto *limitsForm = new QFormLayout;
    struct Limit { const char *key; const char *label; const char *suffix; };
    static const Limit limitList[] = {
        {"textMb", "Texto, HTML y RTF", " MB"}, {"xmlPartMb", "Parte XML de Office", " MB"}, {"epubChapterMb", "Capítulo de EPUB", " MB"},
        {"zipEntryMb", "Entrada de un ZIP", " MB"}, {"zipTotalMb", "Total leído de un ZIP", " MB"}, {"zipCharsM", "Texto de un ZIP", " M car."},
        {"highlightCharsM", "Fragmentos de resultados", " M car."}, {"previewCharsM", "Vista previa", " M car."},
    };
    auto *limitSpins = new QMap<QString, QSpinBox *>;
    for (const Limit &l : limitList) {
        auto *spin = new QSpinBox(general);
        spin->setRange(0, 1000000);
        spin->setSuffix(QString::fromUtf8(l.suffix));
        limitsForm->addRow(QString::fromUtf8(l.label), spin);
        limitSpins->insert(QString::fromLatin1(l.key), spin);
    }
    auto *extraExt = new QLineEdit(general);
    extraExt->setPlaceholderText(QStringLiteral("extensiones extra tratadas como texto: ini, conf, tex"));
    limitsForm->addRow(QStringLiteral("Más tipos de texto"), extraExt);
    generalLayout->addLayout(limitsForm);
    auto *generalStatus = new QLabel(general);
    generalStatus->setWordWrap(true);
    auto *limitsSave = button(QStringLiteral("Guardar límites y opciones"), QStringLiteral("document-save"), general);
    auto *generalButtons = new QHBoxLayout;
    generalButtons->addStretch();
    generalButtons->addWidget(limitsSave);
    generalLayout->addLayout(generalButtons);
    generalLayout->addWidget(generalStatus);
    generalLayout->addStretch();
    tabs->addTab(general, QStringLiteral("General"));

    // The values of «settings show» fill the Web and General tabs
    auto loadSettings = [=] {
        core->run({QStringLiteral("settings"), QStringLiteral("show"), QStringLiteral("--json")}, owner, [=](int, const QByteArray &out, const QByteArray &) {
            const QJsonObject s = jsonOf(out);
            const QJsonObject w = s.value(QStringLiteral("web")).toObject();
            webEnabled->setChecked(w.value(QStringLiteral("enabled")).toBool());
            webLan->setCurrentIndex(w.value(QStringLiteral("lan")).toBool() ? 0 : 1);
            webPort->setValue(w.value(QStringLiteral("port")).toInt(8787));
            webDownloads->setChecked(w.value(QStringLiteral("downloads")).toBool());
            webUploads->setChecked(w.value(QStringLiteral("uploads")).toBool());
            webInbox->setChecked(w.value(QStringLiteral("inbox")).toBool());
            webTokenButton->setText(w.value(QStringLiteral("hasToken")).toBool() ? QStringLiteral("Crear otra clave de subida…") : QStringLiteral("Crear clave de subida…"));
            QStringList published;
            for (const QJsonValue &v : w.value(QStringLiteral("published")).toArray()) published << v.toString();
            webPublished->clear();
            for (const QJsonValue &v : s.value(QStringLiteral("indexes")).toArray()) {
                auto *item = new QListWidgetItem(v.toString(), webPublished);
                item->setFlags(item->flags() | Qt::ItemIsUserCheckable);
                item->setCheckState(published.contains(v.toString()) ? Qt::Checked : Qt::Unchecked);
            }
            webPassword->setText(w.value(QStringLiteral("hasPassword")).toBool() ? QStringLiteral("Hay una contraseña guardada.") : QStringLiteral("⚠ Sin contraseña: nadie podrá entrar."));

            inbox->setText(s.value(QStringLiteral("inbox")).toString());
            inboxDefault->setEnabled(s.value(QStringLiteral("inboxCustom")).toBool());
            shared->setText(s.value(QStringLiteral("sharedFolder")).toString());
            namesFirst->setChecked(s.value(QStringLiteral("namesFirst")).toBool());
            const QJsonObject aliases = s.value(QStringLiteral("aliases")).toObject();
            aliasTable->setRowCount(0);
            for (auto it = aliases.begin(); it != aliases.end(); ++it) {
                const int row = aliasTable->rowCount();
                aliasTable->insertRow(row);
                aliasTable->setItem(row, 0, new QTableWidgetItem(it.key()));
                aliasTable->setItem(row, 1, new QTableWidgetItem(it.value().toString()));
            }
            const QJsonObject limits = s.value(QStringLiteral("limits")).toObject();
            for (auto it = limitSpins->begin(); it != limitSpins->end(); ++it) {
                it.value()->setValue(limits.value(it.key()).toInt());
            }
            QStringList extras;
            for (const QJsonValue &v : s.value(QStringLiteral("extraTextExtensions")).toArray()) extras << v.toString();
            extraExt->setText(extras.join(QStringLiteral(", ")));
        });
    };
    loadSettings();

    // Runs «settings set …» commands one after another and reports the first failure
    auto setAll = [=](const QList<QStringList> &commands, QLabel *status, std::function<void()> done) {
        auto *queue = new QList<QStringList>(commands);
        auto step = std::make_shared<std::function<void()>>();
        *step = [=] {
            if (queue->isEmpty()) {
                delete queue;
                status->setText(QStringLiteral("Guardado."));
                if (done) done();
                return;
            }
            const QStringList next = queue->takeFirst();
            core->run(next, owner, [=](int code, const QByteArray &, const QByteArray &err) {
                if (code != 0) {
                    delete queue;
                    status->setText(lastLineOf(err));
                    return;
                }
                (*step)();
            });
        };
        (*step)();
    };

    QObject::connect(webSave, &QPushButton::clicked, owner, [=] {
        QStringList names;
        for (int i = 0; i < webPublished->count(); ++i) {
            if (webPublished->item(i)->checkState() == Qt::Checked) names << webPublished->item(i)->text();
        }
        const auto set = [](const QString &key, const QString &value) { return QStringList{QStringLiteral("settings"), QStringLiteral("set"), key, value}; };
        const bool enabled = webEnabled->isChecked();
        setAll({set(QStringLiteral("web.enabled"), enabled ? QStringLiteral("on") : QStringLiteral("off")),
                set(QStringLiteral("web.lan"), webLan->currentData().toBool() ? QStringLiteral("on") : QStringLiteral("off")),
                set(QStringLiteral("web.port"), QString::number(webPort->value())),
                set(QStringLiteral("web.downloads"), webDownloads->isChecked() ? QStringLiteral("on") : QStringLiteral("off")),
                set(QStringLiteral("web.uploads"), webUploads->isChecked() ? QStringLiteral("on") : QStringLiteral("off")),
                set(QStringLiteral("web.inbox"), webInbox->isChecked() ? QStringLiteral("on") : QStringLiteral("off")),
                set(QStringLiteral("web.publish"), names.join(QLatin1Char(',')))},
               webStatus, [=] {
                   // Applied through the user service: enable and (re)start it, or stop it
                   auto *systemctl = new QProcess(owner);
                   systemctl->start(QStringLiteral("systemctl"), enabled ? QStringList{QStringLiteral("--user"), QStringLiteral("enable"), QStringLiteral("--now"), QStringLiteral("anaquel-web.service")}
                                                                          : QStringList{QStringLiteral("--user"), QStringLiteral("disable"), QStringLiteral("--now"), QStringLiteral("anaquel-web.service")});
                   QObject::connect(systemctl, &QProcess::finished, owner, [=](int code) {
                       if (code == 0 && enabled) {
                           auto *restart = new QProcess(owner);
                           restart->start(QStringLiteral("systemctl"), {QStringLiteral("--user"), QStringLiteral("restart"), QStringLiteral("anaquel-web.service")});
                           QObject::connect(restart, &QProcess::finished, restart, &QObject::deleteLater);
                       }
                       webStatus->setText(code == 0 ? (enabled ? QStringLiteral("Guardado; el servicio web está en marcha.") : QStringLiteral("Guardado; el servicio web está parado."))
                                                    : QStringLiteral("Guardado, pero no se pudo cambiar el servicio anaquel-web (¿está instalado?)."));
                       systemctl->deleteLater();
                   });
               });
    });
    QObject::connect(webTokenButton, &QPushButton::clicked, owner, [=] {
        if (QMessageBox::question(owner, QStringLiteral("Clave de subida"), QStringLiteral("Se creará una clave nueva (la anterior dejará de valer) y se mostrará una sola vez. ¿Seguir?")) != QMessageBox::Yes) return;
        core->run({QStringLiteral("web-token")}, owner, [=](int code, const QByteArray &out, const QByteArray &err) {
            if (code != 0) {
                webStatus->setText(lastLineOf(err));
                return;
            }
            const QString token = QString::fromUtf8(out).trimmed().section(QLatin1Char('\n'), -1);
            QApplication::clipboard()->setText(token);
            QMessageBox::information(owner, QStringLiteral("Clave de subida"), QStringLiteral("Esta es la clave (ya está en el portapapeles; no se vuelve a mostrar):\n\n%1").arg(token));
            loadSettings();
        });
    });
    QObject::connect(webPasswordButton, &QPushButton::clicked, owner, [=] {
        bool ok = false;
        const QString password = QInputDialog::getText(owner, QStringLiteral("Contraseña de la web"), QStringLiteral("Contraseña nueva (mínimo 10 caracteres):"), QLineEdit::Password, QString(), &ok);
        if (!ok) return;
        QProcess process;
        process.start(core->program(), {QStringLiteral("web-password")});
        process.write(password.toUtf8() + "\n");
        process.closeWriteChannel();
        process.waitForFinished(15000);
        webStatus->setText(process.exitCode() == 0 ? QStringLiteral("Contraseña guardada (solo su hash). Reinicia el servicio para que la use.") : lastLineOf(process.readAllStandardError()));
        loadSettings();
    });

    QObject::connect(inboxBrowse, &QPushButton::clicked, owner, [=] {
        const QString dir = QFileDialog::getExistingDirectory(owner, QStringLiteral("Nueva carpeta del Inbox"), inbox->text());
        if (dir.isEmpty()) return;
        const auto answer = QMessageBox::question(owner, QStringLiteral("Cambiar el Inbox"), QStringLiteral("¿Mover también lo que hay en el Inbox actual a «%1»?").arg(dir), QMessageBox::Yes | QMessageBox::No | QMessageBox::Cancel);
        if (answer == QMessageBox::Cancel) return;
        QStringList command = {QStringLiteral("settings"), QStringLiteral("set"), QStringLiteral("inbox"), dir};
        if (answer == QMessageBox::Yes) command << QStringLiteral("--move-content");
        core->run(command, owner, [=](int code, const QByteArray &, const QByteArray &err) {
            generalStatus->setText(code == 0 ? QStringLiteral("Inbox cambiado. Reinicia Anaquel y el monitor para que lo usen.") : lastLineOf(err));
            loadSettings();
        });
    });
    QObject::connect(inboxDefault, &QPushButton::clicked, owner, [=] {
        const auto answer = QMessageBox::question(owner, QStringLiteral("Inbox por defecto"), QStringLiteral("¿Volver a ~/.anaquel/Inbox y mover allí lo que hay ahora?"), QMessageBox::Yes | QMessageBox::No | QMessageBox::Cancel);
        if (answer == QMessageBox::Cancel) return;
        QStringList command = {QStringLiteral("settings"), QStringLiteral("set"), QStringLiteral("inbox")};
        if (answer == QMessageBox::Yes) command << QStringLiteral("--move-content");
        core->run(command, owner, [=](int code, const QByteArray &, const QByteArray &err) {
            generalStatus->setText(code == 0 ? QStringLiteral("Inbox restaurado. Reinicia Anaquel y el monitor.") : lastLineOf(err));
            loadSettings();
        });
    });
    QObject::connect(sharedBrowse, &QPushButton::clicked, owner, [=] {
        const QString dir = QFileDialog::getExistingDirectory(owner, QStringLiteral("Carpeta de la configuración compartida"), shared->text());
        if (!dir.isEmpty()) shared->setText(dir);
    });
    QObject::connect(aliasAdd, &QPushButton::clicked, owner, [=] {
        bool ok = false;
        const QString name = QInputDialog::getText(owner, QStringLiteral("Alias"), QStringLiteral("Nombre del alias (p. ej. Nube):"), QLineEdit::Normal, QString(), &ok).trimmed();
        if (!ok || name.isEmpty()) return;
        const QString dir = QFileDialog::getExistingDirectory(owner, QStringLiteral("Carpeta de «%1» en este equipo").arg(name));
        if (dir.isEmpty()) return;
        core->run({QStringLiteral("settings"), QStringLiteral("set"), QStringLiteral("alias.") + name, dir}, owner, [=](int code, const QByteArray &, const QByteArray &err) {
            generalStatus->setText(code == 0 ? QStringLiteral("Alias guardado.") : lastLineOf(err));
            loadSettings();
        });
    });
    QObject::connect(aliasRemove, &QPushButton::clicked, owner, [=] {
        const int row = aliasTable->currentRow();
        if (row < 0) return;
        core->run({QStringLiteral("settings"), QStringLiteral("set"), QStringLiteral("alias.") + aliasTable->item(row, 0)->text()}, owner, [=](int, const QByteArray &, const QByteArray &) { loadSettings(); });
    });
    QObject::connect(limitsSave, &QPushButton::clicked, owner, [=] {
        QList<QStringList> commands;
        commands.append({QStringLiteral("settings"), QStringLiteral("set"), QStringLiteral("shared"), shared->text().trimmed()});
        commands.append({QStringLiteral("settings"), QStringLiteral("set"), QStringLiteral("names-first"), namesFirst->isChecked() ? QStringLiteral("on") : QStringLiteral("off")});
        for (auto it = limitSpins->begin(); it != limitSpins->end(); ++it) {
            commands.append({QStringLiteral("settings"), QStringLiteral("set"), QStringLiteral("limit.") + it.key(), QString::number(it.value()->value())});
        }
        commands.append({QStringLiteral("settings"), QStringLiteral("set"), QStringLiteral("text-extensions"), extraExt->text()});
        setAll(commands, generalStatus, [=] { generalStatus->setText(QStringLiteral("Guardado. Los límites y la carpeta compartida se aplican a las próximas órdenes y al reiniciar los servicios.")); });
    });

    // ================= OCR y feeds =================
    auto *ocrTab = new QWidget(owner);
    auto *ocrLayout = new QVBoxLayout(ocrTab);
    auto *ocrInfo = new QLabel(ocrTab);
    ocrInfo->setWordWrap(true);
    ocrLayout->addWidget(ocrInfo);
    auto *ocrForm = new QFormLayout;
    auto *ocrAuto = new QCheckBox(QStringLiteral("Reconocer los PDF sin texto al indexar (lento: segundos por página)"), ocrTab);
    // Seven languages, at most three at a time (more makes the reading slower and worse)
    auto *ocrBoxes = new QList<QPair<QString, QCheckBox *>>;
    auto *ocrLangs = new QHBoxLayout;
    for (const auto &lang : QList<QPair<QString, QString>>{{QStringLiteral("es"), QStringLiteral("Español")}, {QStringLiteral("en"), QStringLiteral("Inglés")}, {QStringLiteral("fr"), QStringLiteral("Francés")},
                                                           {QStringLiteral("de"), QStringLiteral("Alemán")}, {QStringLiteral("it"), QStringLiteral("Italiano")}, {QStringLiteral("pt"), QStringLiteral("Portugués")},
                                                           {QStringLiteral("nl"), QStringLiteral("Neerlandés")}}) {
        auto *box = new QCheckBox(lang.second, ocrTab);
        ocrBoxes->append({lang.first, box});
        ocrLangs->addWidget(box);
        QObject::connect(box, &QCheckBox::toggled, ocrTab, [ocrBoxes, box](bool on) {
            int count = 0;
            for (const auto &entry : std::as_const(*ocrBoxes)) count += entry.second->isChecked() ? 1 : 0;
            if (on && count > 3) box->setChecked(false);
        });
    }
    ocrLangs->addStretch();
    auto *ocrPages = new QSpinBox(ocrTab);
    ocrPages->setRange(0, 100000);
    ocrPages->setSpecialValueText(QStringLiteral("todas"));
    ocrPages->setSuffix(QStringLiteral(" páginas por PDF"));
    ocrForm->addRow(ocrAuto);
    ocrForm->addRow(QStringLiteral("Idiomas"), ocrLangs);
    ocrForm->addRow(QStringLiteral("Máximo"), ocrPages);
    ocrLayout->addLayout(ocrForm);
    ocrLayout->addSpacing(12);
    // PDF of a folder of scanned pages (OCR a PDF with nothing selected): same three controls as Configuración › OCR in the Windows app
    ocrLayout->addWidget(new QLabel(QStringLiteral("PDF de una carpeta de páginas escaneadas"), ocrTab));
    auto *scanForm = new QFormLayout;
    auto *scanThickness = new QComboBox(ocrTab);
    scanThickness->addItems({QStringLiteral("Fino (más delgado que el impreso)"), QStringLiteral("Normal (el del impreso)"), QStringLiteral("Grueso (más oscuro)")});
    auto *scanBackground = new QComboBox(ocrTab);
    scanBackground->addItems({QStringLiteral("Compacta (el archivo más pequeño)"), QStringLiteral("Normal"), QStringLiteral("Fina (fondo y fotos más nítidos)")});
    auto *scanSpecks = new QCheckBox(QStringLiteral("Quitar motas y ruido del texto"), ocrTab);
    scanForm->addRow(QStringLiteral("Grosor del texto"), scanThickness);
    scanForm->addRow(QStringLiteral("Calidad del fondo"), scanBackground);
    scanForm->addRow(scanSpecks);
    ocrLayout->addLayout(scanForm);
    ocrLayout->addSpacing(12);
    ocrLayout->addWidget(new QLabel(QStringLiteral("PDF de los feeds"), ocrTab));
    auto *feedsForm = new QFormLayout;
    auto *pdfFolder = new QLineEdit(ocrTab);
    pdfFolder->setReadOnly(true);
    pdfFolder->setPlaceholderText(QStringLiteral("vacío = el Inbox"));
    auto *pdfBrowse = button(QStringLiteral("Cambiar…"), QStringLiteral("folder-open"), ocrTab);
    auto *pdfClear = button(QStringLiteral("Inbox"), QStringLiteral("edit-undo"), ocrTab);
    auto *pdfRow = new QHBoxLayout;
    pdfRow->addWidget(pdfFolder, 1);
    pdfRow->addWidget(pdfBrowse);
    pdfRow->addWidget(pdfClear);
    auto *feedCss = new QComboBox(ocrTab);
    feedCss->setEditable(true);
    feedCss->lineEdit()->setPlaceholderText(QStringLiteral("estilo adicional (un .css de la lista), vacío = ninguno"));
    feedsForm->addRow(QStringLiteral("Carpeta de los PDF"), pdfRow);
    auto *cssOpen = button(QStringLiteral("Abrir la carpeta de estilos"), QStringLiteral("folder-open"), ocrTab);
    auto *cssFolderPath = new QString;
    auto *cssRow = new QHBoxLayout;
    cssRow->addWidget(feedCss, 1);
    cssRow->addWidget(cssOpen);
    auto *feedAutoRead = new QCheckBox(QStringLiteral("Marcar la entrada como leída al pasar a la siguiente con el teclado (J, Espacio…)"), ocrTab);
    feedsForm->addRow(QStringLiteral("Estilo adicional"), cssRow);
    feedsForm->addRow(feedAutoRead);
    ocrLayout->addLayout(feedsForm);
    auto *ocrStatus = new QLabel(ocrTab);
    ocrStatus->setWordWrap(true);
    auto *ocrSave = button(QStringLiteral("Guardar"), QStringLiteral("document-save"), ocrTab);
    auto *ocrButtons = new QHBoxLayout;
    ocrButtons->addStretch();
    ocrButtons->addWidget(ocrSave);
    ocrLayout->addLayout(ocrButtons);
    ocrLayout->addWidget(ocrStatus);
    ocrLayout->addStretch();
    tabs->addTab(ocrTab, QStringLiteral("OCR y feeds"));

    auto loadOcr = [=] {
        core->run({QStringLiteral("settings"), QStringLiteral("show"), QStringLiteral("--json")}, owner, [=](int, const QByteArray &out, const QByteArray &) {
            const QJsonObject extras = jsonOf(out).value(QStringLiteral("extras")).toObject();
            const QJsonObject o = extras.value(QStringLiteral("ocr")).toObject();
            const QJsonObject f = extras.value(QStringLiteral("feeds")).toObject();
            const QString modelsDir = o.value(QStringLiteral("modelsDir")).toString();
            QString info = o.value(QStringLiteral("available")).toBool()
                ? QStringLiteral("OCR con Tesseract. Los idiomas deben tener su paquete instalado; los que falten se ignoran.")
                : QStringLiteral("⚠ Falta «tesseract» o «pdftoppm»: instala `tesseract tesseract-data-spa tesseract-data-eng poppler` para usar el OCR.");
            info += o.value(QStringLiteral("bestModels")).toBool()
                ? QStringLiteral("\n\nModelos de máxima precisión (tessdata_best) en uso: ") + modelsDir
                : QStringLiteral("\n\nAhora se usan los modelos del sistema, que suelen ser los rápidos. Para la máxima precisión descarga spa.traineddata, eng.traineddata, fra.traineddata y osd.traineddata de https://github.com/tesseract-ocr/tessdata_best y déjalos en ") + modelsDir
                  + QStringLiteral(" (si la carpeta tiene modelos, solo se usan los suyos: pon todos los idiomas que quieras). Más lento, mejor lectura.");
            ocrInfo->setText(info);
            ocrAuto->setChecked(o.value(QStringLiteral("auto")).toBool());
            QStringList active;
            for (const QJsonValue &v : o.value(QStringLiteral("active")).toArray()) active << v.toString();
            for (const auto &entry : std::as_const(*ocrBoxes)) entry.second->setChecked(active.contains(entry.first));
            ocrPages->setValue(o.value(QStringLiteral("maxPages")).toInt());
            scanThickness->setCurrentIndex(o.value(QStringLiteral("thickness")).toInt(1));
            scanBackground->setCurrentIndex(o.value(QStringLiteral("background")).toInt(1));
            scanSpecks->setChecked(o.value(QStringLiteral("specks")).toBool(true));
            pdfFolder->setText(f.value(QStringLiteral("pdfFolder")).toString());
            feedCss->setEditText(f.value(QStringLiteral("css")).toString());
            feedAutoRead->setChecked(f.value(QStringLiteral("autoRead")).toBool());
        });
    };
    loadOcr();
    core->run({QStringLiteral("feeds"), QStringLiteral("styles")}, owner, [=](int, const QByteArray &out, const QByteArray &) {
        *cssFolderPath = jsonOf(out).value(QStringLiteral("folder")).toString();
        const QString current = feedCss->currentText();
        feedCss->clear();
        feedCss->addItem(QString());
        for (const QJsonValue &style : jsonOf(out).value(QStringLiteral("styles")).toArray()) {
            feedCss->addItem(style.toString());
        }
        feedCss->setEditText(current);
    });
    QObject::connect(pdfBrowse, &QPushButton::clicked, owner, [=] {
        const QString dir = QFileDialog::getExistingDirectory(owner, QStringLiteral("Carpeta de los PDF de feeds"), pdfFolder->text());
        if (!dir.isEmpty()) pdfFolder->setText(dir);
    });
    QObject::connect(pdfClear, &QPushButton::clicked, owner, [=] { pdfFolder->clear(); });
    QObject::connect(cssOpen, &QPushButton::clicked, owner, [=] {
        if (!cssFolderPath->isEmpty()) QDesktopServices::openUrl(QUrl::fromLocalFile(*cssFolderPath));
    });
    QObject::connect(ocrSave, &QPushButton::clicked, owner, [=] {
        const auto flag = [](bool on) { return on ? QStringLiteral("on") : QStringLiteral("off"); };
        const auto set = [](const QString &key, const QString &value) { return QStringList{QStringLiteral("settings"), QStringLiteral("set"), key, value}; };
        setAll({set(QStringLiteral("ocr.auto"), flag(ocrAuto->isChecked())), set(QStringLiteral("ocr.active"), [&] { QStringList keys; for (const auto &entry : std::as_const(*ocrBoxes)) if (entry.second->isChecked()) keys << entry.first; return keys.isEmpty() ? QStringLiteral("es") : keys.join(QLatin1Char(',')); }()),
                set(QStringLiteral("ocr.max-pages"), QString::number(ocrPages->value())),
                set(QStringLiteral("ocr.thickness"), QString::number(scanThickness->currentIndex())), set(QStringLiteral("ocr.background"), QString::number(scanBackground->currentIndex())),
                set(QStringLiteral("ocr.specks"), flag(scanSpecks->isChecked())),
                set(QStringLiteral("feeds.pdf-folder"), pdfFolder->text().trimmed()), set(QStringLiteral("feeds.css"), feedCss->currentText().trimmed()), set(QStringLiteral("feeds.auto-read"), flag(feedAutoRead->isChecked()))},
               ocrStatus, nullptr);
    });

    // ================= Modelo por tarea =================
    auto *modelsTab = new QWidget(owner);
    auto *modelsLayout = new QVBoxLayout(modelsTab);
    auto *modelsInfo = new QLabel(QStringLiteral("Cada operación puede usar un modelo distinto: p. ej. uno rápido para resumir y otro mejor para traducir. «El modelo por defecto» es el de la pestaña IA. "
                                                  "Si el elegido falla (LM Studio apagado, error del servidor) se repite la petición con el de por defecto."), modelsTab);
    modelsInfo->setWordWrap(true);
    modelsLayout->addWidget(modelsInfo);
    auto *modelsForm = new QFormLayout;
    struct TaskRow { const char *key; const char *label; QComboBox *combo; };
    auto *taskRows = new QList<TaskRow>{{"summary", "Resumir (feeds, documentos y audios)", nullptr}, {"translate", "Traducir (feeds y documentos)", nullptr}, {"ask", "Preguntar a tus documentos", nullptr}};
    auto *modelsStatus = new QLabel(modelsTab);
    modelsStatus->setWordWrap(true);
    for (TaskRow &row : *taskRows) {
        row.combo = new QComboBox(modelsTab);
        row.combo->setEditable(true);
        row.combo->lineEdit()->setPlaceholderText(QStringLiteral("Proveedor|modelo, p. ej. Claude|claude-haiku-5-5"));
        modelsForm->addRow(QString::fromUtf8(row.label), row.combo);
    }
    modelsLayout->addLayout(modelsForm);
    auto *nativeApi = new QCheckBox(QStringLiteral("LM Studio: usar su API propia (razonamiento por tarea y ajustes por modelo, p. ej. Gemma sin bucles)"), modelsTab);
    nativeApi->setToolTip(QStringLiteral("Desactivada, se usa la API compatible con OpenAI de siempre"));
    modelsLayout->addWidget(nativeApi);
    auto *askFallback = new QCheckBox(QStringLiteral("Si el modelo de una tarea no responde, preguntar antes de usar el modelo por defecto"), modelsTab);
    modelsLayout->addWidget(askFallback);
    auto *modelsRefresh = button(QStringLiteral("Actualizar la lista de modelos"), QStringLiteral("view-refresh"), modelsTab);
    auto *modelsButtons = new QHBoxLayout;
    modelsButtons->addWidget(modelsRefresh);
    modelsButtons->addStretch();
    modelsLayout->addLayout(modelsButtons);
    modelsLayout->addWidget(modelsStatus);
    modelsLayout->addStretch();
    tabs->addTab(modelsTab, QStringLiteral("Modelo por tarea"));

    auto loadModels = [=] {
        core->run({QStringLiteral("ai"), QStringLiteral("show"), QStringLiteral("--json")}, owner, [=](int, const QByteArray &shown, const QByteArray &) {
            const QJsonObject ai = jsonOf(shown);
            core->run({QStringLiteral("ai"), QStringLiteral("models")}, owner, [=](int, const QByteArray &listed, const QByteArray &) {
                const QJsonObject chosen = ai.value(QStringLiteral("taskModels")).toObject();
                nativeApi->blockSignals(true);
                nativeApi->setChecked(ai.value(QStringLiteral("lmStudioNativeApi")).toBool(true));
                nativeApi->blockSignals(false);
                askFallback->blockSignals(true);
                askFallback->setChecked(ai.value(QStringLiteral("askBeforeFallback")).toBool(true));
                askFallback->blockSignals(false);
                QList<QPair<QString, QString>> options; // label, spec
                auto add = [&options](const QString &provider, const QString &name, const QString &model) {
                    if (!model.trimmed().isEmpty()) {
                        const QString spec = provider + QLatin1Char('|') + model.trimmed();
                        for (const auto &known : std::as_const(options)) if (known.second == spec) return;
                        options.append({name + QStringLiteral(" · ") + model.trimmed(), spec});
                    }
                };
                add(QStringLiteral("LmStudio"), QStringLiteral("LM Studio"), ai.value(QStringLiteral("lmStudioModel")).toString());
                if (ai.value(QStringLiteral("provider")).toString() == QLatin1String("LmStudio")) {
                    for (const QString &line : QString::fromUtf8(listed).split(QLatin1Char('\n'), Qt::SkipEmptyParts)) {
                        if (line.startsWith(QLatin1String("  "))) add(QStringLiteral("LmStudio"), QStringLiteral("LM Studio"), line.trimmed());
                    }
                }
                add(QStringLiteral("Gemini"), QStringLiteral("Gemini"), ai.value(QStringLiteral("geminiModel")).toString());
                add(QStringLiteral("Claude"), QStringLiteral("Claude"), ai.value(QStringLiteral("claudeModel")).toString());
                for (const TaskRow &row : *taskRows) {
                    const QString current = chosen.value(QString::fromLatin1(row.key)).toString();
                    row.combo->blockSignals(true);
                    row.combo->clear();
                    row.combo->addItem(QStringLiteral("El modelo por defecto"), QString());
                    for (const auto &option : std::as_const(options)) row.combo->addItem(option.first, option.second);
                    const int at = row.combo->findData(current);
                    if (current.isEmpty()) {
                        row.combo->setCurrentIndex(0);
                    } else if (at >= 0) {
                        row.combo->setCurrentIndex(at);
                    } else {
                        row.combo->setEditText(current);
                    }
                    row.combo->blockSignals(false);
                }
            });
        });
    };
    QObject::connect(askFallback, &QCheckBox::toggled, owner, [=](bool on) {
        core->run({QStringLiteral("ai"), QStringLiteral("set"), QStringLiteral("--ask-fallback"), on ? QStringLiteral("on") : QStringLiteral("off")}, owner, [=](int code, const QByteArray &, const QByteArray &err) { modelsStatus->setText(code == 0 ? QStringLiteral("Guardado.") : lastLineOf(err)); });
    });
    QObject::connect(nativeApi, &QCheckBox::toggled, owner, [=](bool on) {
        core->run({QStringLiteral("ai"), QStringLiteral("set"), QStringLiteral("--native-api"), on ? QStringLiteral("on") : QStringLiteral("off")}, owner, [=](int code, const QByteArray &, const QByteArray &err) { modelsStatus->setText(code == 0 ? QStringLiteral("Guardado.") : lastLineOf(err)); });
    });
    loadModels();
    QObject::connect(modelsRefresh, &QPushButton::clicked, owner, loadModels);
    for (const TaskRow &row : *taskRows) {
        const QString key = QString::fromLatin1(row.key);
        QComboBox *combo = row.combo;
        auto apply = [=] {
            const int at = combo->findText(combo->currentText());
            const QString spec = at >= 0 ? combo->itemData(at).toString() : combo->currentText().trimmed();
            QStringList arguments = {QStringLiteral("ai"), QStringLiteral("set"), QStringLiteral("--task"), key};
            if (!spec.isEmpty()) arguments << QStringLiteral("--task-model") << spec;
            core->run(arguments, owner, [=](int code, const QByteArray &, const QByteArray &err) { modelsStatus->setText(code == 0 ? QStringLiteral("Guardado.") : lastLineOf(err)); });
        };
        QObject::connect(combo, QOverload<int>::of(&QComboBox::activated), owner, apply);
        QObject::connect(combo->lineEdit(), &QLineEdit::editingFinished, owner, apply);
    }

    // ================= Markdown =================
    auto *mdTab = new QWidget(owner);
    auto *mdLayout = new QVBoxLayout(mdTab);
    auto *mdInfo = new QLabel(QStringLiteral("Estilo (CSS) con el que se ven las notas Markdown. Vacío o igual al de serie = el de serie. Se comparte con las demás instalaciones si usas la configuración compartida."), mdTab);
    mdInfo->setWordWrap(true);
    mdLayout->addWidget(mdInfo);
    auto *mdEdit = new QPlainTextEdit(mdTab);
    mdEdit->setFont(QFontDatabase::systemFont(QFontDatabase::FixedFont));
    mdLayout->addWidget(mdEdit, 1);
    auto *mdDefault = new QString;
    auto *mdStatus = new QLabel(mdTab);
    auto *mdRestore = button(QStringLiteral("Restaurar el de serie"), QStringLiteral("edit-undo"), mdTab);
    auto *mdSave = button(QStringLiteral("Guardar"), QStringLiteral("document-save"), mdTab);
    auto *mdButtons = new QHBoxLayout;
    mdButtons->addWidget(mdRestore);
    mdButtons->addStretch();
    mdButtons->addWidget(mdSave);
    mdLayout->addLayout(mdButtons);
    mdLayout->addWidget(mdStatus);
    tabs->addTab(mdTab, QStringLiteral("Markdown"));
    core->run({QStringLiteral("settings"), QStringLiteral("show"), QStringLiteral("--json")}, owner, [=](int, const QByteArray &out, const QByteArray &) {
        const QJsonObject markdown = jsonOf(out).value(QStringLiteral("markdown")).toObject();
        *mdDefault = markdown.value(QStringLiteral("defaultCss")).toString();
        const QString own = markdown.value(QStringLiteral("css")).toString();
        mdEdit->setPlainText(own.isEmpty() ? *mdDefault : own);
    });
    QObject::connect(mdRestore, &QPushButton::clicked, owner, [=] { mdEdit->setPlainText(*mdDefault); });
    QObject::connect(mdSave, &QPushButton::clicked, owner, [=] {
        core->run({QStringLiteral("settings"), QStringLiteral("set"), QStringLiteral("markdown.css"), mdEdit->toPlainText()}, owner, [=](int code, const QByteArray &, const QByteArray &err) {
            mdStatus->setText(code == 0 ? QStringLiteral("Guardado: la próxima nota que veas ya lleva este estilo.") : lastLineOf(err));
        });
    });
}
