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
    // Polling and debouncing use thread-pool timers (not DispatcherTimers): they keep firing on
    // schedule even when the windows are idle/unfocused, and only post results to the UI thread.
    private System.Threading.Timer? _poll;
    private int _pollBusy;
    private int _propsEventCounter;
    private string? _lastSpotifyTitle;
    private DateTimeOffset _ignoreTimelineUpTo;      // snapshots at/before this belong to the previous song
    private DateTimeOffset _lastTimelineStamp;
    private DateTimeOffset _externalSyncUntil;      // a precise position from Spotify's API is in use
    private readonly Dictionary<string, GsmtcSession> _watched = new(StringComparer.OrdinalIgnoreCase);
    private GsmtcManager? _manager;
    private GsmtcSession? _session;
    private int _artworkVersion;
    private DateTime _lastArtworkRetry;

    public MediaService(Dispatcher ui)
    {
        _ui = ui;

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
            // Created on a thread-pool (MTA) thread so its events never depend on the UI thread's message pump.
            _manager = await Task.Run(async () => await GsmtcManager.RequestAsync());
        }
        catch (Exception ex)
        {
            Log.Error("GSMTC unavailable", ex);
            return;
        }

        _manager.SessionsChanged += (_, _) => _ui.InvokeAsync(SelectSessionAsync);
        _manager.CurrentSessionChanged += (_, _) => _ui.InvokeAsync(SelectSessionAsync);
        await SelectSessionAsync();
        _poll = new System.Threading.Timer(_ => OnPollTick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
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
        await RefreshPropertiesAsync(forceArtwork: true);
        RefreshPlaybackInfo();
        RefreshTimeline();
    }

    private void OnAnyPlaybackInfoChanged(GsmtcSession sender, PlaybackInfoChangedEventArgs args) =>
        _ui.InvokeAsync(async () =>
        {
            if (Same(sender, _session)) RefreshPlaybackInfo();
            else await SelectSessionAsync(); // maybe another app started playing
        });

    private void OnMediaPropertiesChanged(GsmtcSession sender, MediaPropertiesChangedEventArgs args)
    {
        // Coalesce bursts (apps often send title, then artist, then artwork) without a DispatcherTimer.
        var ticket = Interlocked.Increment(ref _propsEventCounter);
        _ = Task.Delay(150).ContinueWith(_ =>
        {
            if (ticket != Volatile.Read(ref _propsEventCounter)) return;
            _ui.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
            {
                if (Same(sender, _session)) await RefreshPropertiesAsync(forceArtwork: true);
            }));
        }, TaskScheduler.Default);
    }

    private void OnPollTick()
    {
        if (Interlocked.Exchange(ref _pollBusy, 1) == 1) return; // previous poll still running
        string? spotifyTitle = null;
        try { spotifyTitle = SpotifyWindow.GetNowPlayingTitle(); } catch { }
        _ui.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
        {
            try { await PollAsync(spotifyTitle); }
            catch (Exception ex) { Log.Error("Poll failed", ex); }
            finally { Interlocked.Exchange(ref _pollBusy, 0); }
        }));
    }

    private void OnTimelineChanged(GsmtcSession sender, TimelinePropertiesChangedEventArgs args) =>
        _ui.InvokeAsync(() =>
        {
            if (Same(sender, _session)) RefreshTimeline();
        });

    private async Task PollAsync(string? spotifyTitle)
    {
        if (_manager is null) return;

        // Spotify's window title changes the instant a new song starts; use it as a trigger.
        var spotifyChanged = spotifyTitle != null && spotifyTitle != _lastSpotifyTitle;
        if (spotifyTitle != _lastSpotifyTitle)
        {
            if (spotifyTitle != null) Log.Info($"Spotify window: {spotifyTitle}");
            _lastSpotifyTitle = spotifyTitle;
        }

        // Events are not 100 % reliable across apps; a light poll keeps everything honest.
        await SelectSessionAsync();
        if (_session is null)
        {
            if (spotifyChanged) ApplySpotifyFallback(spotifyTitle!);
            return;
        }
        RefreshPlaybackInfo();
        RefreshTimeline();

        // Don't rely on MediaPropertiesChanged alone (Spotify and some browsers skip it, notably
        // when a song ends and the next one starts by itself): check the actual song every second.
        var retryArtwork = !Track.IsEmpty && Artwork is null && DateTime.UtcNow - _lastArtworkRetry > TimeSpan.FromSeconds(3);
        if (retryArtwork) _lastArtworkRetry = DateTime.UtcNow;
        await RefreshPropertiesAsync(forceArtwork: retryArtwork || spotifyChanged, fresh: spotifyChanged);

        if (spotifyChanged)
        {
            // The media session sometimes lags behind (or keeps serving the old song): if it still
            // disagrees with Spotify's own window, trust Spotify and keep re-checking the session.
            if (IsSpotifySession && !MatchesSpotifyTitle(Track, spotifyTitle!)) ApplySpotifyFallback(spotifyTitle!);
            foreach (var delay in new[] { 800, 2000, 4500 })
            {
                _ = Task.Delay(delay).ContinueWith(_ => _ui.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
                {
                    if (_lastSpotifyTitle == spotifyTitle) await RefreshPropertiesAsync(forceArtwork: true, fresh: true);
                })), TaskScheduler.Default);
            }
        }
    }

    /// <summary>
    /// Precise position measured directly from Spotify (network delay already compensated).
    /// Takes priority over the media session's timeline for a few seconds.
    /// </summary>
    public void ApplyExternalPosition(TimeSpan position, bool playing, TimeSpan duration)
    {
        var now = DateTimeOffset.Now;
        if (duration > TimeSpan.Zero) Clock.Duration = duration;
        Clock.Sync(position, now, playing, 1.0, now);
        if (playing != IsPlaying)
        {
            IsPlaying = playing;
            PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
        }
        _externalSyncUntil = now + TimeSpan.FromSeconds(8);
        TimelineChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool IsSpotifySession =>
        _session is null || TrackInfo.FriendlyAppName(SafeId(_session)) == "Spotify";

    private static bool MatchesSpotifyTitle(TrackInfo track, string windowTitle)
    {
        if (track.IsEmpty) return false;
        var (_, title) = SpotifyWindow.Split(windowTitle);
        return Core.Lyrics.TrackQueryNormalizer.Similarity(track.Title, title) >= 0.8;
    }

    /// <summary>Show the song from Spotify's window title right away; the session fills in art/album later.</summary>
    private void ApplySpotifyFallback(string windowTitle)
    {
        var (artist, title) = SpotifyWindow.Split(windowTitle);
        var track = new TrackInfo(title, artist, string.Empty, TimeSpan.Zero, _session is null ? "Spotify.exe" : SafeId(_session));
        if (track.Identity == Track.Identity) return;
        Log.Info($"Track (from Spotify window, media session lagging): {artist} - {title}");

        // The new song just started: restart the clock and ignore stale timeline snapshots of the
        // previous song until the session reports a fresh one.
        var now = DateTimeOffset.Now;
        _ignoreTimelineUpTo = _lastTimelineStamp;
        Clock.Duration = TimeSpan.Zero;
        // We notice the title within ~1 s (0.5 s on average) of the song starting.
        Clock.Reset(TimeSpan.FromMilliseconds(500), now, playing: true);
        IsPlaying = true;
        SetTrack(track);
        SetArtwork(null, null);
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ state refresh

    /// <summary>
    /// Reads title/artist/album; raises TrackChanged when the song changed. Artwork is reloaded only
    /// on a song change or when <paramref name="forceArtwork"/> (so polling doesn't flicker the cover).
    /// </summary>
    private async Task RefreshPropertiesAsync(bool forceArtwork, bool fresh = false)
    {
        var session = _session;
        if (session is null) return;
        var manager = _manager;
        GlobalSystemMediaTransportControlsSessionMediaProperties? props;
        try
        {
            props = await Task.Run(async () =>
            {
                // "fresh": ask the manager for a new session object instead of reusing ours, in case
                // the long-lived one is serving cached data.
                var source = session;
                if (fresh && manager != null)
                {
                    var id = SafeId(session);
                    source = manager.GetSessions().FirstOrDefault(x => string.Equals(SafeId(x), id, StringComparison.OrdinalIgnoreCase)) ?? session;
                }
                return await source.TryGetMediaPropertiesAsync();
            });
        }
        catch (Exception ex)
        {
            Log.Error("Reading media properties failed", ex);
            return;
        }
        if (props is null || !Same(session, _session)) return;

        var artist = !string.IsNullOrWhiteSpace(props.Artist) ? props.Artist : props.AlbumArtist ?? string.Empty;
        var track = new TrackInfo(props.Title ?? string.Empty, artist ?? string.Empty, props.AlbumTitle ?? string.Empty,
            Clock.Duration, session.SourceAppUserModelId);

        // Some apps briefly report an empty title between songs; don't treat that as "stopped".
        if (track.IsEmpty && !Track.IsEmpty && IsPlaying) return;

        // While Spotify's window says a different song, don't let a stale session snapshot win.
        if (IsSpotifySession && _lastSpotifyTitle != null && !MatchesSpotifyTitle(track, _lastSpotifyTitle) && MatchesSpotifyTitle(Track, _lastSpotifyTitle))
            return;

        var changed = track.Identity != Track.Identity;
        if (!changed && !track.IsEmpty && (track.Album != Track.Album))
        {
            // Same song, more details (e.g. album arrived after a Spotify-title fallback).
            Track = track with { Duration = Clock.Duration };
            TrackChanged?.Invoke(this, EventArgs.Empty);
            forceArtwork |= Artwork is null;
        }
        if (changed)
        {
            Log.Info($"Track: {track.Artist} - {track.Title}");
            SetTrack(track);
            if (!HasTimeline) Clock.Reset(TimeSpan.Zero, DateTimeOffset.Now, IsPlaying);
            // Cover art often arrives a moment after the title: look again shortly.
            _ = Task.Delay(1500).ContinueWith(_ => _ui.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
            {
                if (Same(session, _session) && track.Identity == Track.Identity) await RefreshPropertiesAsync(forceArtwork: true);
            })), TaskScheduler.Default);
        }
        else if (!forceArtwork)
        {
            return;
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

        // Snapshot from before a song change we detected ourselves: belongs to the previous song.
        if (_ignoreTimelineUpTo != default && tl.LastUpdatedTime <= _ignoreTimelineUpTo) return;
        // While Spotify's API supplies the exact position, Windows' coarser timeline only updates duration.
        if (DateTimeOffset.Now < _externalSyncUntil)
        {
            var d = tl.EndTime - tl.StartTime;
            if (d > TimeSpan.Zero) Clock.Duration = d;
            return;
        }
        _lastTimelineStamp = tl.LastUpdatedTime;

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
        // Read the thumbnail entirely on the thread pool.
        var bytes = await Task.Run(async () =>
        {
            using var ras = await reference.OpenReadAsync();
            using var src = ras.AsStreamForRead();
            var buffer = new MemoryStream();
            await src.CopyToAsync(buffer);
            return buffer.ToArray();
        });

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
        _poll?.Dispose();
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
