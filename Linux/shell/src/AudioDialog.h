#pragma once

#include <QDialog>
#include <QStringList>

class CoreClient;
class QCheckBox;
class QLabel;
class QProcess;
class QProgressBar;
class QPushButton;
class QTableWidget;

/// «Audio»: a queue of audio files that anaquel-core processes one after another (clean the noise, transcribe, summarise; everything lands in the Inbox),
/// with the progress of the current one and a way to cancel. Non-modal: the main window stays usable.
class AudioDialog : public QDialog
{
    Q_OBJECT
public:
    explicit AudioDialog(CoreClient *core, QWidget *parent = nullptr);
    ~AudioDialog() override;

    void addFiles(const QStringList &files);
    bool running() const { return m_process != nullptr; }

Q_SIGNALS:
    /// The queue ended (or was cancelled): the Inbox may have new files.
    void finished();

private:
    enum Column { Name, State };
    void addFolderFiles();
    void chooseFiles();
    void removeSelected();
    void startQueue();
    void startNext();
    void cancel();
    void setState(int row, const QString &text);
    void updateButtons();

    CoreClient *m_core;
    QTableWidget *m_table;
    QCheckBox *m_clean;
    QCheckBox *m_transcribe;
    QCheckBox *m_summarize;
    QCheckBox *m_trash;
    QProgressBar *m_bar;
    QLabel *m_step;
    QPushButton *m_add;
    QPushButton *m_folder;
    QPushButton *m_remove;
    QPushButton *m_start;
    QPushButton *m_cancel;
    QProcess *m_process = nullptr;
    int m_row = -1;
    bool m_cancelled = false;
    QString m_buffer;
};
