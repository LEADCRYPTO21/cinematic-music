namespace CinematicMusic.Core.Media;

/// <summary>Immutable description of the track reported by the media session.</summary>
public sealed record TrackInfo(
    string Title,
    string Artist,
    string Album,
    TimeSpan Duration,
    string SourceAppId)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Title);

    /// <summary>
    /// Identity used to detect song changes. Title + artist only: duration and album can arrive
    /// late or differ between sources (media session vs. Spotify's window title).
    /// </summary>
    public string Identity => $"{Title}\u001f{Artist}".ToLowerInvariant();

    public static TrackInfo Empty { get; } = new(string.Empty, string.Empty, string.Empty, TimeSpan.Zero, string.Empty);

    /// <summary>Friendly name of the source application (e.g. "Spotify", "Chrome").</summary>
    public string SourceAppName => FriendlyAppName(SourceAppId);

    public static string FriendlyAppName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return string.Empty;
        var id = appId;
        var bang = id.LastIndexOf('!');
        if (bang >= 0) id = id[(bang + 1)..];
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
        var lower = id.ToLowerInvariant();
        return lower switch
        {
            "spotify" or "spotifymusic" => "Spotify",
            "chrome" => "Chrome",
            "msedge" or "microsoftedge" => "Edge",
            "308046b0af4a39cb" or "firefox" => "Firefox",
            "brave" => "Brave",
            "opera" => "Opera",
            "vivaldi" => "Vivaldi",
            "microsoft.zunemusic" or "music.ui" => "Media Player",
            "applemusic" or "applemusic.exe" => "Apple Music",
            _ => id.Length > 0 ? char.ToUpperInvariant(id[0]) + id[1..] : id,
        };
    }

    public bool IsBrowserSource =>
        SourceAppName is "Chrome" or "Edge" or "Firefox" or "Brave" or "Opera" or "Vivaldi";
}
