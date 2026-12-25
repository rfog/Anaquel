#pragma once

#include "BaseTree.h"

#include <QDialog>
#include <QJsonObject>
#include <QList>

class CoreClient;
class QCheckBox;
class BasePicker;
class QComboBox;
class QLabel;
class QLineEdit;
class QListWidget;
class QPlainTextEdit;
class QProcess;
class QPushButton;
class QRadioButton;
class QTableWidget;
class QTextBrowser;
class QTreeWidget;

QJsonObject parseJsonObject(const QByteArray &data);

/// «Índices»: the bases with their documents, and the update of the indexes with its progress (it can be paused: what is done is kept).
class IndexesDialog : public QDialog
{
    Q_OBJECT
public:
    /// \a onlyRoot starts the update of that one base at once (used right after adding a base).
    IndexesDialog(CoreClient *core, const QList<BaseInfo> &bases, QWidget *parent = nullptr, const QString &onlyRoot = QString());

Q_SIGNALS:
    void indexesChanged();

private:
    void fillTable();
    /// Reads the bases again from the core: after an update the list shows the new document counts (and the index of a base that had none).
    void refreshBases();
    void run(const QStringList &arguments);
    void pause();
    void readProgress();

    CoreClient *m_core;
    QList<BaseInfo> m_bases;
    QTableWidget *m_table;
    QPushButton *m_all;
    QPushButton *m_one;
    QPushButton *m_rebuild;
    QPushButton *m_pause;
    QLabel *m_progress;
    QPlainTextEdit *m_log;
    QProcess *m_process = nullptr;
};

/// «Preguntar»: the AI answers from the indexed documents (or only from the selected files) and cites its sources.
class AskDialog : public QDialog
{
    Q_OBJECT
public:
    AskDialog(CoreClient *core, const QStringList &selectedFiles, const QString &inbox, QWidget *parent = nullptr);

    /// Types the question and asks it (used by tests).
    void askNow(const QString &question);

private:
    void ask();
    void saveToInbox();

    CoreClient *m_core;
    QStringList m_files;
    QString m_inbox;
    QRadioButton *m_everything;
    BasePicker *m_bases;
    QRadioButton *m_selection;
    QLineEdit *m_question;
    QPushButton *m_askButton;
    QPushButton *m_saveButton;
    QLabel *m_status;
    QTextBrowser *m_answer;
    QListWidget *m_sources;
    QString m_lastQuestion;
    QString m_lastAnswer;
    QStringList m_lastSources;
};

/// «Verificar ficheros»: what is new, changed or deleted in the bases since the last time the changes were accepted.
class VerifyDialog : public QDialog
{
    Q_OBJECT
public:
    VerifyDialog(CoreClient *core, QWidget *parent = nullptr);

private:
    void verify(bool accept);

    CoreClient *m_core;
    BasePicker *m_bases;
    QTreeWidget *m_tree;
    QLabel *m_status;
    QPushButton *m_verify;
    QPushButton *m_accept;
};

/// «Duplicados»: files with the same content, from the hash the indexes hold; the extra copies go to the trash.
class DuplicatesDialog : public QDialog
{
    Q_OBJECT
public:
    DuplicatesDialog(CoreClient *core, QWidget *parent = nullptr);

Q_SIGNALS:
    void filesChanged();

private:
    void load();
    void trashExtras();
    void allowSelected();

    CoreClient *m_core;
    BasePicker *m_bases;
    QTreeWidget *m_tree;
    QComboBox *m_rule;
    QLabel *m_status;
    QPushButton *m_trash;
    QPushButton *m_allow;
};

/// «Captura web»: a web page, cleaned, as a PDF and/or a Markdown note in the Inbox.
class WebCaptureDialog : public QDialog
{
    Q_OBJECT
public:
    WebCaptureDialog(CoreClient *core, QWidget *parent = nullptr);

Q_SIGNALS:
    void captured();

private:
    CoreClient *m_core;
    QLineEdit *m_url;
    QCheckBox *m_pdf;
    QCheckBox *m_markdown;
    QLabel *m_status;
    QPushButton *m_go;
};

/// «Configuración»: the AI (provider, model, keys), the monitored folder and the audio.
/// Adds the tabs that edit the rules, the offline folders, the web interface, the Inbox, the aliases and the extraction limits.
class QTabWidget;
void addSettingsTabs(QTabWidget *tabs, CoreClient *core, QWidget *owner);
void addDevonthinkTab(QTabWidget *tabs, CoreClient *core, QWidget *owner);

/// «Acerca de»: the same note, jokes and facts as the Windows app.
void showAboutDialog(CoreClient *core, QWidget *parent);

class SettingsDialog : public QDialog
{
    Q_OBJECT
public:
    SettingsDialog(CoreClient *core, QWidget *parent = nullptr);
    /// Shows the tab with that title (the tree opens the DEVONthink one).
    void showTab(const QString &title);

Q_SIGNALS:
    void changed();

private:
    void load();
    void saveAi();
    void listModels();
    void saveKey(bool remove);
    void testAi();
    void chooseWatchFolder();
    void clearWatchFolder();
    void saveAudio();
    QString providerKey() const;

    CoreClient *m_core;
    QComboBox *m_provider;
    QLineEdit *m_url;
    QComboBox *m_model;
    QLineEdit *m_language;
    QLineEdit *m_key;
    QLabel *m_keyState;
    QLabel *m_aiStatus;
    QLabel *m_watch;
    QLineEdit *m_audioInput;
    QLineEdit *m_audioProcessed;
    QCheckBox *m_clean;
    QCheckBox *m_transcribe;
    QCheckBox *m_summarize;
    QLabel *m_audioStatus;
    QJsonObject m_ai;
    QTabWidget *m_tabs = nullptr;
};

/// «Registro»: what the Anaquel services (web interface, folder monitor, offline folders) have written lately.
class LogDialog : public QDialog
{
    Q_OBJECT
public:
    explicit LogDialog(QWidget *parent = nullptr);

private:
    void refresh();

    QPlainTextEdit *m_text;
    QProcess *m_process = nullptr;
};
