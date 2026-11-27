using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CinematicMusic.Core.Media;

namespace CinematicMusic.Core.Lyrics;

public sealed class CachedLyrics
{
    public string? Synced { get; set; }
    public string? Plain { get; set; }
    public bool Instrumental { get; set; }
    public bool NotFound { get; set; }
    public DateTime FetchedUtc { get; set; }
    public string? MatchedTitle { get; set; }
    public string? MatchedArtist { get; set; }
}

/// <summary>
/// On-disk lyrics cache plus user overrides (manually loaded .lrc files) and per-track sync offsets.
/// Layout: {root}/cache/{key}.json, {root}/overrides/{key}.lrc, {root}/offsets.json
/// </summary>
public sealed class LyricsCache
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _root;
    private readonly object _offsetLock = new();
    private Dictionary<string, int>? _offsets;

    public LyricsCache(string root)
    {
        _root = root;
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(OverrideDir);
    }

    public TimeSpan NotFoundRetryAfter { get; set; } = TimeSpan.FromHours(12);

    private string CacheDir => Path.Combine(_root, "cache");
    private string OverrideDir => Path.Combine(_root, "overrides");
    private string OffsetsFile => Path.Combine(_root, "offsets.json");

    public static string KeyFor(TrackInfo track)
    {
        var title = TrackQueryNormalizer.Simplify(TrackQueryNormalizer.CleanTitle(track.Title));
        var artist = TrackQueryNormalizer.Simplify(TrackQueryNormalizer.PrimaryArtist(track.Artist));
        if (title.Length == 0) title = TrackQueryNormalizer.Simplify(track.Title);
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(artist + "|" + title));
        return Convert.ToHexString(bytes)[..20].ToLowerInvariant();
    }

    public CachedLyrics? TryGet(string key)
    {
        var path = Path.Combine(CacheDir, key + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            var entry = JsonSerializer.Deserialize<CachedLyrics>(File.ReadAllText(path));
            if (entry is null) return null;
            if (entry.NotFound && DateTime.UtcNow - entry.FetchedUtc > NotFoundRetryAfter) return null;
            return entry;
        }
        catch
        {
            return null; // corrupt entry: refetch
        }
    }

    public void Store(string key, CachedLyrics entry)
    {
        entry.FetchedUtc = DateTime.UtcNow;
        var path = Path.Combine(CacheDir, key + ".json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(entry, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public string? TryGetOverride(string key)
    {
        var path = Path.Combine(OverrideDir, key + ".lrc");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public void SetOverride(string key, string lrcText) =>
        File.WriteAllText(Path.Combine(OverrideDir, key + ".lrc"), lrcText);

    public void RemoveOverride(string key)
    {
        var path = Path.Combine(OverrideDir, key + ".lrc");
        if (File.Exists(path)) File.Delete(path);
    }

    public void Invalidate(string key)
    {
        var path = Path.Combine(CacheDir, key + ".json");
        if (File.Exists(path)) File.Delete(path);
    }

    public void ClearCache()
    {
        foreach (var f in Directory.EnumerateFiles(CacheDir, "*.json")) File.Delete(f);
    }

    public int GetOffset(string key)
    {
        lock (_offsetLock)
        {
            LoadOffsets();
            return _offsets!.TryGetValue(key, out var ms) ? ms : 0;
        }
    }

    public void SetOffset(string key, int ms)
    {
        lock (_offsetLock)
        {
            LoadOffsets();
            if (ms == 0) _offsets!.Remove(key);
            else _offsets![key] = ms;
            File.WriteAllText(OffsetsFile, JsonSerializer.Serialize(_offsets, JsonOptions));
        }
    }

    private void LoadOffsets()
    {
        if (_offsets != null) return;
        try
        {
            _offsets = File.Exists(OffsetsFile)
                ? JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(OffsetsFile)) ?? new()
                : new();
        }
        catch
        {
            _offsets = new();
        }
    }
}
