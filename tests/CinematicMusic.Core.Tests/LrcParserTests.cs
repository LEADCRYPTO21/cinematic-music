using CinematicMusic.Core.Lyrics;

namespace CinematicMusic.Core.Tests;

public class LrcParserTests
{
    [Fact]
    public void ParsesBasicLinesAndEndTimes()
    {
        var doc = LrcParser.Parse("[00:01.00]Hello\n[00:03.50]World\n");
        Assert.True(doc.IsSynced);
        var lines = doc.Lines.Where(l => !l.IsInterlude).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(TimeSpan.FromSeconds(1), lines[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(3.5), lines[0].End);
        Assert.Equal("World", lines[1].Text);
        Assert.True(lines[1].End > lines[1].Start);
    }

    [Fact]
    public void HandlesMultipleTimestampsMetadataAndFractions()
    {
        var text = "[ar:Someone]\n[ti:Song]\n[offset:+250]\n[00:10.5][00:30.123]Chorus\n[00:20.00]Verse";
        var doc = LrcParser.Parse(text);
        var lines = doc.Lines.Where(l => !l.IsInterlude).ToList();
        Assert.Equal(new[] { "Chorus", "Verse", "Chorus" }, lines.Select(l => l.Text));
        Assert.Equal(TimeSpan.FromMilliseconds(10500), lines[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(30123), lines[2].Start);
        Assert.Equal(250, doc.FileOffsetMs);
        Assert.Equal("Someone", doc.Artist);
        Assert.Equal("Song", doc.Title);
    }

    [Fact]
    public void BlankTimestampEndsPreviousLine()
    {
        var doc = LrcParser.Parse("[00:01.00]Sing\n[00:03.00]\n[00:20.00]Again");
        var first = doc.Lines.First(l => l.Text == "Sing");
        Assert.Equal(TimeSpan.FromSeconds(3), first.End);
        // 17 s gap → interlude inserted at 3 s.
        var interlude = Assert.Single(doc.Lines, l => l.IsInterlude);
        Assert.Equal(TimeSpan.FromSeconds(3), interlude.Start);
        Assert.Equal(TimeSpan.FromSeconds(20), interlude.End);
    }

    [Fact]
    public void InsertsIntroInterludeForLateFirstLine()
    {
        var doc = LrcParser.Parse("[00:15.00]First words\n[00:17.00]Second");
        Assert.True(doc.Lines[0].IsInterlude);
        Assert.Equal(TimeSpan.FromSeconds(15), doc.Lines[0].End);
        Assert.Equal(0, doc.FindLineIndex(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, doc.FindLineIndex(TimeSpan.FromSeconds(15.2)));
    }

    [Fact]
    public void ParsesEnhancedWordTiming()
    {
        var doc = LrcParser.Parse("[00:01.00]<00:01.00>Hello <00:01.60>bright <00:02.20>world<00:03.00>\n[00:04.00]Next");
        var line = doc.Lines.First(l => !l.IsInterlude);
        Assert.True(line.HasWordTiming);
        Assert.Equal("Hello bright world", line.Text);
        Assert.Equal(3, line.Words.Count);
        Assert.Equal(TimeSpan.FromSeconds(1.6), line.Words[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(2.2), line.Words[1].End);
        Assert.Equal(TimeSpan.FromSeconds(3.0), line.Words[2].End);
    }

    [Fact]
    public void FindLineIndexUsesBinarySearch()
    {
        var doc = LrcParser.Parse("[00:01.00]a\n[00:02.00]b\n[00:03.00]c");
        Assert.Equal(-1, doc.FindLineIndex(TimeSpan.FromSeconds(0.5)));
        Assert.Equal(0, doc.FindLineIndex(TimeSpan.FromSeconds(1.0)));
        Assert.Equal(1, doc.FindLineIndex(TimeSpan.FromSeconds(2.9)));
        Assert.Equal(2, doc.FindLineIndex(TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void PlainTextIsUnsynced()
    {
        var doc = LrcParser.Parse("Line one\r\n\r\nLine two");
        Assert.False(doc.IsSynced);
        Assert.Equal(2, doc.Lines.Count);
        Assert.Equal(-1, doc.FindLineIndex(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void EstimatedWordsSpanTheLine()
    {
        var doc = LrcParser.Parse("[00:10.00]one two three four\n[00:13.00]next");
        var words = doc.Lines.First(l => !l.IsInterlude).GetWordsOrEstimate();
        Assert.Equal(4, words.Count);
        Assert.Equal(TimeSpan.FromSeconds(10), words[0].Start);
        Assert.True(words[^1].End <= TimeSpan.FromSeconds(13));
        for (var i = 1; i < words.Count; i++) Assert.Equal(words[i - 1].End, words[i].Start);
    }
}
