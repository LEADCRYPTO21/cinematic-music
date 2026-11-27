namespace CinematicMusic.Core.Media;

/// <summary>
/// Turns sparse timeline snapshots from the media session into a smooth, monotonic playback position.
/// Media apps (Spotify especially) only report the position every few seconds, so we extrapolate
/// from (position, lastUpdated) and blend corrections in over a short window instead of jumping.
/// </summary>
public sealed class PlaybackClock
{
    private TimeSpan _basePosition;
    private DateTimeOffset _baseTime;
    private TimeSpan _residual;          // predicted - reported at the moment of the last sync
    private DateTimeOffset _residualTime;
    private double _rate = 1.0;

    /// <summary>Corrections smaller than this are blended in; larger ones (seeks) jump immediately.</summary>
    public TimeSpan SnapThreshold { get; set; } = TimeSpan.FromSeconds(1.5);

    public TimeSpan BlendDuration { get; set; } = TimeSpan.FromMilliseconds(600);

    public bool IsPlaying { get; private set; }
    public TimeSpan Duration { get; set; }

    public void Reset(TimeSpan position, DateTimeOffset now, bool playing)
    {
        _basePosition = position;
        _baseTime = now;
        _residual = TimeSpan.Zero;
        IsPlaying = playing;
    }

    /// <summary>Apply a timeline snapshot. <paramref name="reportedAt"/> is when the app measured <paramref name="position"/>.</summary>
    public void Sync(TimeSpan position, DateTimeOffset reportedAt, bool playing, double rate, DateTimeOffset now)
    {
        if (reportedAt > now || reportedAt == default) reportedAt = now;
        var predictedNow = GetPosition(now);

        _rate = rate <= 0 ? 1.0 : rate;
        IsPlaying = playing;
        _basePosition = position;
        _baseTime = reportedAt;

        var reportedNow = Raw(now);
        var diff = predictedNow - reportedNow;
        if (playing && diff.Duration() < SnapThreshold)
        {
            _residual = diff;
            _residualTime = now;
        }
        else
        {
            _residual = TimeSpan.Zero;
        }
    }

    public void SetPlaying(bool playing, DateTimeOffset now)
    {
        if (playing == IsPlaying) return;
        var pos = GetPosition(now);
        _basePosition = pos;
        _baseTime = now;
        _residual = TimeSpan.Zero;
        IsPlaying = playing;
    }

    public TimeSpan GetPosition(DateTimeOffset now)
    {
        var pos = Raw(now);
        if (_residual != TimeSpan.Zero)
        {
            var t = (now - _residualTime).TotalMilliseconds / BlendDuration.TotalMilliseconds;
            if (t >= 1) _residual = TimeSpan.Zero;
            else pos += _residual * (1 - t);
        }
        if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
        if (Duration > TimeSpan.Zero && pos > Duration) pos = Duration;
        return pos;
    }

    private TimeSpan Raw(DateTimeOffset now) =>
        IsPlaying ? _basePosition + (now - _baseTime) * _rate : _basePosition;
}
