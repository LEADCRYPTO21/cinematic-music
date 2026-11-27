namespace CinematicMusic.Core.Lyrics;

/// <summary>A single timed word (from enhanced LRC) or an estimated word.</summary>
public sealed class LyricWord
{
    public LyricWord(string text, TimeSpan start, TimeSpan end)
    {
        Text = text;
        Start = start;
        End = end;
    }

    public string Text { get; }
    public TimeSpan Start { get; internal set; }
    public TimeSpan End { get; internal set; }
}

public sealed class LyricLine
{
    public LyricLine(TimeSpan start, string text)
    {
        Start = start;
        Text = text;
    }

    public TimeSpan Start { get; internal set; }

    /// <summary>When the line stops being "current" (start of the next line, or an explicit blank marker).</summary>
    public TimeSpan End { get; internal set; } = TimeSpan.MaxValue;

    public string Text { get; }

    /// <summary>Word timings. Present only when the source has real per-word timing (enhanced LRC).</summary>
    public List<LyricWord> Words { get; } = new();

    public bool HasWordTiming => Words.Count > 0;

    /// <summary>An instrumental gap marker, rendered as animated dots.</summary>
    public bool IsInterlude { get; init; }

    public TimeSpan Duration => End == TimeSpan.MaxValue ? TimeSpan.FromSeconds(5) : End - Start;

    /// <summary>
    /// Approximate word timing for line-synced lyrics. Words are weighted by length and the
    /// singing span is capped so that long instrumental tails don't stretch the fill.
    /// </summary>
    public IReadOnlyList<LyricWord> GetWordsOrEstimate()
    {
        if (HasWordTiming) return Words;

        var tokens = Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return Array.Empty<LyricWord>();

        var available = Duration.TotalSeconds;
        var natural = Math.Clamp(Text.Length * 0.075 + 0.6, 1.0, 8.0);
        var span = Math.Max(0.4, Math.Min(available * 0.92, natural));

        var weights = tokens.Select(t => Math.Max(2.0, t.Length) + 1.0).ToArray();
        var total = weights.Sum();
        var result = new List<LyricWord>(tokens.Length);
        var cursor = Start.TotalSeconds;
        for (var i = 0; i < tokens.Length; i++)
        {
            var len = span * weights[i] / total;
            result.Add(new LyricWord(tokens[i], TimeSpan.FromSeconds(cursor), TimeSpan.FromSeconds(cursor + len)));
            cursor += len;
        }
        return result;
    }
}

public enum LyricsSource
{
    None,
    LrcLib,
    LocalFile,
}

public sealed class LyricsDocument
{
    public LyricsDocument(IReadOnlyList<LyricLine> lines, bool isSynced)
    {
        Lines = lines;
        IsSynced = isSynced;
    }

    public IReadOnlyList<LyricLine> Lines { get; }
    public bool IsSynced { get; }
    public bool IsInstrumental { get; init; }
    public LyricsSource Source { get; init; }

    /// <summary>Offset declared inside the LRC file ([offset:+/-ms]). Positive = lyrics earlier.</summary>
    public int FileOffsetMs { get; init; }

    public string? Title { get; init; }
    public string? Artist { get; init; }

    public bool IsEmpty => Lines.Count == 0 && !IsInstrumental;

    public static LyricsDocument Instrumental(LyricsSource source) =>
        new(Array.Empty<LyricLine>(), false) { IsInstrumental = true, Source = source };

    /// <summary>Index of the line active at <paramref name="position"/>, or -1 before the first line.</summary>
    public int FindLineIndex(TimeSpan position)
    {
        if (!IsSynced || Lines.Count == 0) return -1;
        int lo = 0, hi = Lines.Count - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (Lines[mid].Start <= position)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return found;
    }
}
