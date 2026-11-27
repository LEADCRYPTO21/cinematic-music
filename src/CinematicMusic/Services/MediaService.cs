using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CinematicMusic.Core.Imaging;
using CinematicMusic.Core.Media;
using Windows.Media.Control;
using GsmtcManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using GsmtcSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using GsmtcStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace CinematicMusic.Services;

/// <summary>
/// Bridges the Windows Global System Media Transport Controls (GSMTC) to the UI.
/// Works with any app that publishes a media session: Spotify, browsers (YouTube Music,
/// YouTube, SoundCloud...), Media Player, Apple Music, etc.
/// All public state is read/written on the UI thread.
/// </summary>
public sealed class MediaService : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _poll;
    private readonly DispatcherTimer _propsDebounce;
    private readonly Dictionary<string, GsmtcSession> _watched = new(StringComparer.OrdinalIgnoreCase);
    private GsmtcManager? _manager;
    private GsmtcSession? _session;
    private int _artworkVersion;
    private DateTime _lastArtworkRetry;

    public MediaService(Dispatcher ui)
    {
        _ui = ui;
        _poll = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(1000) };
        _poll.Tick += async (_, _) => await PollAsync();
        _propsDebounce = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromMilliseconds(150) };
        _propsDebounce.Tick += async (_, _) =>
        {
            _propsDebounce.Stop();
            await RefreshPropertiesAsync();
        };
    }

    public TrackInfo Track { get; private set; } = TrackInfo.Empty;
    public BitmapSource? Artwork { get; private set; }
    public (Rgb Primary, Rgb Secondary)? ArtworkPalette { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool HasSession => _session != null;
    public bool CanPlayPause { get; private set; }
    public bool CanNext { get; private set; }
    public bool CanPrevious { get; private set; }
    public bool CanSeek { get; private set; }
    public bool CanShuffle { get; private set; }
    public bool CanRepeat { get; private set; }
    public bool IsShuffle { get; private set; }

    /// <summary>0 = off, 1 = repeat track, 2 = repeat list.</summary>
    public int RepeatMode { get; private set; }

    /// <summary>False when the app does not publish timeline data; position is then estimated locally.</summary>
    public bool HasTimeline { get; private set; }

    public PlaybackClock Clock { get; } = new();
    public TimeSpan Duration => Clock.Duration;
    public TimeSpan Position => Clock.GetPosition(DateTimeOffset.Now);

    /// <summary>Substring of a source app id to prefer (e.g. "spotify"); empty = automatic.</summary>
    public string PreferredSource { get; set; } = string.Empty;

    public string? SourceAppId => _session?.SourceAppUserModelId;

    public event EventHandler? TrackChanged;
    public event EventHandler? ArtworkChanged;
    public event EventHandler? PlaybackStateChanged;
    public event EventHandler? TimelineChanged;

    public async Task InitializeAsync()
    {
        try
        {
            _manager = await GsmtcManager.RequestAsync();
        }
        catch (Exception ex)
        {
            Log.Error("GSMTC unavailable", ex);
            return;
        }

        _manager.SessionsChanged += (_, _) => _ui.InvokeAsync(SelectSessionAsync);
        _manager.CurrentSessionChanged += (_, _) => _ui.InvokeAsync(SelectSessionAsync);
        await SelectSessionAsync();
        _poll.Start();
    }

    public IReadOnlyList<string> GetSourceApps()
    {
        try
        {
            return _manager?.GetSessions().Select(s => s.SourceAppUserModelId).Distinct().ToList() ?? new List<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    // ------------------------------------------------------------------ transport controls

    public async Task TogglePlayPauseAsync()
    {
        if (_session is null) return;
        try
        {
            var ok = await _session.TryTogglePlayPauseAsync();
            if (!ok)
            {
                // Some apps only implement explicit Play/Pause.
                ok = IsPlaying ? await _session.TryPauseAsync() : await _session.TryPlayAsync();
            }
            if (ok)
            {
                IsPlaying = !IsPlaying;
                Clock.SetPlaying(IsPlaying, DateTimeOffset.Now);
                PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) { Log.Error("Play/pause failed", ex); }
    }

    public async Task NextAsync()
    {
        if (_session is null) return;
        try { await _session.TrySkipNextAsync(); } catch (Exception ex) { Log.Error("Next failed", ex); }
    }

    public async Task PreviousAsync()
    {
        if (_session is null) return;
        try { await _session.TrySkipPreviousAsync(); } catch (Exception ex) { Log.Error("Previous failed", ex); }
    }

    public async Task ToggleShuffleAsync()
    {
        if (_session is null || !CanShuffle) return;
        try
        {
            if (await _session.TryChangeShuffleActiveAsync(!IsShuffle))
            {
                IsShuffle = !IsShuffle;
                PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) { Log.Error("Shuffle failed", ex); }
    }

    /// <summary>Cycles off → list → track → off, like most players.</summary>
    public async Task CycleRepeatAsync()
    {
        if (_session is null || !CanRepeat) return;
        var next = RepeatMode switch { 0 => 2, 2 => 1, _ => 0 };
        var mode = next switch
        {
            1 => global::Windows.Media.MediaPlaybackAutoRepeatMode.Track,
            2 => global::Windows.Media.MediaPlaybackAutoRepeatMode.List,
            _ => global::Windows.Media.MediaPlaybackAutoRepeatMode.None,
        };
        try
        {
            if (await _session.TryChangeAutoRepeatModeAsync(mode))
            {
                RepeatMode = next;
                PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) { Log.Error("Repeat failed", ex); }
    }

    public async Task<bool> SeekAsync(TimeSpan position)
    {
        if (_session is null || !CanSeek) return false;
        if (Duration > TimeSpan.Zero && position > Duration) position = Duration - TimeSpan.FromMilliseconds(500);
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        try
        {
            var start = _session.GetTimelineProperties().StartTime;
            var ok = await _session.TryChangePlaybackPositionAsync((start + position).Ticks);
            if (ok)
            {
                Clock.Reset(position, DateTimeOffset.Now, IsPlaying);
                TimelineChanged?.Invoke(this, EventArgs.Empty);
            }
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error("Seek failed", ex);
            return false;
        }
    }

    // ------------------------------------------------------------------ session selection

    private async Task SelectSessionAsync()
    {
        if (_manager is null) return;
        IReadOnlyList<GsmtcSession> sessions;
        try { sessions = _manager.GetSessions(); }
        catch { sessions = Array.Empty<GsmtcSession>(); }

        // Watch every session so we notice when another app starts playing.
        foreach (var s in sessions)
        {
            var id = SafeId(s);
            if (id.Length > 0 && _watched.TryAdd(id, s))
                s.PlaybackInfoChanged += OnAnyPlaybackInfoChanged;
        }
        foreach (var gone in _watched.Where(w => !sessions.Any(s => string.Equals(SafeId(s), w.Key, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            try { gone.Value.PlaybackInfoChanged -= OnAnyPlaybackInfoChanged; } catch { }
            _watched.Remove(gone.Key);
        }

        var chosen = ChooseSession(sessions);
        if (!Same(chosen, _session))
            await AttachAsync(chosen);
    }

    private static string SafeId(GsmtcSession? s)
    {
        try { return s?.SourceAppUserModelId ?? string.Empty; }
        catch { return string.Empty; }
    }

    /// <summary>WinRT may hand out distinct wrappers for one session; compare by app id.</summary>
    private static bool Same(GsmtcSession? a, GsmtcSession? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return ReferenceEquals(a, b) || string.Equals(SafeId(a), SafeId(b), StringComparison.OrdinalIgnoreCase);
    }

    private GsmtcSession? ChooseSession(IReadOnlyList<GsmtcSession> sessions)
    {
        if (sessions.Count == 0) return null;

        static bool Playing(GsmtcSession s)
        {
            try { return s.GetPlaybackInfo()?.PlaybackStatus == GsmtcStatus.Playing; }
            catch { return false; }
        }

        if (!string.IsNullOrWhiteSpace(PreferredSource))
        {
            var preferred = sessions.FirstOrDefault(s =>
                s.SourceAppUserModelId.Contains(PreferredSource, StringComparison.OrdinalIgnoreCase));
            if (preferred != null) return preferred;
        }

        // Stick with the current session while it is still playing (avoid flip-flopping).
        if (_session != null && sessions.Any(x => Same(x, _session)) && Playing(_session)) return _session;

        GsmtcSession? current = null;
        try { current = _manager?.GetCurrentSession(); } catch { }
        if (current != null && Playing(current)) return current;

        var anyPlaying = sessions.FirstOrDefault(Playing);
        if (anyPlaying != null) return anyPlaying;

        if (_session != null && sessions.Any(x => Same(x, _session))) return _session;
        return current ?? sessions[0];
    }

    private async Task AttachAsync(GsmtcSession? session)
    {
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _session.TimelinePropertiesChanged -= OnTimelineChanged;
        }

        _session = session;
        Log.Info($"Media session: {session?.SourceAppUserModelId ?? "(none)"}");

        if (_session is null)
        {
            SetTrack(TrackInfo.Empty);
            SetArtwork(null, null);
            IsPlaying = false;
            Clock.SetPlaying(false, DateTimeOffset.Now);
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
        _session.TimelinePropertiesChanged += OnTimelineChanged;
        await RefreshPropertiesAsync();
        RefreshPlaybackInfo();
        RefreshTimeline();
    }

    private void OnAnyPlaybackInfoChanged(GsmtcSession sender, PlaybackInfoChangedEventArgs args) =>
        _ui.InvokeAsync(async () =>
        {
            if (Same(sender, _session)) RefreshPlaybackInfo();
            else await SelectSessionAsync(); // maybe another app started playing
        });

    private void OnMediaPropertiesChanged(GsmtcSession sender, MediaPropertiesChangedEventArgs args) =>
        _ui.InvokeAsync(() =>
        {
            if (!Same(sender, _session)) return;
            _propsDebounce.Stop();
            _propsDebounce.Start();
        });

    private void OnTimelineChanged(GsmtcSession sender, TimelinePropertiesChangedEventArgs args) =>
        _ui.InvokeAsync(() =>
        {
            if (Same(sender, _session)) RefreshTimeline();
        });

    private async Task PollAsync()
    {
        if (_manager is null) return;
        // Events are not 100 % reliable across apps; a light poll keeps everything honest.
        await SelectSessionAsync();
        if (_session is null) return;
        RefreshPlaybackInfo();
        RefreshTimeline();
        if (!Track.IsEmpty && Artwork is null && DateTime.UtcNow - _lastArtworkRetry > TimeSpan.FromSeconds(3))
        {
            _lastArtworkRetry = DateTime.UtcNow;
            await RefreshPropertiesAsync();
        }
    }

    // ------------------------------------------------------------------ state refresh

    private async Task RefreshPropertiesAsync()
    {
        var session = _session;
        if (session is null) return;
        GlobalSystemMediaTransportControlsSessionMediaProperties? props;
        try { props = await session.TryGetMediaPropertiesAsync(); }
        catch (Exception ex)
        {
            Log.Error("Reading media properties failed", ex);
            return;
        }
        if (props is null || !Same(session, _session)) return;

        var artist = !string.IsNullOrWhiteSpace(props.Artist) ? props.Artist : props.AlbumArtist ?? string.Empty;
        var track = new TrackInfo(props.Title ?? string.Empty, artist ?? string.Empty, props.AlbumTitle ?? string.Empty,
            Clock.Duration, session.SourceAppUserModelId);

        var changed = track.Identity != Track.Identity;
        if (changed)
        {
            SetTrack(track);
            if (!HasTimeline) Clock.Reset(TimeSpan.Zero, DateTimeOffset.Now, IsPlaying);
        }

        var version = ++_artworkVersion;
        if (props.Thumbnail is null)
        {
            if (changed) SetArtwork(null, null);
            return;
        }

        try
        {
            var (image, palette) = await LoadArtworkAsync(props.Thumbnail);
            if (version != _artworkVersion || !Same(session, _session)) return;
            SetArtwork(image, palette);
        }
        catch (Exception ex)
        {
            Log.Error("Artwork load failed", ex);
            if (changed) SetArtwork(null, null);
        }
    }

    private void RefreshPlaybackInfo()
    {
        if (_session is null) return;
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? info;
        try { info = _session.GetPlaybackInfo(); }
        catch { return; }
        if (info is null) return;

        var playing = info.PlaybackStatus == GsmtcStatus.Playing;
        var c = info.Controls;
        var shuffle = info.IsShuffleActive ?? false;
        var repeat = info.AutoRepeatMode switch
        {
            global::Windows.Media.MediaPlaybackAutoRepeatMode.Track => 1,
            global::Windows.Media.MediaPlaybackAutoRepeatMode.List => 2,
            _ => 0,
        };
        var changed = playing != IsPlaying || shuffle != IsShuffle || repeat != RepeatMode ||
                      CanShuffle != c.IsShuffleEnabled || CanRepeat != c.IsRepeatEnabled ||
                      CanPlayPause != (c.IsPlayPauseToggleEnabled || c.IsPlayEnabled || c.IsPauseEnabled) ||
                      CanNext != c.IsNextEnabled || CanPrevious != c.IsPreviousEnabled ||
                      CanSeek != (c.IsPlaybackPositionEnabled && HasTimeline);

        IsPlaying = playing;
        IsShuffle = shuffle;
        RepeatMode = repeat;
        CanShuffle = c.IsShuffleEnabled;
        CanRepeat = c.IsRepeatEnabled;
        CanPlayPause = c.IsPlayPauseToggleEnabled || c.IsPlayEnabled || c.IsPauseEnabled;
        CanNext = c.IsNextEnabled;
        CanPrevious = c.IsPreviousEnabled;
        CanSeek = c.IsPlaybackPositionEnabled && HasTimeline;
        Clock.SetPlaying(playing, DateTimeOffset.Now);

        if (changed) PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshTimeline()
    {
        if (_session is null) return;
        GlobalSystemMediaTransportControlsSessionTimelineProperties? tl;
        double rate = 1;
        try
        {
            tl = _session.GetTimelineProperties();
            rate = _session.GetPlaybackInfo()?.PlaybackRate ?? 1;
        }
        catch { return; }
        if (tl is null) return;

        var duration = tl.EndTime - tl.StartTime;
        var hasTimeline = duration > TimeSpan.Zero;
        if (hasTimeline != HasTimeline)
        {
            HasTimeline = hasTimeline;
            RefreshPlaybackInfo();
        }
        if (!hasTimeline) return;

        if (Clock.Duration != duration)
        {
            Clock.Duration = duration;
            if (Track.Duration != duration && !Track.IsEmpty)
                Track = Track with { Duration = duration }; // identity unchanged; lyrics matching can use it
        }

        var position = tl.Position - tl.StartTime;
        var reportedAt = tl.LastUpdatedTime;
        // Ignore stale snapshots (some apps never refresh LastUpdatedTime while paused).
        if (reportedAt.Year < 2000) reportedAt = DateTimeOffset.Now;
        Clock.Sync(position, reportedAt, IsPlaying, rate, DateTimeOffset.Now);
        TimelineChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetTrack(TrackInfo track)
    {
        Track = track;
        if (track.IsEmpty) Clock.Duration = TimeSpan.Zero;
        TrackChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetArtwork(BitmapSource? image, (Rgb, Rgb)? palette)
    {
        Artwork = image;
        ArtworkPalette = palette;
        ArtworkChanged?.Invoke(this, EventArgs.Empty);
    }

    private static async Task<(BitmapSource Image, (Rgb, Rgb) Palette)> LoadArtworkAsync(global::Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        using var ras = await reference.OpenReadAsync();
        using var src = ras.AsStreamForRead();
        var buffer = new MemoryStream();
        await src.CopyToAsync(buffer);
        var bytes = buffer.ToArray();

        // Decode off the UI thread; frozen bitmaps can cross threads.
        return await Task.Run(() =>
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(bytes);
            image.EndInit();
            image.Freeze();

            BitmapSource cropped = CropSpotifyLetterbox(image);

            var small = new TransformedBitmap(cropped, new ScaleTransform(64.0 / cropped.PixelWidth, 64.0 / cropped.PixelHeight));
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            var stride = bgra.PixelWidth * 4;
            var pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            var palette = PaletteExtractor.Extract(pixels, bgra.PixelWidth, bgra.PixelHeight, stride);
            return (cropped, palette);
        });
    }

    /// <summary>
    /// Spotify's GSMTC thumbnail is 300×300 but some apps (and browsers for YouTube) publish
    /// 16:9 frames with black bars or a centered square; crop to the centered square.
    /// </summary>
    private static BitmapSource CropSpotifyLetterbox(BitmapSource image)
    {
        var w = image.PixelWidth;
        var h = image.PixelHeight;
        if (w == h || w <= 0 || h <= 0) return image;
        var side = Math.Min(w, h);
        var rect = new System.Windows.Int32Rect((w - side) / 2, (h - side) / 2, side, side);
        var crop = new CroppedBitmap(image, rect);
        crop.Freeze();
        return crop;
    }

    public void Dispose()
    {
        _poll.Stop();
        foreach (var s in _watched.Values)
        {
            try { s.PlaybackInfoChanged -= OnAnyPlaybackInfoChanged; } catch { }
        }
        _watched.Clear();
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            _session.TimelinePropertiesChanged -= OnTimelineChanged;
        }
    }
}
