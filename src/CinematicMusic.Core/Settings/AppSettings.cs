using System.Text.Json;
using System.Text.Json.Serialization;

namespace CinematicMusic.Core.Settings;

public enum LightingPreset
{
    PurpleDream,
    NeonPink,
    ElectricBlue,
    Cyberpunk,
    AlbumArtwork,
    MinimalWhite,
    Custom,
}

public enum LyricsStyle
{
    /// <summary>Several lines flow upward, the active line glowing in the middle.</summary>
    Flow,
    /// <summary>Only the current line (and a faint preview of the next) floats in the center.</summary>
    Focus,
    /// <summary>iPhone-Messages style: each line pops in as a chat bubble, words animate in as sung.</summary>
    Messages,
}

public enum PlayerLayout
{
    /// <summary>Small centered player: artwork, title, round controls, Lyrics pill, bottom dock.</summary>
    Compact,
    /// <summary>Large artwork beside big type, seek and volume bars.</summary>
    Large,
}

public enum ScreenMode
{
    /// <summary>One screen when a single monitor is connected, two screens otherwise.</summary>
    Auto,
    TwoScreens,
    OneScreen,
}

public enum OneScreenView
{
    /// <summary>Player and lyrics side by side (stacked on tall screens/windows).</summary>
    Both,
    Lyrics,
    Player,
}

public enum LyricsAlignment
{
    Center,
    Left,
}

/// <summary>Special monitor assignment values.</summary>
public static class MonitorAssignment
{
    public const string Automatic = "";
    public const string Disabled = "off";
}

public sealed class AppSettings
{
    /// <summary>Bumped when defaults change in a way existing users should receive.</summary>
    public const int CurrentVersion = 4;
    public int SettingsVersion { get; set; } = CurrentVersion;

    public PlayerLayout PlayerLayout { get; set; } = PlayerLayout.Compact;

    // One-screen mode (for single-monitor setups)
    public ScreenMode ScreenMode { get; set; } = ScreenMode.Auto;
    public OneScreenView OneScreenView { get; set; } = OneScreenView.Both;
    /// <summary>True = movable/resizable window; false = fullscreen.</summary>
    public bool OneScreenWindowed { get; set; } = true;
    /// <summary>Monitor for one-screen fullscreen ("" = primary).</summary>
    public string OneScreenMonitor { get; set; } = string.Empty;
    /// <summary>Last window rectangle in physical pixels "x,y,w,h" ("" = default size).</summary>
    public string OneScreenWindowBounds { get; set; } = string.Empty;

    // Displays — monitor ids are GDI device names (e.g. \\.\DISPLAY2), "" = automatic, "off" = disabled.
    public string PlayerMonitor { get; set; } = MonitorAssignment.Automatic;
    public string LyricsMonitor { get; set; } = MonitorAssignment.Automatic;
    public bool AlwaysOnTop { get; set; }
    public bool HideCursor { get; set; } = true;

    // Lighting
    public LightingPreset Lighting { get; set; } = LightingPreset.PurpleDream;
    public string CustomPrimary { get; set; } = "#9D4EDD";
    public string CustomSecondary { get; set; } = "#FF4FD8";
    public double GlowIntensity { get; set; } = 0.75;
    public bool Pulse { get; set; } = true;
    public double PulseSeconds { get; set; } = 6;
    public bool AudioReactive { get; set; } = true;
    public bool EdgeFlow { get; set; } = true;
    public bool AlbumBackdrop { get; set; }
    /// <summary>Drifting colored light pools behind the content (off = pure black).</summary>
    public bool AmbientLight { get; set; }
    public double BackdropOpacity { get; set; } = 0.22;

    // Lyrics
    public LyricsStyle LyricsStyle { get; set; } = LyricsStyle.Messages;
    /// <summary>Messages mode: use the lighting colors for "sent" bubbles instead of iMessage blue.</summary>
    public bool MessagesThemeColors { get; set; }
    /// <summary>
    /// Messages mode starts each bubble/word animation this many ms early so it is readable
    /// exactly when the word is sung (the pop/blur-in animation itself takes a moment).
    /// </summary>
    public int MessagesLeadMs { get; set; } = 250;
    public LyricsAlignment LyricsAlignment { get; set; } = LyricsAlignment.Center;
    public string LyricsFont { get; set; } = "Segoe UI Variable Display";
    public double LyricsScale { get; set; } = 1.0;
    public bool EstimateWordTiming { get; set; } = true;
    public int GlobalLyricsOffsetMs { get; set; }
    public bool ShowTrackCaption { get; set; } = true;

    // Behaviour
    public bool LaunchWithWindows { get; set; }
    public bool StartInTray { get; set; } = true;
    public bool AutoShowOnPlayback { get; set; } = true;
    public int AutoHideIdleMinutes { get; set; } = 0;
    public string PreferredSource { get; set; } = string.Empty;

    // Spotify (like button). The Client ID is public by design (PKCE); tokens are stored separately, encrypted.
    public string SpotifyClientId { get; set; } = string.Empty;

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;
}

public sealed class SettingsStore
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public SettingsStore(string path) => FilePath = path;

    public string FilePath { get; }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var text = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(text, JsonOptions) ?? new AppSettings();
                // Files written before versioning have no SettingsVersion property.
                if (!text.Contains("\"SettingsVersion\"", StringComparison.Ordinal)) loaded.SettingsVersion = 1;
                return Migrate(loaded);
            }
        }
        catch
        {
            // Corrupt settings: keep a backup and start fresh rather than crash at boot.
            try { File.Copy(FilePath, FilePath + ".bak", overwrite: true); } catch { }
        }
        return new AppSettings();
    }

    /// <summary>
    /// v1 → v2: switch to the reference "neon studio" look (pure black, Messages lyrics, compact
    /// player, pink/violet edge light). Monitor assignments and behaviour settings are kept.
    /// </summary>
    public static AppSettings Migrate(AppSettings s)
    {
        if (s.SettingsVersion < 2)
        {
            s.PlayerLayout = PlayerLayout.Compact;
            s.LyricsStyle = LyricsStyle.Messages;
            s.Lighting = LightingPreset.PurpleDream;
            s.AlbumBackdrop = false;
            s.AmbientLight = false;
        }
        if (s.SettingsVersion < 3)
        {
            // v3: both screens pure black by default.
            s.AlbumBackdrop = false;
            s.AmbientLight = false;
            s.MessagesLeadMs = 150;
        }
        if (s.SettingsVersion < 4 && s.MessagesLeadMs == 150)
        {
            // v4: lyrics felt slightly late in every style; slightly larger default lead.
            s.MessagesLeadMs = 250;
        }
        s.SettingsVersion = AppSettings.CurrentVersion;
        return s;
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
