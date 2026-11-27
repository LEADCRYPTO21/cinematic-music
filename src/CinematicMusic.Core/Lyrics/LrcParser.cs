using System.Globalization;
using System.Text.RegularExpressions;

namespace CinematicMusic.Core.Lyrics;

/// <summary>
/// Parser for LRC lyrics, including multi-timestamp lines ([00:10.00][01:20.00]text),
/// metadata tags ([ar:], [ti:], [offset:]) and enhanced/word-level timing (&lt;00:10.50&gt;word).
/// </summary>
public static partial class LrcParser
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex LineTimeRegex();

    [GeneratedRegex(@"<(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?>")]
    private static partial Regex WordTimeRegex();

    [GeneratedRegex(@"^\[([a-zA-Z#]+):(.*)\]\s*$")]
    private static partial Regex MetaRegex();

    /// <summary>Gap (seconds) after which an interlude marker is inserted.</summary>
    public const double InterludeThresholdSeconds = 7.0;

    public static bool LooksLikeLrc(string? text) =>
        !string.IsNullOrWhiteSpace(text) && LineTimeRegex().IsMatch(text);

    public static LyricsDocument Parse(string text, LyricsSource source = LyricsSource.None)
    {
        if (!LooksLikeLrc(text)) return ParsePlain(text, source);

        var entries = new List<(TimeSpan Time, string Body)>();
        int offsetMs = 0;
        string? title = null, artist = null;

        foreach (var rawLine in SplitLines(text))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            var meta = MetaRegex().Match(line);
            if (meta.Success && !LineTimeRegex().IsMatch(line))
            {
                var tag = meta.Groups[1].Value.ToLowerInvariant();
                var value = meta.Groups[2].Value.Trim();
                switch (tag)
                {
                    case "offset":
                        int.TryParse(value.Replace("+", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out offsetMs);
                        break;
                    case "ti": title = value; break;
                    case "ar": artist = value; break;
                }
                continue;
            }

            // Collect all leading timestamps; the remaining text is the body.
            var times = new List<TimeSpan>();
            var pos = 0;
            while (true)
            {
                var m = LineTimeRegex().Match(line, pos);
                if (!m.Success || m.Index != pos) break;
                times.Add(ToTime(m));
                pos = m.Index + m.Length;
            }
            if (times.Count == 0) continue; // stray non-timed line inside an LRC file

            var body = line[pos..];
            foreach (var t in times) entries.Add((t, body));
        }

        // Stable sort by time (preserves file order for equal timestamps).
        var ordered = entries.Select((e, i) => (e, i)).OrderBy(x => x.e.Time).ThenBy(x => x.i).Select(x => x.e).ToList();

        var lines = new List<LyricLine>();
        var blankMarkers = new List<TimeSpan>();
        foreach (var (time, body) in ordered)
        {
            var parsed = ParseBody(time, body);
            if (parsed is null) blankMarkers.Add(time);
            else lines.Add(parsed);
        }

        // Line end = next line's start, or an earlier blank marker (an explicit "end of line").
        for (var i = 0; i < lines.Count; i++)
        {
            var next = i + 1 < lines.Count ? lines[i + 1].Start : TimeSpan.MaxValue;
            var blank = blankMarkers.Where(b => b > lines[i].Start && b <= next).DefaultIfEmpty(TimeSpan.MaxValue).Min();
            lines[i].End = blank < next ? blank : next;

            if (lines[i].HasWordTiming)
            {
                var last = lines[i].Words[^1];
                if (last.End == TimeSpan.MaxValue || last.End <= last.Start)
                    last.End = lines[i].End == TimeSpan.MaxValue ? last.Start + TimeSpan.FromSeconds(1.2) : lines[i].End;
            }
        }

        if (lines.Count > 0 && lines[^1].End == TimeSpan.MaxValue)
            lines[^1].End = lines[^1].Start + TimeSpan.FromSeconds(Math.Clamp(lines[^1].Text.Length * 0.12 + 1.5, 3, 8));

        var withInterludes = InsertInterludes(lines);
        return new LyricsDocument(withInterludes, isSynced: true)
        {
            Source = source,
            FileOffsetMs = offsetMs,
            Title = title,
            Artist = artist,
        };
    }

    public static LyricsDocument ParsePlain(string? text, LyricsSource source = LyricsSource.None)
    {
        var lines = SplitLines(text ?? string.Empty)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Select(l => new LyricLine(TimeSpan.Zero, l))
            .ToList();
        return new LyricsDocument(lines, isSynced: false) { Source = source };
    }

    private static LyricLine? ParseBody(TimeSpan lineStart, string body)
    {
        var wordMatches = WordTimeRegex().Matches(body);
        if (wordMatches.Count == 0)
        {
            var plain = NormalizeSpaces(body);
            return plain.Length == 0 ? null : new LyricLine(lineStart, plain);
        }

        // Enhanced LRC: "<00:01.00>Hello <00:01.50>world<00:02.10>"
        var words = new List<LyricWord>();
        var segments = new List<(TimeSpan Time, string Text)>();
        var leading = body[..wordMatches[0].Index];
        for (var i = 0; i < wordMatches.Count; i++)
        {
            var m = wordMatches[i];
            var textStart = m.Index + m.Length;
            var textEnd = i + 1 < wordMatches.Count ? wordMatches[i + 1].Index : body.Length;
            segments.Add((ToTime(m), body[textStart..textEnd]));
        }

        if (!string.IsNullOrWhiteSpace(leading))
            segments.Insert(0, (lineStart, leading));

        for (var i = 0; i < segments.Count; i++)
        {
            var (time, segText) = segments[i];
            var trimmed = NormalizeSpaces(segText);
            if (trimmed.Length == 0) continue; // a trailing timestamp just closes the previous word
            var end = i + 1 < segments.Count ? segments[i + 1].Time : TimeSpan.MaxValue;
            // A segment can contain several space-separated words sharing one timestamp.
            var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1 || end == TimeSpan.MaxValue)
            {
                words.Add(new LyricWord(trimmed, time, end));
            }
            else
            {
                var step = (end - time) / parts.Length;
                for (var p = 0; p < parts.Length; p++)
                    words.Add(new LyricWord(parts[p], time + step * p, time + step * (p + 1)));
            }
        }

        if (words.Count == 0) return null;

        var text = string.Join(' ', words.Select(w => w.Text));
        var line = new LyricLine(lineStart, text);
        line.Words.AddRange(words);
        return line;
    }

    private static List<LyricLine> InsertInterludes(List<LyricLine> lines)
    {
        var result = new List<LyricLine>(lines.Count + 4);
        var threshold = TimeSpan.FromSeconds(InterludeThresholdSeconds);

        if (lines.Count > 0 && lines[0].Start > threshold)
        {
            result.Add(new LyricLine(TimeSpan.FromSeconds(0.5), string.Empty) { IsInterlude = true, End = lines[0].Start });
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            result.Add(line);
            if (i + 1 >= lines.Count) continue;

            var next = lines[i + 1];
            // Where the vocal phrase probably ends: explicit end marker, or estimated from text length.
            var explicitEnd = line.End < next.Start ? line.End : (TimeSpan?)null;
            var lastWordEnd = line.HasWordTiming ? line.Words[^1].End : (TimeSpan?)null;
            var estimated = line.Start + TimeSpan.FromSeconds(Math.Clamp(line.Text.Length * 0.09 + 1.2, 2.0, 7.0));
            var phraseEnd = explicitEnd ?? lastWordEnd ?? estimated;
            if (phraseEnd > next.Start) phraseEnd = next.Start;

            if (next.Start - phraseEnd >= threshold)
            {
                line.End = phraseEnd;
                result.Add(new LyricLine(phraseEnd, string.Empty) { IsInterlude = true, End = next.Start });
            }
        }
        return result;
    }

    private static TimeSpan ToTime(Match m)
    {
        var minutes = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        double fraction = 0;
        if (m.Groups[3].Success)
            fraction = double.Parse("0." + m.Groups[3].Value, CultureInfo.InvariantCulture);
        return TimeSpan.FromMilliseconds(Math.Round((minutes * 60 + seconds + fraction) * 1000));
    }

    private static string NormalizeSpaces(string s) =>
        string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static IEnumerable<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
}
