#pragma once

#include <QObject>
#include <QStringList>
#include <functional>

// Runs anaquel-core (the .NET program that owns the indexes, rules, feeds, AI…) and hands back what it printed.
// The shell never reads an index or a config file itself: everything goes through the core, so Windows and Linux share one behaviour.
class QProcess;

class CoreClient : public QObject
{
    Q_OBJECT
public:
    explicit CoreClient(QObject *parent = nullptr);

    /// ANAQUEL_CORE, then anaquel-core on the PATH, then ~/.local/bin/anaquel-core.
    QString program() const;

    using Callback = std::function<void(int exitCode, const QByteArray &out, const QByteArray &err)>;

    /// Runs the core without blocking. The callback is not called if \a context was destroyed meanwhile.
    void run(const QStringList &arguments, QObject *context, Callback callback);

    /// Starts the core and hands the process back, for jobs whose output is read as it comes (the progress of an index update).
    /// With  interactive the shell answers the questions of the core (use the default model?); read its errors then with errorsOf().
    QProcess *spawn(const QStringList &arguments, QObject *parent, bool interactive = false);

    /// Everything the process wrote to its error output (including what was read while answering questions).
    static QByteArray errorsOf(QProcess *process);

private:
    void answerQuestions(QProcess *process);
    QString m_program;
    bool m_closing = false;
};
