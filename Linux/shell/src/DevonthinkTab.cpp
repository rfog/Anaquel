#include "CoreClient.h"
#include "Dialogs.h"

#include <QCheckBox>
#include <functional>
#include <memory>
#include <QFormLayout>
#include <QHBoxLayout>
#include <QIcon>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLabel>
#include <QLineEdit>
#include <QListWidget>
#include <QProcess>
#include <QPushButton>
#include <QSpinBox>
#include <QTabWidget>
#include <QVBoxLayout>

namespace {
QString lastLineOf(const QByteArray &text)
{
    const QStringList lines = QString::fromUtf8(text).trimmed().split(QLatin1Char('\n'));
    return lines.isEmpty() ? QString() : lines.last().trimmed();
}
}

/// The «DEVONthink» tab of Settings: how this computer reaches the MCP server of DEVONthink on a Mac. Per computer; the token goes to the secret store.
void addDevonthinkTab(QTabWidget *tabs, CoreClient *core, QWidget *owner)
{
    auto *page = new QWidget(owner);
    auto *layout = new QVBoxLayout(page);
    auto *info = new QLabel(QStringLiteral("Muestra las bases de DEVONthink de un Mac como una rama del árbol, por la red y solo para leer. En el Mac hay que activar el servidor MCP de "
                                           "DEVONthink y copiar su token. HTTP sin cifrar: solo en tu red local o por VPN, nunca abierto a internet."), page);
    info->setWordWrap(true);
    layout->addWidget(info);

    auto *form = new QFormLayout;
    auto *enabled = new QCheckBox(QStringLiteral("Mostrar la rama DEVONthink en el árbol"), page);
    auto *host = new QLineEdit(page);
    host->setPlaceholderText(QStringLiteral("nombre o IP del Mac"));
    auto *port = new QSpinBox(page);
    port->setRange(1, 65535);
    port->setValue(8420);
    auto *token = new QLineEdit(page);
    token->setEchoMode(QLineEdit::Password);
    auto *tokenState = new QLabel(page);
    auto *clearToken = new QPushButton(QIcon::fromTheme(QStringLiteral("edit-clear")), QStringLiteral("Quitar el guardado"), page);
    auto *tokenRow = new QHBoxLayout;
    tokenRow->addWidget(token, 1);
    tokenRow->addWidget(clearToken);
    auto *maxResults = new QSpinBox(page);
    maxResults->setRange(1, 1000);
    maxResults->setValue(200);
    form->addRow(enabled);
    form->addRow(QStringLiteral("Mac"), host);
    form->addRow(QStringLiteral("Puerto"), port);
    form->addRow(QStringLiteral("Token"), tokenRow);
    form->addRow(QString(), tokenState);
    form->addRow(QStringLiteral("Máx. resultados"), maxResults);
    layout->addLayout(form);

    auto *bases = new QListWidget(page);
    bases->setToolTip(QStringLiteral("Las bases marcadas salen en el árbol"));
    auto *probe = new QPushButton(QIcon::fromTheme(QStringLiteral("network-connect")), QStringLiteral("Probar y leer bases"), page);
    auto *save = new QPushButton(QIcon::fromTheme(QStringLiteral("document-save")), QStringLiteral("Guardar"), page);
    auto *status = new QLabel(page);
    status->setWordWrap(true);
    layout->addWidget(new QLabel(QStringLiteral("Bases que se ven en el árbol:"), page));
    layout->addWidget(bases, 1);
    auto *buttons = new QHBoxLayout;
    buttons->addWidget(probe);
    buttons->addStretch();
    buttons->addWidget(save);
    layout->addLayout(buttons);
    layout->addWidget(status);
    tabs->addTab(page, QStringLiteral("DEVONthink"));

    auto fillBases = [bases](const QJsonArray &databases) {
        bases->clear();
        for (const auto &value : databases) {
            const QJsonObject database = value.toObject();
            auto *item = new QListWidgetItem(database.value(QStringLiteral("name")).toString(), bases);
            item->setData(Qt::UserRole, database.value(QStringLiteral("uuid")).toString());
            item->setFlags(item->flags() | Qt::ItemIsUserCheckable);
            item->setCheckState(database.value(QStringLiteral("show")).toBool(true) ? Qt::Checked : Qt::Unchecked);
        }
    };

    auto load = [=] {
        core->run({QStringLiteral("devonthink"), QStringLiteral("settings")}, owner, [=](int, const QByteArray &out, const QByteArray &) {
            const QJsonObject s = QJsonDocument::fromJson(out).object();
            enabled->setChecked(s.value(QStringLiteral("enabled")).toBool());
            host->setText(s.value(QStringLiteral("host")).toString());
            port->setValue(s.value(QStringLiteral("port")).toInt(8420));
            maxResults->setValue(s.value(QStringLiteral("maxResults")).toInt(200));
            tokenState->setText(s.value(QStringLiteral("hasToken")).toBool() ? QStringLiteral("Hay un token guardado (déjalo vacío para conservarlo).") : QStringLiteral("No hay token guardado."));
            fillBases(s.value(QStringLiteral("databases")).toArray());
        });
    };

    // The settings are written one by one; the token goes on the standard input so it is not in the process list
    auto run = [=](const QStringList &arguments, const QByteArray &input, const std::function<void(int, const QByteArray &, const QByteArray &)> &done) {
        if (input.isNull()) {
            core->run(arguments, owner, done);
            return;
        }
        QProcess *process = core->spawn(arguments, owner);
        process->write(input + '\n');
        process->closeWriteChannel();
        QObject::connect(process, &QProcess::finished, owner, [process, done](int code) {
            done(code, process->readAllStandardOutput(), process->readAllStandardError());
            process->deleteLater();
        });
    };

    auto saveAll = [=](const std::function<void()> &then) {
        status->setText(QStringLiteral("Guardando…"));
        const QStringList commands[] = {
            {QStringLiteral("devonthink"), QStringLiteral("set"), QStringLiteral("host"), host->text().trimmed()},
            {QStringLiteral("devonthink"), QStringLiteral("set"), QStringLiteral("port"), QString::number(port->value())},
            {QStringLiteral("devonthink"), QStringLiteral("set"), QStringLiteral("max"), QString::number(maxResults->value())},
            {QStringLiteral("devonthink"), QStringLiteral("set"), QStringLiteral("enabled"), enabled->isChecked() ? QStringLiteral("on") : QStringLiteral("off")},
        };
        // Sequential: each one rewrites config.json
        auto step = std::make_shared<std::function<void(int)>>();
        *step = [=](int index) {
            if (index < 4) {
                run(commands[index], QByteArray(), [=](int code, const QByteArray &out, const QByteArray &err) {
                    if (code != 0) {
                        status->setText(lastLineOf(err.isEmpty() ? out : err));
                        return;
                    }
                    (*step)(index + 1);
                });
                return;
            }
            // Visible bases
            auto shown = std::make_shared<std::function<void(int)>>();
            *shown = [=](int row) {
                if (row >= bases->count()) {
                    if (token->text().isEmpty()) {
                        then();
                        return;
                    }
                    run({QStringLiteral("devonthink"), QStringLiteral("token")}, token->text().toUtf8(), [=](int code, const QByteArray &out, const QByteArray &err) {
                        if (code != 0) {
                            status->setText(lastLineOf(err.isEmpty() ? out : err));
                            return;
                        }
                        token->clear();
                        then();
                    });
                    return;
                }
                QListWidgetItem *item = bases->item(row);
                run({QStringLiteral("devonthink"), QStringLiteral("show"), item->data(Qt::UserRole).toString(), item->checkState() == Qt::Checked ? QStringLiteral("on") : QStringLiteral("off")},
                    QByteArray(), [=](int, const QByteArray &, const QByteArray &) { (*shown)(row + 1); });
            };
            (*shown)(0);
        };
        (*step)(0);
    };

    QObject::connect(save, &QPushButton::clicked, owner, [=] {
        saveAll([=] {
            status->setText(QStringLiteral("Guardado. El árbol se actualiza al cerrar la configuración."));
            load();
        });
    });
    QObject::connect(probe, &QPushButton::clicked, owner, [=] {
        // The server and the token have to be saved before the core can use them
        saveAll([=] {
            status->setText(QStringLiteral("Conectando con DEVONthink…"));
            core->run({QStringLiteral("devonthink"), QStringLiteral("probe")}, owner, [=](int code, const QByteArray &out, const QByteArray &err) {
                if (code != 0) {
                    status->setText(lastLineOf(err.isEmpty() ? out : err));
                    return;
                }
                const QJsonArray databases = QJsonDocument::fromJson(out).object().value(QStringLiteral("databases")).toArray();
                fillBases(databases);
                status->setText(QStringLiteral("Conectado: %1 base(s).").arg(databases.size()));
                tokenState->setText(QStringLiteral("Hay un token guardado (déjalo vacío para conservarlo)."));
            });
        });
    });
    QObject::connect(clearToken, &QPushButton::clicked, owner, [=] {
        run({QStringLiteral("devonthink"), QStringLiteral("token")}, QByteArray(""), [=](int, const QByteArray &, const QByteArray &) {
            tokenState->setText(QStringLiteral("No hay token guardado."));
            status->setText(QStringLiteral("Token quitado."));
        });
    });
    load();
}
