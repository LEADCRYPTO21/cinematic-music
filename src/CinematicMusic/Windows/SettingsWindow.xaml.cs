using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using CinematicMusic.Core.Imaging;
using CinematicMusic.Core.Media;
using CinematicMusic.Core.Settings;
using CinematicMusic.Services;

namespace CinematicMusic.Windows;

public partial class SettingsWindow : Window
{
    private sealed record Item(string Label, object Value);

    private readonly AppController _app;
    private bool _loading;

    public SettingsWindow(AppController app)
    {
        ThemeManager.Instance.Register(Resources);
        InitializeComponent();
        _app = app;
        Populate();
        Wire();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) Close();
        };
    }

    public static string StyleName(LyricsStyle s) => s switch
    {
        LyricsStyle.Flow => "Standard",
        LyricsStyle.Focus => "Standard — single line",
        LyricsStyle.Messages => "Messages (iPhone style)",
        _ => s.ToString(),
    };

    public static string StyleShortName(LyricsStyle s) => s switch
    {
        LyricsStyle.Messages => "Messages",
        LyricsStyle.Focus => "Focus",
        _ => "Standard",
    };

    public static string PresetName(LightingPreset p) => p switch
    {
        LightingPreset.PurpleDream => "Purple Dream",
        LightingPreset.NeonPink => "Neon Pink",
        LightingPreset.ElectricBlue => "Electric Blue",
        LightingPreset.Cyberpunk => "Cyberpunk",
        LightingPreset.AlbumArtwork => "Album Artwork Colors",
        LightingPreset.MinimalWhite => "Minimal White",
        LightingPreset.Custom => "Custom",
        _ => p.ToString(),
    };

    // ------------------------------------------------------------------ populate

    private void Populate()
    {
        _loading = true;
        var s = _app.Settings;

        RefreshMonitorsCore();
        ScreenModeBox.ItemsSource = new List<Item>
        {
            new("Automatic — one screen when only one monitor is connected", ScreenMode.Auto),
            new("Two screens — player and lyrics on separate monitors", ScreenMode.TwoScreens),
            new("One screen — everything in one window", ScreenMode.OneScreen),
        };
        Select(ScreenModeBox, s.ScreenMode);
        OneViewBox.ItemsSource = new List<Item>
        {
            new("Player + lyrics side by side", OneScreenView.Both),
            new("Lyrics only", OneScreenView.Lyrics),
            new("Player only", OneScreenView.Player),
        };
        Select(OneViewBox, s.OneScreenView);
        OneWindowBox.ItemsSource = new List<Item>
        {
            new("Window — movable and resizable, use other apps alongside", true),
            new("Fullscreen", false),
        };
        Select(OneWindowBox, s.OneScreenWindowed);

        PlayerLayoutBox.ItemsSource = new List<Item>
        {
            new("Compact — small centered player with round controls", PlayerLayout.Compact),
            new("Large — big artwork beside the track info", PlayerLayout.Large),
        };
        Select(PlayerLayoutBox, s.PlayerLayout);
        AmbientLightBox.IsChecked = s.AmbientLight;
        ThemeBubblesBox.IsChecked = s.MessagesThemeColors;
        AlwaysOnTopBox.IsChecked = s.AlwaysOnTop;
        HideCursorBox.IsChecked = s.HideCursor;

        PresetBox.ItemsSource = Enum.GetValues<LightingPreset>().Select(p => new Item(PresetName(p), p)).ToList();
        Select(PresetBox, s.Lighting);
        CustomPrimaryBox.Text = s.CustomPrimary;
        CustomSecondaryBox.Text = s.CustomSecondary;
        UpdateSwatches();
        GlowSlider.Value = s.GlowIntensity;
        PulseSlider.Value = s.PulseSeconds;
        BackdropSlider.Value = s.BackdropOpacity;
        PulseBox.IsChecked = s.Pulse;
        AudioReactiveBox.IsChecked = s.AudioReactive;
        EdgeFlowBox.IsChecked = s.EdgeFlow;
        AlbumBackdropBox.IsChecked = s.AlbumBackdrop;

        StyleBox.ItemsSource = new List<Item>
        {
            new("Standard — glowing lines drift upward", LyricsStyle.Flow),
            new("Messages — iPhone-style chat bubbles pop in", LyricsStyle.Messages),
            new("Standard — single line focus", LyricsStyle.Focus),
        };
        Select(StyleBox, s.LyricsStyle);
        AlignBox.ItemsSource = new List<Item>
        {
            new("Centered", LyricsAlignment.Center),
            new("Left / off-center", LyricsAlignment.Left),
        };
        Select(AlignBox, s.LyricsAlignment);
        FontBox.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(n => n).ToList();
        FontBox.Text = s.LyricsFont;
        SizeSlider.Value = s.LyricsScale;
        OffsetSlider.Value = s.GlobalLyricsOffsetMs;
        LeadSlider.Value = s.MessagesLeadMs;
        UpdateOffsetLabel();
        EstimateBox.IsChecked = s.EstimateWordTiming;
        CaptionBox.IsChecked = s.ShowTrackCaption;

        LaunchBox.IsChecked = s.LaunchWithWindows;
        StartTrayBox.IsChecked = s.StartInTray;
        AutoShowBox.IsChecked = s.AutoShowOnPlayback;
        IdleBox.ItemsSource = new List<Item>
        {
            new("Never", 0), new("After 5 minutes", 5), new("After 15 minutes", 15), new("After 30 minutes", 30), new("After 1 hour", 60),
        };
        Select(IdleBox, s.AutoHideIdleMinutes);

        var sources = new List<Item> { new("Automatic", string.Empty) };
        foreach (var id in _app.Media.GetSourceApps())
        {
            var token = VolumeService.ProcessToken(id);
            if (token.Length > 0 && sources.All(x => (string)x.Value != token))
                sources.Add(new Item(TrackInfo.FriendlyAppName(id), token));
        }
        if (!string.IsNullOrEmpty(s.PreferredSource) && sources.All(x => (string)x.Value != s.PreferredSource))
            sources.Add(new Item(s.PreferredSource, s.PreferredSource));
        SourceBox.ItemsSource = sources;
        Select(SourceBox, s.PreferredSource);

        SpotifyRedirectBox.Text = Core.Spotify.SpotifyAuth.RedirectUri;
        SpotifyClientIdBox.Text = s.SpotifyClientId;
        UpdateSpotifyStatus();

        ShortcutsText.Text = string.Join(Environment.NewLine, new[]
        {
            $"{_app.SettingsHotkey,-15}Open settings (anywhere)",
            $"{_app.ToggleHotkey,-15}Show / hide displays (anywhere)",
            "Space          Play / pause",
            "N / P          Next / previous track",
            "← / →          Seek 5 s   (Shift: 15 s)",
            "↑ / ↓          Volume",
            "] / [          Lyrics earlier / later 100 ms (Shift: 500 ms)",
            "Ctrl+0         Reset lyrics timing for this song",
            "Ctrl+O         Load .lrc lyrics file",
            "F5             Re-download lyrics",
            "H              Like / unlike on Spotify",
            "Ctrl+F  or  /  Search songs & your playlists",
            "L              Switch lyrics display (Standard / Messages / Focus)",
            "C              Cycle lighting preset",
            "F10            Settings",
            "Esc            Hide displays to tray",
            "Tab            One screen: Player + Lyrics / Lyrics / Player",
            "F11            One screen: window ⇄ fullscreen (or double-click)",
        });

        _loading = false;
    }

    public void RefreshMonitors()
    {
        var was = _loading;
        _loading = true;
        RefreshMonitorsCore();
        _loading = was;
    }

    private void RefreshMonitorsCore()
    {
        var mons = _app.Monitors.Monitors;
        MonitorList.ItemsSource = mons;
        List<Item> Options()
        {
            var list = new List<Item> { new("Automatic", MonitorAssignment.Automatic) };
            list.AddRange(mons.Select(m => new Item(m.DisplayLabel, m.DeviceName)));
            list.Add(new Item("Off", MonitorAssignment.Disabled));
            return list;
        }
        var oneMonitors = new List<Item> { new("Primary monitor", string.Empty) };
        oneMonitors.AddRange(mons.Select(m => new Item(m.DisplayLabel, m.DeviceName)));
        OneMonitorBox.ItemsSource = oneMonitors;
        Select(OneMonitorBox, _app.Settings.OneScreenMonitor);
        PlayerMonitorBox.ItemsSource = WithSaved(Options(), _app.Settings.PlayerMonitor);
        LyricsMonitorBox.ItemsSource = WithSaved(Options(), _app.Settings.LyricsMonitor);
        Select(PlayerMonitorBox, _app.Settings.PlayerMonitor);
        Select(LyricsMonitorBox, _app.Settings.LyricsMonitor);
    }

    /// <summary>Keep a saved-but-disconnected monitor visible so the choice isn't silently lost.</summary>
    private static List<Item> WithSaved(List<Item> items, string saved)
    {
        if (items.All(i => !Equals(i.Value, saved)))
            items.Insert(items.Count - 1, new Item($"{saved.Replace(@"\\.\", "")} (disconnected)", saved));
        return items;
    }

    private static void Select(Selector box, object value)
    {
        foreach (var obj in box.Items)
        {
            if (obj is Item i && Equals(i.Value, value))
            {
                box.SelectedItem = obj;
                return;
            }
        }
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private static T Value<T>(Selector box, T fallback) => box.SelectedItem is Item { Value: T v } ? v : fallback;

    // ------------------------------------------------------------------ wiring

    private void Wire()
    {
        foreach (var box in new Selector[] { ScreenModeBox, OneViewBox, OneWindowBox, OneMonitorBox, PlayerLayoutBox, PlayerMonitorBox, LyricsMonitorBox, PresetBox, StyleBox, AlignBox, IdleBox, SourceBox })
            box.SelectionChanged += (_, _) => Commit();
        foreach (var slider in new[] { LeadSlider, GlowSlider, PulseSlider, BackdropSlider, SizeSlider, OffsetSlider })
            slider.ValueChanged += (_, _) => Commit();
        foreach (var check in new[] { AmbientLightBox, ThemeBubblesBox, AlwaysOnTopBox, HideCursorBox, PulseBox, AudioReactiveBox, EdgeFlowBox, AlbumBackdropBox, EstimateBox, CaptionBox, LaunchBox, StartTrayBox, AutoShowBox })
        {
            check.Checked += (_, _) => Commit();
            check.Unchecked += (_, _) => Commit();
        }
        CustomPrimaryBox.TextChanged += (_, _) => Commit();
        CustomSecondaryBox.TextChanged += (_, _) => Commit();
        FontBox.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(Commit);
        FontBox.LostKeyboardFocus += (_, _) => Commit();

        IdentifyButton.Click += (_, _) => IdentifyWindow.ShowAll(_app.Monitors.Monitors);
        ShowDisplaysButton.Click += (_, _) => _app.ToggleDisplays();
        LoadLrcButton.Click += async (_, _) => await _app.LoadLrcFileAsync();
        RemoveOverrideButton.Click += (_, _) => _app.RemoveLyricsOverride();
        ReloadButton.Click += async (_, _) => await _app.ReloadLyricsAsync();
        ClearCacheButton.Click += (_, _) => _app.ClearLyricsCache();
        OpenDataButton.Click += (_, _) => OpenPath(_app.DataDirectory);
        OpenLogButton.Click += (_, _) => OpenPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CinematicMusic", "logs", "app.log"));
        CloseButton.Click += (_, _) => Close();

        SpotifyDashboardButton.Click += (_, _) => OpenUrl("https://developer.spotify.com/dashboard");
        SpotifyDisconnectButton.Click += (_, _) => _app.Spotify.Disconnect();
        SpotifyConnectButton.Click += async (_, _) =>
        {
            var id = SpotifyClientIdBox.Text.Trim();
            if (id.Length == 0)
            {
                SpotifyStatusText.Text = "Paste your Client ID first (see the steps above).";
                return;
            }
            Commit();
            SpotifyConnectButton.IsEnabled = false;
            SpotifyStatusText.Text = "Waiting for you to sign in to Spotify in your browser…";
            try
            {
                await _app.Spotify.ConnectAsync(id);
            }
            catch (Exception ex)
            {
                SpotifyStatusText.Text = ex.Message;
                Log.Error("Spotify connect failed", ex);
                SpotifyConnectButton.IsEnabled = true;
                return;
            }
            SpotifyConnectButton.IsEnabled = true;
            UpdateSpotifyStatus();
            // Pick up the current song's liked state right away.
            _ = _app.Spotify.OnTrackChangedAsync(_app.Media.Track);
        };
        _app.Spotify.StateChanged += OnSpotifyStateChanged;
        Closed += (_, _) => _app.Spotify.StateChanged -= OnSpotifyStateChanged;
    }

    private void Commit()
    {
        if (_loading) return;
        var s = _app.Settings.Clone();

        s.PlayerMonitor = Value(PlayerMonitorBox, s.PlayerMonitor);
        s.LyricsMonitor = Value(LyricsMonitorBox, s.LyricsMonitor);
        s.AlwaysOnTop = AlwaysOnTopBox.IsChecked == true;
        s.PlayerLayout = Value(PlayerLayoutBox, s.PlayerLayout);
        s.ScreenMode = Value(ScreenModeBox, s.ScreenMode);
        s.OneScreenView = Value(OneViewBox, s.OneScreenView);
        s.OneScreenWindowed = Value(OneWindowBox, s.OneScreenWindowed);
        s.OneScreenMonitor = Value(OneMonitorBox, s.OneScreenMonitor);
        s.AmbientLight = AmbientLightBox.IsChecked == true;
        s.MessagesThemeColors = ThemeBubblesBox.IsChecked == true;
        s.HideCursor = HideCursorBox.IsChecked == true;

        s.Lighting = Value(PresetBox, s.Lighting);
        if (Rgb.TryParse(CustomPrimaryBox.Text, out var p)) s.CustomPrimary = p.ToHex();
        if (Rgb.TryParse(CustomSecondaryBox.Text, out var c)) s.CustomSecondary = c.ToHex();
        s.GlowIntensity = Math.Round(GlowSlider.Value, 2);
        s.PulseSeconds = Math.Round(PulseSlider.Value, 1);
        s.BackdropOpacity = Math.Round(BackdropSlider.Value, 2);
        s.Pulse = PulseBox.IsChecked == true;
        s.AudioReactive = AudioReactiveBox.IsChecked == true;
        s.EdgeFlow = EdgeFlowBox.IsChecked == true;
        s.AlbumBackdrop = AlbumBackdropBox.IsChecked == true;

        s.LyricsStyle = Value(StyleBox, s.LyricsStyle);
        s.LyricsAlignment = Value(AlignBox, s.LyricsAlignment);
        if (!string.IsNullOrWhiteSpace(FontBox.Text)) s.LyricsFont = FontBox.Text.Trim();
        s.LyricsScale = Math.Round(SizeSlider.Value, 2);
        s.GlobalLyricsOffsetMs = (int)OffsetSlider.Value;
        s.MessagesLeadMs = (int)LeadSlider.Value;
        s.EstimateWordTiming = EstimateBox.IsChecked == true;
        s.ShowTrackCaption = CaptionBox.IsChecked == true;

        s.LaunchWithWindows = LaunchBox.IsChecked == true;
        s.StartInTray = StartTrayBox.IsChecked == true;
        s.AutoShowOnPlayback = AutoShowBox.IsChecked == true;
        s.AutoHideIdleMinutes = Value(IdleBox, s.AutoHideIdleMinutes);
        s.PreferredSource = Value(SourceBox, s.PreferredSource);
        s.SpotifyClientId = SpotifyClientIdBox.Text.Trim();

        UpdateSwatches();
        UpdateOffsetLabel();
        _app.ApplySettings(s);
    }

    private void OnSpotifyStateChanged(object? sender, EventArgs e) => UpdateSpotifyStatus();

    private void UpdateSpotifyStatus()
    {
        var sp = _app.Spotify;
        SpotifyStatusText.Text = sp.IsConnected
            ? $"✓ Connected{(string.IsNullOrEmpty(sp.AccountName) ? "" : $" as {sp.AccountName}")}"
            : "Not connected";
        SpotifyDisconnectButton.IsEnabled = sp.IsConnected;
        SpotifyConnectButton.Content = sp.IsConnected ? "Reconnect" : "Connect Spotify";
    }

    private void UpdateSwatches()
    {
        CustomPrimarySwatch.Background = Swatch(CustomPrimaryBox.Text);
        CustomSecondarySwatch.Background = Swatch(CustomSecondaryBox.Text);
        CustomColorsPanel.Opacity = Value(PresetBox, LightingPreset.PurpleDream) == LightingPreset.Custom ? 1 : 0.45;
    }

    private void UpdateOffsetLabel()
    {
        var lead = (int)LeadSlider.Value;
        LeadLabel.Text = $"Lyrics timing ({(lead > 0 ? "+" : "")}{lead} ms)";
        var ms = (int)OffsetSlider.Value;
        OffsetLabel.Text = ms == 0 ? "Global timing" : $"Global timing ({(ms > 0 ? "+" : "")}{ms} ms)";
    }

    private static Brush Swatch(string text) =>
        Rgb.TryParse(text, out var c) ? new SolidColorBrush(ThemeManager.ToColor(c)) : Brushes.Transparent;

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Open link failed", ex);
        }
    }

    private static void OpenPath(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else if (Directory.Exists(Path.GetDirectoryName(path)))
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Open path failed", ex);
        }
    }
}
