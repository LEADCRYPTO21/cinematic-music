using System.Text.RegularExpressions;
using CinematicMusic.Core.Media;

namespace CinematicMusic.Core.Lyrics;

public sealed record LyricsQuery(string Title, string Artist, string? Album, TimeSpan Duration);

/// <summary>
/// Turns media-session metadata (which is often noisy for browser sources such as YouTube Music)
/// into a list of increasingly relaxed lyrics queries.
/// </summary>
public static partial class TrackQueryNormalizer
{
    // Bracketed segments that never belong to the real song title.
    [GeneratedRegex(@"\s*[\(\[\{【]([^\)\]\}】]*)[\)\]\}】]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"\b(official|video|audio|lyrics?|lyric video|visuali[sz]er|m/?v|hd|hq|4k|8k|explicit|clean|color coded|full album|music video|performance video|audio only)\b", RegexOptions.IgnoreCase)]
    private static partial Regex JunkWordsRegex();

    [GeneratedRegex(@"\s+-\s+(\d{4}\s+)?(remaster(ed)?|remix(ed)?\s+\d{4}|single version|radio edit|mono|stereo|live|from .+|bonus track|deluxe( edition)?)(\s+\d{4})?(\s+version)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex DashSuffixRegex();

    [GeneratedRegex(@"\s+(feat\.?|ft\.?|featuring|with)\s+.+$", RegexOptions.IgnoreCase)]
    private static partial Regex FeatRegex();

    [GeneratedRegex(@"\s*(,|&|\bx\b|\band\b|;|/|\bvs\.?\b)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ArtistSplitRegex();

    [GeneratedRegex(@"\s*-\s*Topic$|VEVO$|\s+Official$|\s*Official Channel$", RegexOptions.IgnoreCase)]
    private static partial Regex ChannelSuffixRegex();

    public static string CleanTitle(string title)
    {
        var t = title.Trim();
        t = BracketRegex().Replace(t, m =>
        {
            var inner = m.Groups[1].Value;
            // Drop "(Official Video)", "[Lyrics]", "(feat. X)"; keep meaningful parts like "(Interlude)".
            if (JunkWordsRegex().IsMatch(inner) || FeatRegex().IsMatch(" " + inner) ||
                inner.StartsWith("feat", StringComparison.OrdinalIgnoreCase) ||
                inner.StartsWith("ft", StringComparison.OrdinalIgnoreCase) ||
                inner.Contains("remaster", StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            return m.Value;
        });
        t = DashSuffixRegex().Replace(t, string.Empty);
        t = FeatRegex().Replace(t, string.Empty);
        t = t.Replace('“', '"').Replace('”', '"').Replace('’', '\'').Trim(' ', '-', '|', '"');
        return Regex.Replace(t, @"\s{2,}", " ");
    }

    public static string CleanArtist(string artist)
    {
        var a = ChannelSuffixRegex().Replace(artist.Trim(), string.Empty).Trim();
        return a;
    }

    public static string PrimaryArtist(string artist)
    {
        var cleaned = FeatRegex().Replace(CleanArtist(artist), string.Empty);
        var parts = ArtistSplitRegex().Split(cleaned);
        return parts.Length > 0 && parts[0].Trim().Length > 0 ? parts[0].Trim() : cleaned;
    }

    /// <summary>Candidate queries ordered from most to least specific; duplicates removed.</summary>
    public static IReadOnlyList<LyricsQuery> BuildQueries(TrackInfo track)
    {
        var list = new List<LyricsQuery>();
        void Add(string title, string artist, string? album)
        {
            title = title.Trim();
            artist = artist.Trim();
            if (title.Length == 0) return;
            if (list.Any(q => string.Equals(q.Title, title, StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(q.Artist, artist, StringComparison.OrdinalIgnoreCase) &&
                              string.Equals(q.Album ?? "", album ?? "", StringComparison.OrdinalIgnoreCase)))
                return;
            list.Add(new LyricsQuery(title, artist, string.IsNullOrWhiteSpace(album) ? null : album, track.Duration));
        }

        var rawTitle = track.Title;
        var rawArtist = track.Artist;
        var album = track.Album;

        // "Artist - Title" packed into the title (common for YouTube videos in browsers).
        string? splitArtist = null, splitTitle = null;
        var dash = rawTitle.IndexOf(" - ", StringComparison.Ordinal);
        if (dash < 0) dash = rawTitle.IndexOf(" – ", StringComparison.Ordinal);
        if (dash > 0)
        {
            splitArtist = rawTitle[..dash].Trim();
            splitTitle = rawTitle[(dash + 3)..].Trim();
        }

        var artistLooksLikeChannel = string.IsNullOrWhiteSpace(rawArtist) ||
                                     ChannelSuffixRegex().IsMatch(rawArtist) ||
                                     (splitArtist != null && track.IsBrowserSource);

        Add(rawTitle, rawArtist, album);
        Add(CleanTitle(rawTitle), CleanArtist(rawArtist), album);

        if (splitArtist != null && splitTitle != null && artistLooksLikeChannel)
        {
            Add(CleanTitle(splitTitle), CleanArtist(splitArtist), null);
            Add(CleanTitle(splitTitle), PrimaryArtist(splitArtist), null);
        }

        Add(CleanTitle(rawTitle), PrimaryArtist(rawArtist), null);
        return list;
    }

    /// <summary>Lower-case alphanumerics only; used for fuzzy comparisons.</summary>
    public static string Simplify(string s)
    {
        var chars = s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray();
        return new string(chars);
    }

    /// <summary>0..1 similarity based on simplified containment and common prefix.</summary>
    public static double Similarity(string a, string b)
    {
        var x = Simplify(a);
        var y = Simplify(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        if (x == y) return 1;
        if (x.Contains(y) || y.Contains(x)) return 0.85 * Math.Min(x.Length, y.Length) / Math.Max(x.Length, y.Length) + 0.15;
        // Character bigram Dice coefficient.
        var bx = Bigrams(x);
        var by = Bigrams(y);
        if (bx.Count == 0 || by.Count == 0) return 0;
        var inter = bx.Intersect(by).Count();
        return 2.0 * inter / (bx.Count + by.Count);
    }

    private static HashSet<string> Bigrams(string s)
    {
        var set = new HashSet<string>();
        for (var i = 0; i + 1 < s.Length; i++) set.Add(s.Substring(i, 2));
        return set;
    }
}
