using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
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
    private PlayerWindow? _player;
    private LyricsWindow? _lyricsWindow;
    private SettingsWindow? _settingsWindow;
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
        _player?.Hide();
        _lyricsWindow?.Hide();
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

    /// <summary>Creates/places windows according to the monitor assignment.</summary>
    public void ArrangeDisplays(bool activate)
    {
        Monitors.Refresh();
        var (playerMon, lyricsMon) = Monitors.Resolve(Settings);
        Log.Info($"Arrange: player={playerMon?.DeviceName ?? "off"} lyrics={lyricsMon?.DeviceName ?? "off"}");

        var shared = playerMon != null && lyricsMon != null && playerMon.DeviceName == lyricsMon.DeviceName;

        if (playerMon is null)
        {
            _player?.Hide();
        }
        else
        {
            _player ??= CreateWindow(() => new PlayerWindow(this));
            _player.Compact = shared;
            var bounds = playerMon.Bounds;
            if (shared)
            {
                // Same monitor: player on the left 38 %, lyrics on the right.
                var w = (int)(bounds.Width * 0.38);
                bounds = new Int32Rect(bounds.X, bounds.Y, w, bounds.Height);
            }
            ShowOn(_player, bounds, activate && lyricsMon is null);
            _player.ApplySettings();
        }

        if (lyricsMon is null)
        {
            _lyricsWindow?.Hide();
        }
        else
        {
            _lyricsWindow ??= CreateWindow(() => new LyricsWindow(this));
            _lyricsWindow.Compact = shared;
            var bounds = lyricsMon.Bounds;
            if (shared)
            {
                var w = (int)(bounds.Width * 0.38);
                bounds = new Int32Rect(bounds.X + w, bounds.Y, bounds.Width - w, bounds.Height);
            }
            ShowOn(_lyricsWindow, bounds, activate);
            _lyricsWindow.ApplySettings();
        }

        ThemeManager.Instance.SetActive(_displaysVisible && (playerMon != null || lyricsMon != null));
    }

    private T CreateWindow<T>(Func<T> factory) where T : Window
    {
        var w = factory();
        w.SourceInitialized += (_, _) => WindowPlacement.HookDisplayChange(w, Monitors.NotifyDisplayChange);
        return w;
    }

    private static void ShowOn(Window window, Int32Rect bounds, bool activate)
    {
        window.ShowActivated = activate;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        WindowPlacement.Place(window, bounds); // before Show to avoid a flash on the wrong monitor
        if (!window.IsVisible) window.Show();
        WindowPlacement.Place(window, bounds);
        if (activate)
        {
            window.Activate();
            window.Focus();
        }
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

    private void Toast(string text) => _lyricsWindow?.ShowToast(text);

    // ------------------------------------------------------------------ settings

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

        if (old.PlayerMonitor != updated.PlayerMonitor || old.LyricsMonitor != updated.LyricsMonitor)
        {
            if (_displaysVisible) ArrangeDisplays(activate: false);
        }
        else
        {
            _player?.ApplySettings();
            _lyricsWindow?.ApplySettings();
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
        if (_player is { IsVisible: true })
        {
            _player.SetVolume(_player.CurrentVolume + delta);
        }
        else
        {
            var v = Volume.GetVolume(Media.SourceAppId);
            Volume.SetVolume(Media.SourceAppId, (float)Math.Clamp(v + delta, 0, 1));
        }
        Toast($"Volume {Volume.GetVolume(Media.SourceAppId) * 100:0}%");
    }

    // ------------------------------------------------------------------ lifetime

    public void Exit()
    {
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
        _player?.Close();
        _lyricsWindow?.Close();
        _settingsWindow?.Close();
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
