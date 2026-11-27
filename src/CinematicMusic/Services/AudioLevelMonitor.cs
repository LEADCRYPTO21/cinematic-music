using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CinematicMusic.Services;

/// <summary>
/// Measures the loudness of whatever is playing (WASAPI loopback on the default output device)
/// so the lighting can breathe with the music. Read-only: no audio is recorded or stored.
/// </summary>
public sealed class AudioLevelMonitor : IDisposable
{
    private WasapiLoopbackCapture? _capture;
    private volatile float _level;
    private float _peakHold = 0.05f;
    private bool _enabled;

    private long _lastDataTicks;

    /// <summary>Smoothed, auto-normalized loudness 0..1 (0 when nothing has played for a moment).</summary>
    public float Level =>
        Environment.TickCount64 - Interlocked.Read(ref _lastDataTicks) > 250 ? 0f : _level;

    public bool IsRunning => _capture != null;

    public void SetEnabled(bool enabled)
    {
        if (enabled == _enabled) return;
        _enabled = enabled;
        if (enabled) Start();
        else Stop();
    }

    /// <summary>Restart after the default device changed (headphones plugged in, etc).</summary>
    public void Restart()
    {
        if (!_enabled) return;
        Stop();
        Start();
    }

    private void Start()
    {
        try
        {
            _capture = new WasapiLoopbackCapture();
            _capture.DataAvailable += OnData;
            _capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) Log.Error("Loopback capture stopped", e.Exception);
            };
            _capture.StartRecording();
        }
        catch (Exception ex)
        {
            Log.Error("Audio-reactive lighting unavailable", ex);
            _capture = null;
        }
    }

    private void Stop()
    {
        var c = _capture;
        _capture = null;
        if (c is null) return;
        try
        {
            c.DataAvailable -= OnData;
            c.StopRecording();
            c.Dispose();
        }
        catch { }
        _level = 0;
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        var capture = _capture;
        if (capture is null || e.BytesRecorded == 0) return;
        var format = capture.WaveFormat;
        double sum = 0;
        int count = 0;

        if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
        {
            for (var i = 0; i + 3 < e.BytesRecorded; i += 4)
            {
                var v = BitConverter.ToSingle(e.Buffer, i);
                sum += v * v;
                count++;
            }
        }
        else if (format.BitsPerSample == 16)
        {
            for (var i = 0; i + 1 < e.BytesRecorded; i += 2)
            {
                var v = BitConverter.ToInt16(e.Buffer, i) / 32768.0;
                sum += v * v;
                count++;
            }
        }
        if (count == 0) return;

        Interlocked.Exchange(ref _lastDataTicks, Environment.TickCount64);
        var rms = (float)Math.Sqrt(sum / count);
        // Auto-gain: track a slowly decaying peak so quiet and loud songs both animate nicely.
        _peakHold = Math.Max(rms, _peakHold * 0.9985f);
        var normalized = Math.Clamp(rms / Math.Max(0.02f, _peakHold), 0f, 1f);
        // Fast attack, slow release.
        var current = _level;
        _level = normalized > current ? current + (normalized - current) * 0.6f : current + (normalized - current) * 0.12f;
    }

    public void Dispose() => Stop();
}
