using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class LyricsReaderTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void PlainTextIsUntimed()
    {
        var (lyrics, warnings) = LyricsReader.Parse("First line\n\n  second line of the verse  \r\n", "x.txt");

        Assert.False(lyrics.IsTimed);
        Assert.Equal(["First line", "second line of the verse"], lyrics.Lines.Select(l => l.Text));
        Assert.All(lyrics.Lines, l => Assert.Null(l.Start));
        Assert.Empty(warnings);
    }

    [Fact]
    public void LrcLinesGetStartAndEnd()
    {
        var (lyrics, _) = LyricsReader.Parse("""
            [ar:Test Artist]
            [ti:Test Song]
            [00:12.50]First line
            [00:15.00]second line of the verse
            [00:20.00]
            [01:02.3]Third line
            """, "x.lrc");

        Assert.True(lyrics.IsTimed);
        Assert.Equal("Test Artist", lyrics.Tags["ar"]);
        Assert.Equal(3, lyrics.Lines.Count);
        Assert.Equal(S(12.5), lyrics.Lines[0].Start);
        Assert.Equal(S(15), lyrics.Lines[0].End);
        Assert.Equal(S(20), lyrics.Lines[1].End); // empty timed line ends the previous one
        Assert.Equal(S(62.3), lyrics.Lines[2].Start);
        Assert.Null(lyrics.Lines[2].End);
    }

    [Fact]
    public void RepeatedTimestampsRepeatTheLineInTimeOrder()
    {
        var (lyrics, _) = LyricsReader.Parse("[00:10.00][00:40.00]Chorus\n[00:20.00]Verse", "x.lrc");

        Assert.Equal(["Chorus", "Verse", "Chorus"], lyrics.Lines.Select(l => l.Text));
        Assert.Equal([S(10), S(20), S(40)], lyrics.Lines.Select(l => l.Start!.Value));
    }

    [Fact]
    public void PositiveOffsetMakesLyricsAppearSooner()
    {
        var (lyrics, _) = LyricsReader.Parse("[offset:+500]\n[00:10.00]Line\n[00:00.20]Early", "x.lrc");

        Assert.Equal(TimeSpan.Zero, lyrics.Lines[0].Start); // clamped at zero
        Assert.Equal(S(9.5), lyrics.Lines[1].Start);
    }

    [Fact]
    public void EnhancedLrcGivesWordTiming()
    {
        var (lyrics, _) = LyricsReader.Parse(
            "[00:10.00]<00:10.00>one <00:10.60>two <00:11.20>three<00:12.00>\n[00:14.00]Next", "x.lrc");

        var line = lyrics.Lines[0];
        Assert.Equal("one two three", line.Text);
        Assert.Equal(["one", "two", "three"], line.Words.Select(w => w.Text));
        Assert.Equal(S(10.6), line.Words[1].Start);
        Assert.Equal(S(11.2), line.Words[1].End);
        Assert.Equal(S(12), line.Words[2].End); // trailing tag marks the end
        Assert.Empty(lyrics.Lines[1].Words);
    }

    [Fact]
    public void LastWordEndsAtLineEndWithoutTrailingTag()
    {
        var (lyrics, _) = LyricsReader.Parse("[00:10.00]<00:10.00>One <00:11.00>two\n[00:13.00]Next", "x.lrc");

        Assert.Equal(S(13), lyrics.Lines[0].Words[^1].End);
    }

    [Fact]
    public void ColonCentisecondsAndMillisecondsParse()
    {
        var (lyrics, _) = LyricsReader.Parse("[00:01:50]a\n[00:02.125]b\n[00:03]c", "x.lrc");

        Assert.Equal([S(1.5), S(2.125), S(3)], lyrics.Lines.Select(l => l.Start!.Value));
    }

    [Fact]
    public void UntimedLineInLrcIsReported()
    {
        var (lyrics, warnings) = LyricsReader.Parse("[00:01.00]a\nstray credits line", "x.lrc");

        Assert.Single(lyrics.Lines);
        Assert.Single(warnings);
        Assert.Contains("stray credits line", warnings[0]);
    }

    [Fact]
    public void TxtFileWithTimestampsIsReadAsLrc()
    {
        var (lyrics, _) = LyricsReader.Parse("[00:05.00]Timed anyway", "x.txt");

        Assert.Equal(S(5), lyrics.Lines[0].Start);
    }

    [Fact]
    public void LinesAreAssignedToTheChapterTheyStartIn()
    {
        var (lyrics, _) = LyricsReader.Parse("[00:00.10]pickup\n[00:05.00]a\n[00:15.00]b\n[00:40.00]outro", "x.lrc");
        Chapter Ch(int i, double from, double to) => new(i, S(from), S(to), 120, [], []);
        var first = Ch(0, 0.5, 10);
        var last = Ch(1, 10, 30);

        Assert.Equal(["pickup", "a"], LyricsReader.ForChapter(lyrics, first, isFirst: true, isLast: false).Select(l => l.Text));
        Assert.Equal(["b", "outro"], LyricsReader.ForChapter(lyrics, last, isFirst: false, isLast: true).Select(l => l.Text));
    }

    [Fact]
    public void FindsLyricsNextToTheSong()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var song = Path.Combine(dir, "Song.mp3");
            Assert.Null(LyricsReader.FindNextTo(song));

            File.WriteAllText(Path.Combine(dir, "Song.txt"), "x");
            Assert.EndsWith("Song.txt", LyricsReader.FindNextTo(song));

            File.WriteAllText(Path.Combine(dir, "Song.lrc"), "[00:01.00]x");
            Assert.EndsWith("Song.lrc", LyricsReader.FindNextTo(song)); // .lrc wins
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
