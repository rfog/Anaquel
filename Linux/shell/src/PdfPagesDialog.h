#pragma once

#include <QDialog>

class CoreClient;
class QLabel;
class QListWidget;
class QPdfDocument;
class QPushButton;
class QTimer;

/// «Organizar páginas»: thumbnails of a PDF with a multiple selection, to turn pages (left, right, 180°) in place without recompressing anything,
/// or to extract the selected ones into a new PDF in the Inbox. The work is done by anaquel-core (pdf-rotate, pdf-extract).
class PdfPagesDialog : public QDialog
{
    Q_OBJECT
public:
    PdfPagesDialog(CoreClient *core, const QString &path, const QString &inbox, QWidget *parent = nullptr);

Q_SIGNALS:
    /// The PDF was rewritten (turned pages): the preview must reload it.
    void fileChanged(const QString &path);
    /// A new file appeared in the Inbox.
    void extracted(const QString &path);

private:
    void load();
    void renderNext();
    void rotate(int degrees);
    void extract();
    void moveSelected(int delta);
    void removeSelected();
    void saveArranged();
    void runRotate(int degrees, const QString &pagesText, const QString &copy, const QString &password);
    QString selectedPages() const;
    void updateButtons();

    CoreClient *m_core;
    QString m_path;
    QString m_inbox;
    QString m_password;
    QPdfDocument *m_document;
    QListWidget *m_list;
    QLabel *m_status;
    QPushButton *m_left;
    QPushButton *m_right;
    QPushButton *m_half;
    QPushButton *m_extract;
    QPushButton *m_before;
    QPushButton *m_after;
    QPushButton *m_remove;
    QPushButton *m_saveArranged;
    QTimer *m_renderTimer;
    int m_nextToRender = 0;
    int m_renderGeneration = 0;
};
