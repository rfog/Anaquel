#include "AudioNoteDialog.h"

#include <QAudioDevice>
#include <QAudioFormat>
#include <QAudioSource>
#include <QCloseEvent>
#include <QDateTime>
#include <QDir>
#include <QHBoxLayout>
#include <QLabel>
#include <QMediaDevices>
#include <QProgressBar>
#include <QPushButton>
#include <QSaveFile>
#include <QTimer>
#include <QVBoxLayout>
#include <cmath>

namespace
{
constexpr int SampleRate = 16000;
}

AudioNoteDialog::AudioNoteDialog(const QString &inbox, QWidget *parent)
    : QDialog(parent)
    , m_inbox(inbox)
{
    setWindowTitle(QStringLiteral("Nota de audio"));
    setAttribute(Qt::WA_DeleteOnClose);
    resize(360, 150);
    auto *layout = new QVBoxLayout(this);
    m_time = new QLabel(QStringLiteral("0:00"), this);
    QFont big = m_time->font();
    big.setPointSize(big.pointSize() + 12);
    m_time->setFont(big);
    m_time->setAlignment(Qt::AlignCenter);
    layout->addWidget(m_time);
    m_level = new QProgressBar(this);
    m_level->setRange(0, 100);
    m_level->setTextVisible(false);
    layout->addWidget(m_level);
    m_hint = new QLabel(QStringLiteral("Grabando… al cerrar la ventana se guarda en el Inbox."), this);
    m_hint->setWordWrap(true);
    layout->addWidget(m_hint);
    auto *buttons = new QHBoxLayout;
    auto *discard = new QPushButton(QIcon::fromTheme(QStringLiteral("edit-delete")), QStringLiteral("Descartar"), this);
    auto *finish = new QPushButton(QIcon::fromTheme(QStringLiteral("document-save")), QStringLiteral("Guardar"), this);
    finish->setDefault(true);
    buttons->addWidget(discard);
    buttons->addStretch();
    buttons->addWidget(finish);
    layout->addLayout(buttons);
    connect(discard, &QPushButton::clicked, this, [this] { m_discard = true; close(); });
    connect(finish, &QPushButton::clicked, this, &QWidget::close);

    QAudioFormat format;
    format.setSampleRate(SampleRate);
    format.setChannelCount(1);
    format.setSampleFormat(QAudioFormat::Int16);
    const QAudioDevice input = QMediaDevices::defaultAudioInput();
    if (input.isNull()) {
        m_hint->setText(QStringLiteral("No hay ningún micrófono disponible."));
        finish->setEnabled(false);
        return;
    }
    m_source = new QAudioSource(input, format, this);
    m_device = m_source->start();
    if (!m_device) {
        m_hint->setText(QStringLiteral("No se pudo abrir el micrófono (¿permisos o PipeWire?)."));
        return;
    }
    connect(m_device, &QIODevice::readyRead, this, &AudioNoteDialog::readAudio);
    m_clock.start();
    m_tick = new QTimer(this);
    connect(m_tick, &QTimer::timeout, this, [this] {
        const int seconds = int(m_clock.elapsed() / 1000);
        m_time->setText(QStringLiteral("%1:%2").arg(seconds / 60).arg(seconds % 60, 2, 10, QLatin1Char('0')));
        if (seconds >= 3 && !m_heardSomething) {
            m_hint->setText(QStringLiteral("⚠ No llega señal del micrófono: revisa que no esté silenciado ni que falten permisos."));
        }
    });
    m_tick->start(250);
}

AudioNoteDialog::~AudioNoteDialog()
{
    if (m_source) {
        m_source->stop();
    }
}

void AudioNoteDialog::readAudio()
{
    const QByteArray chunk = m_device->readAll();
    m_data += chunk;
    const qint16 *samples = reinterpret_cast<const qint16 *>(chunk.constData());
    const int count = int(chunk.size() / 2);
    double sum = 0;
    for (int i = 0; i < count; ++i) {
        sum += double(samples[i]) * samples[i];
    }
    const double rms = count > 0 ? std::sqrt(sum / count) / 32768.0 : 0;
    m_level->setValue(qBound(0, int(std::sqrt(rms) * 140), 100));
    if (rms > 0.002) {
        m_heardSomething = true;
    }
}

/// A WAV with the RIFF header written by hand (PCM, mono, 16 bit): what Whisper and every player read.
bool AudioNoteDialog::saveWav()
{
    if (m_data.size() < SampleRate * 2) {
        return false; // less than a second
    }
    QDir().mkpath(m_inbox);
    const QString stem = QStringLiteral("NotaAudio - ") + QDateTime::currentDateTime().toString(QStringLiteral("yyyy-MM-dd HH.mm.ss"));
    QString path = QDir(m_inbox).filePath(stem + QStringLiteral(".wav"));
    for (int n = 2; QFile::exists(path); ++n) {
        path = QDir(m_inbox).filePath(QStringLiteral("%1 (%2).wav").arg(stem).arg(n));
    }
    auto le32 = [](quint32 v) { return QByteArray(reinterpret_cast<const char *>(&v), 4); };
    auto le16 = [](quint16 v) { return QByteArray(reinterpret_cast<const char *>(&v), 2); };
    QByteArray header;
    header += "RIFF" + le32(36 + quint32(m_data.size())) + "WAVEfmt " + le32(16) + le16(1) + le16(1) + le32(SampleRate) + le32(SampleRate * 2) + le16(2) + le16(16) + "data" + le32(quint32(m_data.size()));
    QSaveFile file(path);
    if (!file.open(QIODevice::WriteOnly) || file.write(header) != header.size() || file.write(m_data) != m_data.size() || !file.commit()) {
        return false;
    }
    Q_EMIT saved(path);
    return true;
}

void AudioNoteDialog::closeEvent(QCloseEvent *event)
{
    if (!m_done) {
        m_done = true;
        if (m_source) {
            m_source->stop();
        }
        if (!m_discard && !m_data.isEmpty()) {
            saveWav();
        }
    }
    QDialog::closeEvent(event);
}
