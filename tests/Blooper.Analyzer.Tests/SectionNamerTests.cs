using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class SectionNamerTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    /// <summary>A song of 20-second chapters: (label, lyric lines; none = instrumental), lines spread over the chapter.</summary>
    private static AnalysisManifest Song(params (string Label, string[] Lines)[] sections)
    {
        var all = new List<LyricLine>();
        var chapters = sections.Select((s, i) =>
        {
            var lines = s.Lines.Select((text, k) =>
            {
                var start = i * 20 + 1 + k * (18.0 / s.Lines.Length);
                return new LyricLine(text, S(start), S(start + 18.0 / s.Lines.Length - 0.2));
            }).ToList();
            all.AddRange(lines);
            return new Chapter(i, S(i * 20), S(i * 20 + 20), 120, [], []) { Label = s.Label, Lyrics = lines };
        }).ToList();
        return new AnalysisManifest(new Song("Some Artist - Rolling Home.mp3", S(sections.Length * 20), 44100, 2),
            DateTimeOffset.Now, AnalysisManifest.CurrentVersion, chapters)
        {
            Lyrics = new Lyrics("vocals.wav", all) { Origin = LyricsOrigin.Transcribed },
        };
    }

    private static readonly string[] Chorus = ["We keep on rolling home", "Through the night and through the rain", "We keep on rolling home"];
    private static readonly string[] Verse1 = ["I left the city in the morning light", "Nothing in my pockets but a song", "The road was long"];
    private static readonly string[] Verse2 = ["A stranger gave me shelter for a while", "Told me stories of the sea", "And set me free"];
    private static readonly string[] Bridge = ["Maybe someday I will understand", "Why the wheels keep turning", "Under my hand"];

    [Fact]
    public void NamesAClassicSongForm()
    {
        var song = Song(("A", []), ("B", Verse1), ("C", Chorus), ("B", Verse2), ("C", Chorus), ("D", Bridge), ("C", Chorus), ("A", []));
        Assert.Equal(["Intro", "Verse 1", "Chorus 1", "Verse 2", "Chorus 2", "Bridge", "Chorus 3", "Outro"],
            SectionNamer.Names(song, "Rolling Home"));
    }

    [Fact]
    public void FindsAPreChorusAndAnInstrumentalBreak()
    {
        string[] pre = ["And I can feel it coming", "Closer every day"];
        string[] pre2 = ["And I can see it shining", "Brighter every day"];
        var song = Song(("A", Verse1), ("B", pre), ("C", Chorus), ("A", Verse2), ("B", pre2), ("C", Chorus), ("D", []), ("C", Chorus));
        Assert.Equal(["Verse 1", "Pre-chorus 1", "Chorus 1", "Verse 2", "Pre-chorus 2", "Chorus 2", "Instrumental", "Chorus 3"],
            SectionNamer.Names(song, null));
    }

    [Fact]
    public void ChorusLinesUnderAnotherLabelAreStillTheChorus()
    {
        // the chord labels split the last chorus off (a key change): its words still make it the chorus
        var song = Song(("A", Verse1), ("B", Chorus), ("A", Verse2), ("B", Chorus), ("E", Chorus));
        Assert.Equal(["Verse 1", "Chorus 1", "Verse 2", "Chorus 2", "Chorus 2"], SectionNamer.Names(song, null));
    }

    [Fact]
    public void WithoutLyricsEverythingIsInstrumentalBetweenIntroAndOutro()
    {
        var song = Song(("A", []), ("B", []), ("A", []));
        Assert.Equal(["Intro", "Instrumental", "Outro"], SectionNamer.Names(song, null));
    }

    [Fact]
    public void AUserNameWinsOverTheAutomaticOne()
    {
        var song = SectionNamer.Name(Song(("A", Verse1), ("B", Chorus), ("A", Verse2), ("B", Chorus)));
        Assert.Equal("Chorus 1", song.Chapters[1].DisplayName);
        Assert.Equal("Refrain", (song.Chapters[1] with { Name = "Refrain" }).DisplayName);
    }

    [Theory]
    [InlineData("Falling in the deep tonight", "Rolling in the deep", true)]
    [InlineData("Nothing like the deep", "Rolling in the deep", false)]
    [InlineData("Help me", "Help", true)]
    public void TheTitleMayBeMisheardByOneWord(string line, string title, bool expected) =>
        Assert.Equal(expected, SectionNamer.Contains(SectionNamer.Words(line), SectionNamer.Words(title)));
}
