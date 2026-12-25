#include "MainWindow.h"

#include <QApplication>
#include <QCommandLineParser>
#include <QDir>
#include <QPixmap>
#include <QLocalServer>
#include <QLocalSocket>
#include <QTimer>
#include <QtTest/QTest>
#include <unistd.h>

int main(int argc, char *argv[])
{
    QCoreApplication::setAttribute(Qt::AA_ShareOpenGLContexts); // needed before the application exists by the web view of the preview
    QApplication app(argc, argv);
    QApplication::setApplicationName(QStringLiteral("anaquel"));
    QApplication::setOrganizationName(QStringLiteral("anaquel"));
    QApplication::setApplicationDisplayName(QStringLiteral("Anaquel"));
    QApplication::setDesktopFileName(QStringLiteral("anaquel"));

    QCommandLineParser parser;
    parser.setApplicationDescription(QStringLiteral("Anaquel: tus documentos, indexados y a mano"));
    parser.addHelpOption();
    parser.addPositionalArgument(QStringLiteral("enlace"), QStringLiteral("Enlace anaquel://doc/<id> que se abre al arrancar."), QStringLiteral("[enlace]"));
    parser.addOption({QStringLiteral("folder"), QStringLiteral("Carpeta con la que se abre."), QStringLiteral("ruta")});
    parser.addOption({QStringLiteral("query"), QStringLiteral("Búsqueda que se lanza al abrir."), QStringLiteral("texto")});
    parser.addOption({QStringLiteral("select"), QStringLiteral("Fichero de la carpeta que se selecciona al abrir (como un clic)."), QStringLiteral("ruta")});
    parser.addOption({QStringLiteral("picker"), QStringLiteral("Dibuja el selector de carpeta de un movimiento de este fichero (con --grab-picker)."), QStringLiteral("ruta")});
    parser.addOption({QStringLiteral("grab-picker"), QStringLiteral("Imagen del selector."), QStringLiteral("fichero")});
    parser.addOption({QStringLiteral("test-move"), QStringLiteral("Prueba: mueve FICHERO a CARPETA como si se eligiera en el selector."), QStringLiteral("fichero,carpeta")});
    parser.addOption({QStringLiteral("test-copy"), QStringLiteral("Prueba: copia FICHERO a CARPETA."), QStringLiteral("fichero,carpeta")});
    parser.addOption({QStringLiteral("test-undo"), QStringLiteral("Prueba: pulsa Deshacer tras unos segundos.")});
    parser.addOption({QStringLiteral("test-favorite"), QStringLiteral("Prueba: pulsa la estrella de la carpeta abierta.")});
    parser.addOption({QStringLiteral("test-drop"), QStringLiteral("Prueba: suelta FICHERO sobre CARPETA (sin teclas: mueve en el mismo disco)."), QStringLiteral("fichero,carpeta")});
    parser.addOption({QStringLiteral("test-drag"), QStringLiteral("Prueba: selecciona FICHERO e imprime las direcciones que llevaría un arrastre."), QStringLiteral("fichero")});
    parser.addOption({QStringLiteral("dialog"), QStringLiteral("Prueba: abre una ventana (indexes, ask, verify, duplicates, web, settings, log)."), QStringLiteral("nombre")});
    parser.addOption({QStringLiteral("grab-dialog"), QStringLiteral("Imagen de esa ventana."), QStringLiteral("fichero")});
    parser.addOption({QStringLiteral("feeds"), QStringLiteral("Abre el panel de feeds (con el nombre de una fuente, o vacío para todas)."), QStringLiteral("fuente"), QStringLiteral("*")});
    parser.addOption({QStringLiteral("devonthink"), QStringLiteral("Abre DEVONthink (pruebas): «root» o «UUID:Titulo:BASE:db|group» (con --grab)."), QStringLiteral("destino")});
    parser.addOption({QStringLiteral("feed-action"), QStringLiteral("Prueba: pulsa un botón del panel de feeds (PDF, Leída, Resumen…)."), QStringLiteral("botón")});
    parser.addOption({QStringLiteral("name-search"), QStringLiteral("Prueba: la búsqueda (--query) es por nombre.")});
    parser.addOption({QStringLiteral("step-match"), QStringLiteral("Prueba: salta a la coincidencia siguiente tras unos segundos.")});
    parser.addOption({QStringLiteral("background"), QStringLiteral("Arranca solo en la bandeja, sin ventana (lo usa el inicio de sesión).")});
    parser.addOption({QStringLiteral("autostart"), QStringLiteral("Activa (on) o quita (off) el inicio con la sesión y sale."), QStringLiteral("on|off")});
    parser.addOption({QStringLiteral("quit"), QStringLiteral("Cierra la instancia en marcha y sale.")});
    parser.addOption({QStringLiteral("test-realdrag"), QStringLiteral("Prueba: arrastra FICHERO hasta la primera fila del árbol con eventos de ratón sintéticos."), QStringLiteral("fichero")});
    parser.addOption({QStringLiteral("preview-terms"), QStringLiteral("Palabras que se marcan en la vista previa (con --preview)."), QStringLiteral("texto")});
    parser.addOption({QStringLiteral("test-keys"), QStringLiteral("Prueba: pulsa estas teclas (letras) en la ventana tras unos segundos."), QStringLiteral("letras")});
    parser.addOption({QStringLiteral("test-scroll"), QStringLiteral("Prueba: desplaza la nota Markdown abierta a esta altura y guarda la posición."), QStringLiteral("píxeles")});
    parser.addOption({QStringLiteral("preview"), QStringLiteral("Fichero que se previsualiza al abrir."), QStringLiteral("ruta")});
    // For tests without a screen: render the window to an image after a delay and quit (use QT_QPA_PLATFORM=offscreen)
    parser.addOption({QStringLiteral("grab"), QStringLiteral("Guarda una imagen de la ventana y sale."), QStringLiteral("fichero")});
    parser.addOption({QStringLiteral("grab-delay"), QStringLiteral("Milisegundos antes de la imagen (4000)."), QStringLiteral("ms"), QStringLiteral("4000")});
    parser.process(app);

    if (parser.isSet(QStringLiteral("autostart"))) {
        MainWindow::setAutostart(parser.value(QStringLiteral("autostart")) == QLatin1String("on"));
        return 0;
    }
    // One instance per user: a second launch asks the first to show itself (or to quit) and ends. Tests with --grab or offscreen run on their own.
    const bool standalone = parser.isSet(QStringLiteral("grab")) || QApplication::platformName() == QLatin1String("offscreen") || qEnvironmentVariableIsSet("ANAQUEL_MULTI");
    const QString serverName = QStringLiteral("anaquel-") + QString::number(getuid());
    QLocalServer server;
    if (!standalone) {
        QLocalSocket probe;
        probe.connectToServer(serverName);
        if (probe.waitForConnected(500)) {
            const QString link = parser.positionalArguments().value(0);
            probe.write(parser.isSet(QStringLiteral("quit")) ? QByteArray("quit\n") : link.startsWith(QLatin1String("anaquel://")) ? "link " + link.toUtf8() + "\n" : QByteArray("show\n"));
            probe.waitForBytesWritten(1000);
            return 0;
        }
        if (parser.isSet(QStringLiteral("quit"))) {
            return 0;
        }
        QLocalServer::removeServer(serverName);
        server.listen(serverName);
    }

    MainWindow window;
    window.setupTray();
    if (!standalone) {
        window.setupGlobalShortcut();
    }
    QObject::connect(&server, &QLocalServer::newConnection, &window, [&server, &window] {
        while (QLocalSocket *client = server.nextPendingConnection()) {
            QObject::connect(client, &QLocalSocket::readyRead, client, [client, &window] {
                const QByteArray command = client->readAll().trimmed();
                if (command == "quit") {
                    window.quitApplication();
                } else if (command.startsWith("link ")) {
                    window.showFromTray();
                    window.openLink(QString::fromUtf8(command.mid(5)));
                } else {
                    window.showFromTray();
                }
                client->disconnectFromServer();
            });
            QObject::connect(client, &QLocalSocket::disconnected, client, &QObject::deleteLater);
        }
    });
    app.setQuitOnLastWindowClosed(!window.hasTray());
    const QString startLink = parser.positionalArguments().value(0);
    if (startLink.startsWith(QLatin1String("anaquel://"))) {
        QTimer::singleShot(1500, &window, [&window, startLink] { window.openLink(startLink); });
    }
    if (!parser.isSet(QStringLiteral("background")) || !window.hasTray()) {
        window.show();
    }
    window.start(parser.value(QStringLiteral("folder")));

    if (parser.isSet(QStringLiteral("name-search"))) {
        QTimer::singleShot(1000, &window, [&window] { window.testNameSearch(); });
    }
    if (parser.isSet(QStringLiteral("step-match"))) {
        QTimer::singleShot(11000, &window, [&window] { window.testStepMatch(1); });
    }
    if (parser.isSet(QStringLiteral("query"))) {
        QTimer::singleShot(1500, &window, [&] { window.search(parser.value(QStringLiteral("query"))); });
    }
    if (parser.isSet(QStringLiteral("select"))) {
        QTimer::singleShot(2500, &window, [&] { window.selectFile(parser.value(QStringLiteral("select"))); });
    }
    if (parser.isSet(QStringLiteral("picker")) && parser.isSet(QStringLiteral("grab-picker"))) {
        QTimer::singleShot(4000, &window, [&] { window.grabPicker(parser.value(QStringLiteral("picker")), parser.value(QStringLiteral("grab-picker"))); });
    }
    for (const char *name : {"test-move", "test-copy"}) {
        if (parser.isSet(QString::fromLatin1(name))) {
            const QStringList both = parser.value(QString::fromLatin1(name)).split(QLatin1Char(','));
            const bool move = QString::fromLatin1(name) == QLatin1String("test-move");
            if (both.size() == 2) {
                QTimer::singleShot(3000, &window, [&window, both, move] { window.testTransfer(move, both.at(0), both.at(1)); });
            }
        }
    }
    if (parser.isSet(QStringLiteral("test-undo"))) {
        QTimer::singleShot(3000, &window, [&window] { window.testUndo(); });
    }
    if (parser.isSet(QStringLiteral("test-favorite"))) {
        QTimer::singleShot(3000, &window, [&window] { window.testFavorite(); });
    }
    if (parser.isSet(QStringLiteral("test-drop"))) {
        const QStringList both = parser.value(QStringLiteral("test-drop")).split(QLatin1Char(','));
        if (both.size() == 2) {
            QTimer::singleShot(3000, &window, [&window, both] { window.testDrop(both.at(0), both.at(1)); });
        }
    }
    if (parser.isSet(QStringLiteral("test-drag"))) {
        const QString dragFile = parser.value(QStringLiteral("test-drag"));
        QTimer::singleShot(3000, &window, [&window, dragFile] { window.selectFile(dragFile); });
        QTimer::singleShot(9000, &window, [&window] { window.testDrag(); });
    }
    if (parser.isSet(QStringLiteral("test-realdrag"))) {
        const QString dragFile = parser.value(QStringLiteral("test-realdrag"));
        QTimer::singleShot(3000, &window, [&window, dragFile] { window.selectFile(dragFile); });
        QTimer::singleShot(9000, &window, [&window] { window.testRealDrag(); });
    }
    if (parser.isSet(QStringLiteral("test-keys"))) {
        const QString letters = parser.value(QStringLiteral("test-keys"));
        QTimer::singleShot(10000, &window, [&window, letters] {
            for (const QChar letter : letters) {
                QWidget *target = QApplication::focusWidget() ? QApplication::focusWidget() : &window;
                QTest::keyClick(target, letter.toLower().toLatin1(), letter.isUpper() ? Qt::ShiftModifier : Qt::NoModifier);
            }
        });
    }
    if (parser.isSet(QStringLiteral("test-scroll"))) {
        const int height = parser.value(QStringLiteral("test-scroll")).toInt();
        QTimer::singleShot(8000, &window, [&window, height] { window.testScroll(height); });
    }
    if (parser.isSet(QStringLiteral("dialog")) && parser.isSet(QStringLiteral("grab-dialog"))) {
        const QString dialogName = parser.value(QStringLiteral("dialog"));
        const QString dialogOut = parser.value(QStringLiteral("grab-dialog"));
        QTimer::singleShot(3000, &window, [&window, dialogName, dialogOut] { window.grabDialog(dialogName, dialogOut); });
    }
    if (parser.isSet(QStringLiteral("feeds"))) {
        QString feedName = parser.value(QStringLiteral("feeds"));
        if (feedName == QLatin1String("*")) {
            feedName.clear();
        }
        QTimer::singleShot(2500, &window, [&window, feedName] { window.showFeeds(feedName); });
    }
    if (parser.isSet(QStringLiteral("devonthink"))) {
        const QStringList parts = parser.value(QStringLiteral("devonthink")).split(QLatin1Char(':'));
        QTimer::singleShot(3500, &window, [&window, parts] {
            if (parts.value(0) == QLatin1String("root")) {
                window.showDevonthink(QStringLiteral("root"), QString(), QString(), QString());
            } else {
                window.showDevonthink(parts.value(3, QStringLiteral("group")), parts.value(0), parts.value(1), parts.value(2));
            }
        });
    }
    if (parser.isSet(QStringLiteral("feed-action"))) {
        const QString feedButton = parser.value(QStringLiteral("feed-action"));
        QTimer::singleShot(8000, &window, [&window, feedButton] { window.feedAction(feedButton); });
    }
    if (parser.isSet(QStringLiteral("preview"))) {
        QTimer::singleShot(1500, &window, [&] { window.preview(parser.value(QStringLiteral("preview")), parser.value(QStringLiteral("preview-terms")).split(QLatin1Char(' '), Qt::SkipEmptyParts)); });
    }
    if (parser.isSet(QStringLiteral("grab"))) {
        QTimer::singleShot(parser.value(QStringLiteral("grab-delay")).toInt(), &app, [&] {
            window.grab().save(parser.value(QStringLiteral("grab")));
            QApplication::quit();
        });
    }
    return app.exec();
}
