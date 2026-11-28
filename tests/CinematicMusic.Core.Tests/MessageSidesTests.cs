using CinematicMusic.Core.Lyrics;

namespace CinematicMusic.Core.Tests;

public class MessageSidesTests
{
    private static LyricsDocument Song(int lines, string salt = "")
    {
        var lrc = string.Join("\n", Enumerable.Range(0, lines).Select(i => $"[{i / 60:00}:{i % 60:00}.00]line {i} {salt}"));
        return LrcParser.Parse(lrc);
    }

    private static List<bool> RealSides(LyricsDocument doc, bool[] sent) =>
        doc.Lines.Select((l, i) => (l, i)).Where(x => !x.l.IsInterlude).Select(x => sent[x.i]).ToList();

    [Fact]
    public void NeverMoreThanFourInARowAndGroupingMatchesSides()
    {
        for (var song = 0; song < 50; song++)
        {
            var doc = Song(60, "s" + song);
            var (sent, grouped) = MessageSides.Assign(doc.Lines);
            var sides = RealSides(doc, sent);
            var run = 1;
            for (var i = 1; i < sides.Count; i++)
            {
                run = sides[i] == sides[i - 1] ? run + 1 : 1;
                Assert.True(run <= MessageSides.MaxRun);
            }
            var real = doc.Lines.Select((l, i) => (l, i)).Where(x => !x.l.IsInterlude).Select(x => x.i).ToList();
            Assert.False(grouped[real[0]]);
            for (var k = 1; k < real.Count; k++)
                Assert.Equal(sent[real[k]] == sent[real[k - 1]], grouped[real[k]]);
        }
    }

    [Fact]
    public void IsRandomNotAStrictPattern()
    {
        // The old rule flipped after every 2 lines; random sides must produce varied run lengths.
        var runLengths = new HashSet<int>();
        for (var song = 0; song < 30; song++)
        {
            var doc = Song(40, "r" + song);
            var sides = RealSides(doc, MessageSides.Assign(doc.Lines).Sent);
            var run = 1;
            for (var i = 1; i < sides.Count; i++)
            {
                if (sides[i] == sides[i - 1]) run++;
                else { runLengths.Add(run); run = 1; }
            }
        }
        Assert.Contains(1, runLengths);
        Assert.Contains(2, runLengths);
        Assert.Contains(3, runLengths);
    }

    [Fact]
    public void SameSongAlwaysGetsTheSamePattern()
    {
        var a = MessageSides.Assign(Song(30, "x").Lines).Sent;
        var b = MessageSides.Assign(Song(30, "x").Lines).Sent;
        Assert.Equal(a, b);
    }
}
