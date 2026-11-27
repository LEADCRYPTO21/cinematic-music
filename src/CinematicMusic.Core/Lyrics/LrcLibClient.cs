using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CinematicMusic.Core.Lyrics;

public sealed class LrcLibRecord
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("trackName")] public string? TrackName { get; set; }
    [JsonPropertyName("artistName")] public string? ArtistName { get; set; }
    [JsonPropertyName("albumName")] public string? AlbumName { get; set; }
    [JsonPropertyName("duration")] public double? Duration { get; set; }
    [JsonPropertyName("instrumental")] public bool Instrumental { get; set; }
    [JsonPropertyName("plainLyrics")] public string? PlainLyrics { get; set; }
    [JsonPropertyName("syncedLyrics")] public string? SyncedLyrics { get; set; }

    [JsonIgnore] public bool HasSynced => !string.IsNullOrWhiteSpace(SyncedLyrics);
    [JsonIgnore] public bool HasPlain => !string.IsNullOrWhiteSpace(PlainLyrics);
}

/// <summary>
/// Minimal client for the public LRCLIB API (https://lrclib.net/docs). No API key is required.
/// LRCLIB asks clients to identify themselves with a descriptive User-Agent, which we do.
/// </summary>
public sealed class LrcLibClient
{
    public const string DefaultBaseUrl = "https://lrclib.net";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _http;

    public LrcLibClient(HttpClient? http = null, string baseUrl = DefaultBaseUrl, string userAgent = "CinematicMusic/1.0 (Windows desktop lyrics visualizer)")
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        if (_http.BaseAddress is null) _http.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>Exact-signature lookup. Returns null on 404.</summary>
    public async Task<LrcLibRecord?> GetAsync(string track, string artist, string? album, TimeSpan duration, CancellationToken ct)
    {
        var q = new List<string>
        {
            "track_name=" + Uri.EscapeDataString(track),
            "artist_name=" + Uri.EscapeDataString(artist),
        };
        if (!string.IsNullOrWhiteSpace(album)) q.Add("album_name=" + Uri.EscapeDataString(album));
        if (duration > TimeSpan.Zero) q.Add("duration=" + Math.Round(duration.TotalSeconds).ToString(CultureInfo.InvariantCulture));

        using var resp = await _http.GetAsync("api/get?" + string.Join('&', q), ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<LrcLibRecord>(stream, JsonOptions, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LrcLibRecord>> SearchAsync(string track, string artist, CancellationToken ct)
    {
        var url = "api/search?track_name=" + Uri.EscapeDataString(track);
        if (!string.IsNullOrWhiteSpace(artist)) url += "&artist_name=" + Uri.EscapeDataString(artist);
        using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound) return Array.Empty<LrcLibRecord>();
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<List<LrcLibRecord>>(stream, JsonOptions, ct).ConfigureAwait(false)
               ?? new List<LrcLibRecord>();
    }

    /// <summary>Picks the best search result for a query, or null if nothing is a convincing match.</summary>
    public static LrcLibRecord? PickBest(IEnumerable<LrcLibRecord> records, LyricsQuery query)
    {
        LrcLibRecord? best = null;
        double bestScore = double.MinValue;
        foreach (var r in records)
        {
            if (!r.HasSynced && !r.HasPlain && !r.Instrumental) continue;
            var titleSim = TrackQueryNormalizer.Similarity(TrackQueryNormalizer.CleanTitle(r.TrackName ?? ""), query.Title);
            var artistSim = string.IsNullOrWhiteSpace(query.Artist)
                ? 0.6
                : TrackQueryNormalizer.Similarity(r.ArtistName ?? "", query.Artist);
            if (titleSim < 0.6 || artistSim < 0.35) continue;

            double durScore = 0.5;
            if (query.Duration > TimeSpan.Zero && r.Duration is > 0)
            {
                var diff = Math.Abs(r.Duration.Value - query.Duration.TotalSeconds);
                if (diff > 25) continue; // different version / wrong song
                durScore = 1 - diff / 25.0;
            }

            var score = titleSim * 0.5 + artistSim * 0.35 + durScore * 0.25 + (r.HasSynced ? 0.3 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                best = r;
            }
        }
        return best;
    }
}
