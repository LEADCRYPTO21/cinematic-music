namespace CinematicMusic.Core.Lyrics;

/// <summary>
/// Decides which side ("sent" = right/blue, "received" = left/grey) each lyric line appears on in
/// Messages mode. Sides are random — each line has an even chance of switching — but never more
/// than <see cref="MaxRun"/> lines in a row on one side. The randomness is seeded from the lyrics,
/// so a song always gets the same pattern (seeking or rebuilding doesn't reshuffle bubbles).
/// </summary>
public static class MessageSides
{
    public const int MaxRun = 4;

    /// <param name="lines">Document lines (interludes are skipped and get no side).</param>
    /// <returns>Per line index: Sent (right side) and Grouped (same side as the previous lyric line).</returns>
    public static (bool[] Sent, bool[] Grouped) Assign(IReadOnlyList<LyricLine> lines, double switchChance = 0.5)
    {
        var sent = new bool[lines.Count];
        var grouped = new bool[lines.Count];
        var rng = new Random(StableSeed(lines));

        var side = rng.Next(2) == 0;
        var run = 0;
        var first = true;
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].IsInterlude) continue;

            if (!first && (run >= MaxRun || rng.NextDouble() < switchChance))
            {
                side = !side;
                run = 0;
            }

            sent[i] = side;
            grouped[i] = !first && run > 0;
            run++;
            first = false;
        }
        return (sent, grouped);
    }

    /// <summary>FNV-1a over the lyric text (string.GetHashCode is randomized per process).</summary>
    private static int StableSeed(IReadOnlyList<LyricLine> lines)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var line in lines)
            foreach (var c in line.Text)
            {
                hash ^= c;
                hash *= 16777619u;
            }
            return (int)hash;
        }
    }
}
