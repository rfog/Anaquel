#pragma once

#include <QJsonObject>
#include <QListWidget>

/// The hits of a search as a list: name, folder and the matching fragment with the matches in bold.
class SearchResults : public QListWidget
{
    Q_OBJECT
public:
    explicit SearchResults(QWidget *parent = nullptr);

    /// \a reply is the object printed by anaquel-core search --json.
    void setResults(const QJsonObject &reply);

    QStringList terms() const { return m_terms; }

    /// The files selected in the list (several can be, to move or copy them), and the one in focus.
    QStringList selectedPaths() const;
    QString currentPath() const;

    /// Dims the hits whose file was moved away, and focuses the next one that is still there (what «mover y siguiente» does in a folder).
    void markGone(const QStringList &paths);

protected:
    QStringList mimeTypes() const override;
    QMimeData *mimeData(const QList<QListWidgetItem *> &items) const override;
    void resizeEvent(QResizeEvent *event) override;

Q_SIGNALS:
    void fileChosen(const QString &path);
    void fileOpened(const QString &path);

private:
    void relayout();

    QStringList m_terms;
};
