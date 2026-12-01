using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CinematicMusic.Controls;
using CinematicMusic.Core.Lyrics;
using CinematicMusic.Core.Settings;
using CinematicMusic.Windows;

namespace CinematicMusic.Services;

public enum LyricsState
{
    Idle,
    Loading,
    Ready,
    NotFound,
    Offline,
}

/// <summary>Central coordinator: owns services, windows, lyrics state and settings.</summary>
public sealed class AppController : IDisposable
{
    private readonly SettingsStore _store;
    private readonly DispatcherTimer _saveDebounce;
    private int _lyricsTicket;
    private readonly DispatcherTimer _idleTimer;
    private readonly LyricsService _lyricsService;
    private readonly AudioLevelMonitor _audio = new();
    private HotkeyService? _hotkeys;
    private TrayService? _tray;
    private PlayerPanel? _playerPanel;
    private LyricsPanel? _lyricsPanel;
    private DisplayWindow? _hostA;   // player (two screens) or everything (one screen)
    private DisplayWindow? _hostB;   // lyrics (two screens)
    private SettingsWindow? _settingsWindow;
    private LibraryWindow? _libraryWindow;
    private CancellationTokenSource? _lyricsCts;
    private string _lyricsTrackIdentity = "\0";
    private string? _userHiddenTrack;
    private DateTime _lastPlaying = DateTime.UtcNow;
    private bool _displaysVisible;
    private int _trackOffsetMs;

    public AppController(Dispatcher dispatcher)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        DataDirectory = Path.Combine(appData, "CinematicMusic");
        var cacheRoot = Path.Combine(localData, "CinematicMusic");
        Log.Initialize(Path.Combine(cacheRoot, "logs"));

        _store = new SettingsStore(Path.Combine(DataDirectory, "settings.json"));
        Settings = _store.Load();

        _lyricsService = new LyricsService(new LyricsCache(Path.Combine(cacheRoot, "lyrics")), new LrcLibClient());
        Media = new MediaService(dispatcher) { PreferredSource = Settings.PreferredSource };
        Volume = new VolumeService();
        Monitors = new MonitorService();
        Spotify = new SpotifyService(dispatcher, DataDirectory);

