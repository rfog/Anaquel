#pragma once

#include <QByteArray>
#include <QDialog>
#include <QElapsedTimer>

class QAudioSource;
class QIODevice;
class QLabel;
class QProgressBar;
class QTimer;

/// «Nota de audio»: records the microphone (16 kHz, mono, 16 bits, like the Windows app) and, when the window is closed, saves
/// «NotaAudio - AAAA-MM-DD HH.mm.ss.wav» in the Inbox. «Descartar» throws it away; less than a second is not kept.
class AudioNoteDialog : public QDialog
{
    Q_OBJECT
public:
    AudioNoteDialog(const QString &inbox, QWidget *parent = nullptr);
    ~AudioNoteDialog() override;

Q_SIGNALS:
    void saved(const QString &path);

protected:
    void closeEvent(QCloseEvent *event) override;

private:
    void readAudio();
    bool saveWav();

    QString m_inbox;
    QAudioSource *m_source = nullptr;
    QIODevice *m_device = nullptr;
    QByteArray m_data;
    QLabel *m_time;
    QLabel *m_hint;
    QProgressBar *m_level;
    QTimer *m_tick;
    QElapsedTimer m_clock;
    bool m_discard = false;
    bool m_heardSomething = false;
    bool m_done = false;
};
