using Blooper.Analyzer.Library;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class ChordPatternTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    /// <summary>One bar of 4 beats (a half second each): C for two beats, Am for two.</summary>
    private static AnalysisManifest Song()
    {
        var bar = new Measure(0, S(0), S(2), 120) { Beats = [S(0), S(0.5), S(1), S(1.5)] };
        var chapter = new Chapter(0, S(0), S(2), 120, [bar], [])
        {
            Chords = [new ChordSpan(S(0), S(1), "C"), new ChordSpan(S(1), S(2), "Am")],
        };
        return new AnalysisManifest(new Song("song.mp3", S(2), 44100, 2), DateTimeOffset.Now, AnalysisManifest.CurrentVersion, [chapter]);
    }

    [Theory]
    [InlineData("C", 0, new[] { 48, 52, 55 })]
    [InlineData("Am", 0, new[] { 57, 60, 64 })]
    [InlineData("G7", 1, new[] { 67, 71, 74, 77 })]
    [InlineData("D/F#", 0, new[] { 42, 50, 54, 57 })]
    [InlineData("C¹", -1, new[] { 36, 40, 43 })]
    [InlineData("N", 0, new int[0])]
    public void VoicesChordsInRootPosition(string label, int octave, int[] keys)
        => Assert.Equal(keys, ChordPattern.Voicing(label, octave));

    [Fact]
    public void ABlockChordLastsAsLongAsTheChord()
    {
        var notes = new ChordPattern().Notes(Song());
        Assert.Equal([(0.0, 1.0, 48), (0.0, 1.0, 52), (0.0, 1.0, 55), (1.0, 2.0, 57), (1.0, 2.0, 60), (1.0, 2.0, 64)],
            notes.Select(n => (n.Start, n.End, n.Key)));
    }

    [Fact]
    public void AnArpeggioUpPlaysEighthsOnTheBeat()
    {
        var notes = new ChordPattern(ChordStyle.ArpeggioUp, NotesPerBeat: 2).Notes(Song()).Where(n => n.Start < 1).ToList();
        Assert.Equal([0.0, 0.25, 0.5, 0.75], notes.Select(n => n.Start));
        Assert.Equal([48, 52, 55, 48], notes.Select(n => n.Key));
        Assert.Equal(1.0, notes[^1].End);
    }

    [Fact]
    public void AnArpeggioUpAndDownTurnsAtTheEnds()
    {
        var notes = new ChordPattern(ChordStyle.ArpeggioUpDown, Octave: 1, NotesPerBeat: 4).Notes(Song()).Where(n => n.Start < 1).ToList();
        Assert.Equal([60, 64, 67, 64, 60, 64, 67, 64], notes.Select(n => n.Key));
    }

    [Fact]
    public void AnArpeggioDownStartsAtTheTop()
        => Assert.Equal([64, 60, 57, 64],
            new ChordPattern(ChordStyle.ArpeggioDown, NotesPerBeat: 2).Notes(Song()).Where(n => n.Start >= 1).Select(n => n.Key));
}