        _saveDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveDebounce.Tick += (_, _) =>
        {
            _saveDebounce.Stop();
            try { _store.Save(Settings); } catch (Exception ex) { Log.Error("Saving settings failed", ex); }
        };
        _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _idleTimer.Tick += (_, _) => CheckIdle();
    }

    public string DataDirectory { get; }
    public AppSettings Settings { get; private set; }
    public MediaService Media { get; }
    public VolumeService Volume { get; }
    public MonitorService Monitors { get; }
    public SpotifyService Spotify { get; }

    public LyricsDocument? Lyrics { get; private set; }
    public LyricsState LyricsState { get; private set; } = LyricsState.Idle;
    public event EventHandler? LyricsChanged;

    /// <summary>Total lyrics offset in ms (global + this song + the LRC file's own [offset:]).</summary>
    public int TotalOffsetMs => Settings.GlobalLyricsOffsetMs + _trackOffsetMs + (Lyrics?.FileOffsetMs ?? 0);

    /// <summary>Playback position used to drive lyrics. Positive offsets show lyrics earlier.</summary>
    public TimeSpan LyricsPosition => Media.Position + TimeSpan.FromMilliseconds(TotalOffsetMs);

    // ------------------------------------------------------------------ startup

    public async Task StartAsync(bool launchedAtStartup)
    {
        var theme = ThemeManager.Instance;
        theme.Audio = _audio;
        // Note: the animated lighting resources are registered per window (ThemeManager.Register),
        // never in Application.Resources — WPF freezes Freezables stored there, which breaks animation.
        theme.Apply(Settings);

        _tray = new TrayService();
        _tray.ToggleDisplays += (_, _) => ToggleDisplays();
        _tray.PlayPause += async (_, _) => await Media.TogglePlayPauseAsync();
        _tray.Next += async (_, _) => await Media.NextAsync();
        _tray.LoadLrc += async (_, _) => await LoadLrcFileAsync();
        _tray.OpenSettings += (_, _) => OpenSettings();
        _tray.OpenLibrary += (_, _) => OpenLibrary();
        _tray.Exit += (_, _) => Exit();

        _hotkeys = new HotkeyService();
        // If another program already owns a shortcut, quietly use the next free alternative (no popups).
        SettingsHotkey = RegisterFirstFree(OpenSettings, Key.S) ?? "(tray menu)";
        ToggleHotkey = RegisterFirstFree(ToggleDisplays, Key.M) ?? "(tray icon)";
        _tray.SetHotkeys(SettingsHotkey, ToggleHotkey);

        Monitors.MonitorsChanged += (_, _) =>
        {
            Log.Info($"Monitors changed: {string.Join(", ", Monitors.Monitors.Select(m => m.DisplayLabel))}");
            if (_displaysVisible) ArrangeDisplays(activate: false);
            _settingsWindow?.RefreshMonitors();
            _audio.Restart();
        };

        Media.TrackChanged += OnTrackChanged;
        Media.TrackChanged += (_, _) => _ = Spotify.OnTrackChangedAsync(Media.Track);
        Spotify.Initialize(Settings.SpotifyClientId);
        Spotify.StartPreciseSync(Media);
        Media.PlaybackStateChanged += OnPlaybackStateChanged;
        Media.ArtworkChanged += (_, _) => ThemeManager.Instance.SetArtworkPalette(Media.ArtworkPalette);

        // Keep the registry in sync with the saved preference (e.g. after the exe moved).
        if (Settings.LaunchWithWindows != StartupService.IsEnabled() || Settings.LaunchWithWindows)
            StartupService.SetEnabled(Settings.LaunchWithWindows);

        await Media.InitializeAsync();
        _idleTimer.Start();

        var startHidden = launchedAtStartup || Settings.StartInTray;
        if (!startHidden || (Media.IsPlaying && Settings.AutoShowOnPlayback))
            ShowDisplays(activate: !launchedAtStartup);

        Log.Info("Started");
    }

    /// <summary>The global shortcuts actually in use (alternatives when the defaults are taken).</summary>
    public string SettingsHotkey { get; private set; } = "Ctrl+Alt+S";
    public string ToggleHotkey { get; private set; } = "Ctrl+Alt+M";

    private string? RegisterFirstFree(Action action, Key key)
    {
        var candidates = new (ModifierKeys Mods, string Label)[]
        {
            (ModifierKeys.Control | ModifierKeys.Alt, "Ctrl+Alt+"),
            (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, "Ctrl+Alt+Shift+"),
            (ModifierKeys.Windows | ModifierKeys.Alt, "Win+Alt+"),
        };
        foreach (var (mods, label) in candidates)
            if (_hotkeys!.Register(mods, key, action)) return label + key;
        return null;
    }

    // ------------------------------------------------------------------ displays

    public bool DisplaysVisible => _displaysVisible;

    public void ToggleDisplays()
    {
        if (_displaysVisible)
        {
            _userHiddenTrack = Media.Track.Identity;
            HideDisplays();
        }
        else
        {
            _userHiddenTrack = null;
            ShowDisplays(activate: true);
        }
    }

    public void ShowDisplays(bool activate)
    {
        _displaysVisible = true;
        ArrangeDisplays(activate);
        _tray?.SetDisplaysVisible(true);
    }

    /// <summary>Hide to tray (Esc). Music keeps playing.</summary>
    public void HideDisplays()
    {
        _displaysVisible = false;
        _hostA?.Hide();
        _hostB?.Hide();
        ThemeManager.Instance.SetActive(false);
        _tray?.SetDisplaysVisible(false);
    }

    private bool _hideTipShown;

    /// <summary>Explicit "bring it back" (tray, hotkey, relaunching the exe).</summary>
    public void ShowFromUser()
    {
        _userHiddenTrack = null;
        ShowDisplays(activate: true);
    }

    public void UserHide()
    {
        _userHiddenTrack = Media.Track.Identity;
        HideDisplays();
        if (!_hideTipShown)
        {
            _hideTipShown = true;
            _tray?.ShowBalloon("Still running in the tray",
                $"Press {ToggleHotkey}, click the tray icon (look under ^ in the taskbar) or open Cinematic Music again to bring the displays back.");
        }
    }

    /// <summary>True while everything is shown in one window/screen.</summary>
    public bool IsOneScreen { get; private set; }

    /// <summary>
    /// Places the player and lyrics. Two screens: one fullscreen window per monitor.
    /// One screen (single monitor, chosen in settings, or both assigned to the same monitor):
    /// one window, fullscreen or movable/resizable, showing both panels or just one.
    /// </summary>
    public void ArrangeDisplays(bool activate)
    {
        Monitors.Refresh();
        var mons = Monitors.Monitors;
        if (mons.Count == 0) return;
        var s = Settings;
        _playerPanel ??= new PlayerPanel(this);
        _lyricsPanel ??= new LyricsPanel(this);

        var (playerMon, lyricsMon) = Monitors.Resolve(s);
        var sameMonitor = playerMon != null && lyricsMon != null && playerMon.DeviceName == lyricsMon.DeviceName;
        var oneScreen = s.ScreenMode == ScreenMode.OneScreen ||
                        (s.ScreenMode == ScreenMode.Auto && mons.Count == 1) ||
                        sameMonitor;
        IsOneScreen = oneScreen;

        if (oneScreen)
        {
            _hostB?.Hide();
            var monitor = mons.FirstOrDefault(m => string.Equals(m.DeviceName, s.OneScreenMonitor, StringComparison.OrdinalIgnoreCase))
                          ?? (sameMonitor ? playerMon : null)
                          ?? mons.FirstOrDefault(m => m.IsPrimary) ?? mons[0];
            _hostA ??= CreateHost();
            _hostA.SetPanels(_playerPanel, _lyricsPanel, s.OneScreenView, oneScreen: true);
            if (s.OneScreenWindowed) _hostA.ShowWindowed(WindowBoundsFor(monitor), activate);
            else _hostA.ShowFullscreen(monitor.Bounds, activate);
            _hostA.ApplySettings();
            Log.Info($"Arrange: one screen on {monitor.DeviceName}, view={s.OneScreenView}, {(s.OneScreenWindowed ? "window" : "fullscreen")}");
        }
        else
        {
            Log.Info($"Arrange: player={playerMon?.DeviceName ?? "off"} lyrics={lyricsMon?.DeviceName ?? "off"}");
            if (playerMon is null)
            {
                _hostA?.Hide();
            }
            else
            {
                _hostA ??= CreateHost();
                _hostA.SetPanels(_playerPanel, null, OneScreenView.Both, oneScreen: false);
                _hostA.ShowFullscreen(playerMon.Bounds, activate && lyricsMon is null);
                _hostA.ApplySettings();
            }

            if (lyricsMon is null)
            {
                _hostB?.Hide();
            }
            else
            {
                _hostB ??= CreateHost();
                _hostB.SetPanels(null, _lyricsPanel, OneScreenView.Both, oneScreen: false);
                _hostB.ShowFullscreen(lyricsMon.Bounds, activate);
                _hostB.ApplySettings();
            }
        }

        ThemeManager.Instance.SetActive(_displaysVisible);
    }

    private DisplayWindow CreateHost()
    {
        var w = new DisplayWindow(this);
        w.SourceInitialized += (_, _) => WindowPlacement.HookDisplayChange(w, Monitors.NotifyDisplayChange);
        return w;
    }

    /// <summary>Saved window rectangle if it is still on a connected monitor, else 72 % of the monitor, centered.</summary>
    private Int32Rect WindowBoundsFor(MonitorInfo monitor)
    {
        var parts = Settings.OneScreenWindowBounds.Split(',');
        if (parts.Length == 4 && parts.All(p => int.TryParse(p, out _)))
        {
            var r = new Int32Rect(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]), int.Parse(parts[3]));
            var visible = Monitors.Monitors.Any(m =>
            {
                var w = Math.Min(r.X + r.Width, m.Bounds.X + m.Bounds.Width) - Math.Max(r.X, m.Bounds.X);
                var h = Math.Min(r.Y + r.Height, m.Bounds.Y + m.Bounds.Height) - Math.Max(r.Y, m.Bounds.Y);
                return w >= 160 && h >= 120;
            });
            if (visible && r.Width >= 300 && r.Height >= 200) return r;
        }
        var b = monitor.Bounds;
        var width = (int)(b.Width * 0.72);
        var height = (int)(b.Height * 0.72);
        return new Int32Rect(b.X + (b.Width - width) / 2, b.Y + (b.Height - height) / 2, width, height);
    }

    /// <summary>Called by the one-screen window after the user moves/resizes it.</summary>
    public void RememberWindowBounds(Int32Rect r)
    {
        Settings.OneScreenWindowBounds = $"{r.X},{r.Y},{r.Width},{r.Height}";
        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    public void SetOneScreenView(OneScreenView view)
    {
        var s = Settings.Clone();
        s.OneScreenView = view;
        ApplySettings(s);
    }

    /// <summary>Tab: Player + Lyrics → Lyrics → Player → …</summary>
    public void CycleOneScreenView() => SetOneScreenView(Settings.OneScreenView switch
    {
        OneScreenView.Both => OneScreenView.Lyrics,
        OneScreenView.Lyrics => OneScreenView.Player,
        _ => OneScreenView.Both,
    });

    /// <summary>F11 / double-click: window ⇄ fullscreen.</summary>
    public void ToggleOneScreenWindowed()
    {
        var s = Settings.Clone();
        s.OneScreenWindowed = !s.OneScreenWindowed;
        ApplySettings(s);
    }

    // ------------------------------------------------------------------ media reactions

    private void OnPlaybackStateChanged(object? sender, EventArgs e)
    {
        if (Media.IsPlaying)
        {
            _lastPlaying = DateTime.UtcNow;
            if (!_displaysVisible && Settings.AutoShowOnPlayback && _userHiddenTrack != Media.Track.Identity && !Media.Track.IsEmpty)
                ShowDisplays(activate: false);
        }
    }

    private void OnTrackChanged(object? sender, EventArgs e)
    {
        var track = Media.Track;
        _tray?.SetNowPlaying(track.Title, track.Artist);
        if (track.Identity == _lyricsTrackIdentity) return;
        _lyricsTrackIdentity = track.Identity;

        _lyricsCts?.Cancel();
        var ticket = ++_lyricsTicket;
        _trackOffsetMs = 0;

        if (track.IsEmpty)
        {
            SetLyrics(LyricsState.Idle, null);
            return;
        }

        if (Media.IsPlaying && !_displaysVisible && Settings.AutoShowOnPlayback && _userHiddenTrack != track.Identity)
            ShowDisplays(activate: false);

        SetLyrics(LyricsState.Loading, null);
        // Short pause lets the timeline (duration) arrive and absorbs rapid skipping. Uses a
        // thread-pool delay so it fires on time even while the windows sit idle.
        var dispatcher = Application.Current.Dispatcher;
        _ = Task.Delay(450).ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(async () =>
        {
            if (ticket == _lyricsTicket) await FetchLyricsAsync();
        })), TaskScheduler.Default);
    }

    private async Task FetchLyricsAsync()
    {
        var track = Media.Track;
        if (track.IsEmpty) return;
        _lyricsCts?.Cancel();
        var cts = _lyricsCts = new CancellationTokenSource();
        try
        {
            var result = await _lyricsService.GetLyricsAsync(track, cts.Token);
            if (cts.IsCancellationRequested || track.Identity != Media.Track.Identity) return;
            _trackOffsetMs = _lyricsService.Cache.GetOffset(result.CacheKey);
            Log.Info($"Lyrics for '{track.Artist} - {track.Title}': {result.Status}{(result.FromCache ? " (cache)" : "")}{(result.Error != null ? " " + result.Error : "")}");
            switch (result.Status)
            {
                case LyricsStatus.Found:
                    SetLyrics(LyricsState.Ready, result.Document);
                    break;
                case LyricsStatus.NotFound:
                    SetLyrics(LyricsState.NotFound, null);
                    break;
                default:
                    SetLyrics(LyricsState.Offline, null);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Lyrics fetch failed", ex);
            SetLyrics(LyricsState.Offline, null);
        }
    }

    private void SetLyrics(LyricsState state, LyricsDocument? doc)
    {
        LyricsState = state;
        Lyrics = doc;
        LyricsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CheckIdle()
    {
        if (Media.IsPlaying)
        {
            _lastPlaying = DateTime.UtcNow;
            return;
        }
        var minutes = Settings.AutoHideIdleMinutes;
        if (minutes > 0 && _displaysVisible && DateTime.UtcNow - _lastPlaying > TimeSpan.FromMinutes(minutes))
        {
            Log.Info("Idle: hiding displays");
            HideDisplays();
        }
    }

    // ------------------------------------------------------------------ lyrics actions

    public void AdjustOffset(int deltaMs)
    {
        var track = Media.Track;
        if (track.IsEmpty) return;
        _trackOffsetMs = Math.Clamp(_trackOffsetMs + deltaMs, -30000, 30000);
        _lyricsService.Cache.SetOffset(LyricsCache.KeyFor(track), _trackOffsetMs);
        var sign = _trackOffsetMs > 0 ? "+" : "";
        Toast(_trackOffsetMs == 0 ? "Lyrics timing reset" : $"Lyrics timing {sign}{_trackOffsetMs} ms  ({(_trackOffsetMs > 0 ? "earlier" : "later")})");
    }

    public void ResetOffset()
    {
        _trackOffsetMs = 0;
        AdjustOffset(0);
    }

    public async Task LoadLrcFileAsync()
    {
        var track = Media.Track;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = track.IsEmpty ? "Load lyrics file" : $"Load lyrics for “{track.Title}”",
            Filter = "Lyrics files (*.lrc;*.txt)|*.lrc;*.txt|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;

        string text;
        try { text = await File.ReadAllTextAsync(dialog.FileName); }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not read the file:\n{ex.Message}", "Cinematic Music", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var doc = LrcParser.Parse(text, LyricsSource.LocalFile);
        if (doc.Lines.Count == 0)
        {
            MessageBox.Show("That file doesn't contain any lyrics.", "Cinematic Music", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!track.IsEmpty)
        {
            // Remember it for this song so it loads automatically next time.
            _lyricsService.Cache.SetOverride(LyricsCache.KeyFor(track), text);
        }
        _lyricsCts?.Cancel();
        SetLyrics(LyricsState.Ready, doc);
        Toast(doc.IsSynced ? "Loaded synced lyrics from file" : "Loaded lyrics from file (not time-synced)");
    }

    public void RemoveLyricsOverride()
    {
        var track = Media.Track;
        if (track.IsEmpty) return;
        _lyricsService.Cache.RemoveOverride(LyricsCache.KeyFor(track));
        _ = ReloadLyricsAsync();
    }

    public async Task ReloadLyricsAsync()
    {
        var track = Media.Track;
        if (track.IsEmpty) return;
        _lyricsService.Cache.Invalidate(LyricsCache.KeyFor(track));
        SetLyrics(LyricsState.Loading, null);
        await FetchLyricsAsync();
    }

    public void ClearLyricsCache()
    {
        _lyricsService.Cache.ClearCache();
        Toast("Lyrics cache cleared");
    }

    private void Toast(string text)
    {
        // Show wherever the user can see it (lyrics panel, and the player panel if it is on screen).
        if (_lyricsPanel is { IsVisible: true }) _lyricsPanel.ShowToast(text);
        if (_playerPanel is { IsVisible: true }) _playerPanel.ShowToast(text);
    }

    /// <summary>Heart button / H key: add or remove the current song from Spotify Liked Songs.</summary>
    public async Task ToggleLikeAsync()
    {
        if (!Spotify.IsConnected)
        {
            Toast("Connect Spotify in Settings to like songs");
            OpenSettings();
            return;
        }
        var message = await Spotify.ToggleLikeAsync(Media.Track);
        if (!string.IsNullOrEmpty(message)) Toast(message);
    }

    // ------------------------------------------------------------------ settings

    /// <summary>Search Spotify and browse playlists (Ctrl+F, Search pill, tray).</summary>
    public void OpenLibrary(bool playlists = false)
    {
        if (_libraryWindow is not { IsLoaded: true })
        {
            _libraryWindow = new LibraryWindow(this);
            _libraryWindow.Closed += (_, _) => _libraryWindow = null;
            _libraryWindow.Show();
        }
        if (playlists) _libraryWindow.ShowPlaylists();
        _libraryWindow.Activate();
    }

    public void OpenSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(this);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    /// <summary>Applies a new settings object live and persists it.</summary>
    public void ApplySettings(AppSettings updated)
    {
        var old = Settings;
        Settings = updated;

        ThemeManager.Instance.Apply(updated);
        Media.PreferredSource = updated.PreferredSource;
        if (old.LaunchWithWindows != updated.LaunchWithWindows) StartupService.SetEnabled(updated.LaunchWithWindows);

        if (old.PlayerMonitor != updated.PlayerMonitor || old.LyricsMonitor != updated.LyricsMonitor ||
            old.ScreenMode != updated.ScreenMode || old.OneScreenView != updated.OneScreenView ||
            old.OneScreenWindowed != updated.OneScreenWindowed || old.OneScreenMonitor != updated.OneScreenMonitor)
        {
            if (_displaysVisible) ArrangeDisplays(activate: false);
        }
        else
        {
            _hostA?.ApplySettings();
            _hostB?.ApplySettings();
        }

        _saveDebounce.Stop();
        _saveDebounce.Start();
    }

    public void CycleLyricsStyle()
    {
        var s = Settings.Clone();
        s.LyricsStyle = s.LyricsStyle switch
        {
            LyricsStyle.Flow => LyricsStyle.Messages,
            LyricsStyle.Messages => LyricsStyle.Focus,
            _ => LyricsStyle.Flow,
        };
        ApplySettings(s);
        Toast($"Lyrics: {SettingsWindow.StyleName(s.LyricsStyle)}");
    }

    public void CycleLighting()
    {
        var s = Settings.Clone();
        var values = Enum.GetValues<LightingPreset>().Where(p => p != LightingPreset.Custom).ToArray();
        var idx = Array.IndexOf(values, s.Lighting);
        s.Lighting = values[(idx + 1) % values.Length];
        ApplySettings(s);
        Toast($"Lighting: {SettingsWindow.PresetName(s.Lighting)}");
    }

    public void ChangeVolume(double delta)
    {
        if (_playerPanel is { IsVisible: true })
        {
            _playerPanel.SetVolume(_playerPanel.CurrentVolume + delta);
        }
        else
        {
            var v = Volume.GetVolume(Media.SourceAppId);
            Volume.SetVolume(Media.SourceAppId, (float)Math.Clamp(v + delta, 0, 1));
        }
        Toast($"Volume {Volume.GetVolume(Media.SourceAppId) * 100:0}%");
    }

    // ------------------------------------------------------------------ lifetime

    public bool IsExiting { get; private set; }

    public void Exit()
    {
        IsExiting = true;
        try { _store.Save(Settings); } catch { }
        Dispose();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        _lyricsCts?.Cancel();
        _idleTimer.Stop();
        ThemeManager.Instance.SetActive(false);
        _audio.Dispose();
        _hotkeys?.Dispose();
        _tray?.Dispose();
        Media.Dispose();
        Volume.Dispose();
        Monitors.Dispose();
        _hostA?.Close();
        _hostB?.Close();
        _settingsWindow?.Close();
        _libraryWindow?.Close();
    }
}

/// <summary>Keyboard shortcuts shared by the player and lyrics windows.</summary>
public static class DisplayInput
{
    public static async void Handle(AppController app, KeyEventArgs e, Window source)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var m = app.Media;
        switch (e.Key)
        {
            case Key.Space:
            case Key.MediaPlayPause:
                await m.TogglePlayPauseAsync();
                break;
            case Key.N:
            case Key.MediaNextTrack:
                await m.NextAsync();
                break;
            case Key.P:
            case Key.MediaPreviousTrack:
                await m.PreviousAsync();
                break;
            case Key.Right:
                await m.SeekAsync(m.Position + TimeSpan.FromSeconds(shift ? 15 : 5));
                break;
            case Key.Left:
                await m.SeekAsync(m.Position - TimeSpan.FromSeconds(shift ? 15 : 5));
                break;
            case Key.Up:
                app.ChangeVolume(0.05);
                break;
            case Key.Down:
                app.ChangeVolume(-0.05);
                break;
            case Key.O when ctrl:
                await app.LoadLrcFileAsync();
                break;
            case Key.OemCloseBrackets: // ]  lyrics earlier
            case Key.OemPlus:
            case Key.Add:
                app.AdjustOffset(shift ? 500 : 100);
                break;
            case Key.OemOpenBrackets: // [  lyrics later
            case Key.OemMinus:
            case Key.Subtract:
                app.AdjustOffset(shift ? -500 : -100);
                break;
            case Key.D0 when ctrl:
                app.ResetOffset();
                break;
            case Key.F5:
                await app.ReloadLyricsAsync();
                break;
            case Key.H:
                await app.ToggleLikeAsync();
                break;
            case Key.F when ctrl:
            case Key.OemQuestion: // "/"
            case Key.Divide:
                app.OpenLibrary();
                break;
            case Key.L:
                app.CycleLyricsStyle();
                break;
            case Key.C:
                app.CycleLighting();
                break;
            case Key.F10:
            case Key.OemComma when ctrl:
                app.OpenSettings();
                break;
            case Key.System when e.SystemKey == Key.F10:
                app.OpenSettings();
                break;
            case Key.Escape:
                app.UserHide();
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
