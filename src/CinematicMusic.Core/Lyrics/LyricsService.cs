using CinematicMusic.Core.Media;

namespace CinematicMusic.Core.Lyrics;

public enum LyricsStatus
{
    Found,
    NotFound,
    Error,
}

public sealed record LyricsResult(LyricsStatus Status, LyricsDocument? Document, string CacheKey, string? Error = null)
{
    public bool FromCache { get; init; }
}

/// <summary>
/// Resolves lyrics for a track: user override → disk cache → LRCLIB (exact lookup, then search),
/// always preferring synchronized lyrics over plain text.
/// </summary>
public sealed class LyricsService
{
    private readonly LrcLibClient _client;

    public LyricsService(LyricsCache cache, LrcLibClient client)
    {
        Cache = cache;
        _client = client;
    }

    public LyricsCache Cache { get; }

    public async Task<LyricsResult> GetLyricsAsync(TrackInfo track, CancellationToken ct)
    {
        var key = LyricsCache.KeyFor(track);

        var overrideText = Cache.TryGetOverride(key);
        if (overrideText != null)
            return new LyricsResult(LyricsStatus.Found, LrcParser.Parse(overrideText, LyricsSource.LocalFile), key) { FromCache = true };

        var cached = Cache.TryGet(key);
        if (cached != null)
        {
            var doc = ToDocument(cached);
            return new LyricsResult(doc is null ? LyricsStatus.NotFound : LyricsStatus.Found, doc, key) { FromCache = true };
        }

        try
        {
            var record = await FetchBestAsync(track, ct).ConfigureAwait(false);
            var entry = record is null
                ? new CachedLyrics { NotFound = true }
                : new CachedLyrics
                {
                    Synced = record.SyncedLyrics,
                    Plain = record.PlainLyrics,
                    Instrumental = record.Instrumental,
                    MatchedTitle = record.TrackName,
                    MatchedArtist = record.ArtistName,
                };
            ct.ThrowIfCancellationRequested();
            Cache.Store(key, entry);
            var doc = ToDocument(entry);
            return new LyricsResult(doc is null ? LyricsStatus.NotFound : LyricsStatus.Found, doc, key);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Network problems are not cached so the next play retries.
            return new LyricsResult(LyricsStatus.Error, null, key, ex.Message);
        }
    }

    private async Task<LrcLibRecord?> FetchBestAsync(TrackInfo track, CancellationToken ct)
    {
        LrcLibRecord? plainFallback = null;

        foreach (var query in TrackQueryNormalizer.BuildQueries(track))
        {
            ct.ThrowIfCancellationRequested();

            // 1) Exact signature lookup (fast, server-side matching incl. external sources).
            if (!string.IsNullOrWhiteSpace(query.Artist))
            {
                var exact = await _client.GetAsync(query.Title, query.Artist, query.Album, query.Duration, ct).ConfigureAwait(false);
                if (exact != null)
                {
                    if (exact.HasSynced || exact.Instrumental) return exact;
                    plainFallback ??= exact.HasPlain ? exact : null;
                }
            }

            // 2) Fuzzy search, filtered by title/artist similarity and duration.
            var results = await _client.SearchAsync(query.Title, query.Artist, ct).ConfigureAwait(false);
            var best = LrcLibClient.PickBest(results, query);
            if (best != null)
            {
                if (best.HasSynced || best.Instrumental) return best;
                plainFallback ??= best;
            }
        }

        return plainFallback;
    }

    public static LyricsDocument? ToDocument(CachedLyrics entry)
    {
        if (entry.NotFound) return null;
        if (!string.IsNullOrWhiteSpace(entry.Synced))
        {
            var doc = LrcParser.Parse(entry.Synced, LyricsSource.LrcLib);
            if (doc.Lines.Count > 0) return doc;
        }
        if (entry.Instrumental) return LyricsDocument.Instrumental(LyricsSource.LrcLib);
        if (!string.IsNullOrWhiteSpace(entry.Plain)) return LrcParser.ParsePlain(entry.Plain, LyricsSource.LrcLib);
        return null;
    }
}
