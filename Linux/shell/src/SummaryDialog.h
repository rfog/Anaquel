#pragma once

#include <QDialog>
#include <QStringList>

class CoreClient;
class QLabel;
class QPlainTextEdit;
class QProcess;
class QPushButton;

/// A summary being made by the core (summarize or feeds summarize, always saved to the Inbox) shown in an editable window. When it is ready the text of the
/// saved file appears; whatever is edited is written back to that same file when the window is closed.
class SummaryDialog : public QDialog
{
    Q_OBJECT
public:
    SummaryDialog(CoreClient *core, const QString &title, const QStringList &arguments, QWidget *parent = nullptr);
    ~SummaryDialog() override;

Q_SIGNALS:
    /// The file in the Inbox was created or changed.
    void saved(const QString &path);

protected:
    void closeEvent(QCloseEvent *event) override;

private:
    void finished(int exitCode);
    bool save();

    QProcess *m_process = nullptr;
    QLabel *m_status;
    QPlainTextEdit *m_editor;
    QPushButton *m_saveButton;
    QString m_path;
    QByteArray m_stdout;
    bool m_loaded = false;
};
