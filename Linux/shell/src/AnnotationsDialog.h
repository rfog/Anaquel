#pragma once

#include <QDialog>

class BasePicker;
class CoreClient;
class QComboBox;
class QLabel;
class QLineEdit;
class QTreeWidget;

/// «Todas las anotaciones»: what was written on the PDFs of a folder, of the Inbox or of the bases (highlighted text, notes, free text), with a filter by
/// kind and by text. Double click opens the PDF on that page; the visible ones can be exported to Markdown in the Inbox.
class AnnotationsDialog : public QDialog
{
    Q_OBJECT
public:
    AnnotationsDialog(CoreClient *core, const QString &currentFolder, const QString &inbox, QWidget *parent = nullptr);

Q_SIGNALS:
    void openRequested(const QString &path, int page);
    void exported(const QString &path);

private:
    void scan();
    void applyFilter();
    void exportMarkdown();

    CoreClient *m_core;
    QString m_folder;
    QString m_inbox;
    QComboBox *m_scope;
    BasePicker *m_bases;
    QComboBox *m_kind;
    QLineEdit *m_text;
    QTreeWidget *m_tree;
    QLabel *m_status;
    QList<QJsonObject> *m_documents;
};
