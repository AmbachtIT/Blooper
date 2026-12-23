using Blooper.Analyzer.Library;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class ChordEditorTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    /// <summary>Two chapters of 2 bars of 4 beats at 120 BPM (a beat a half second): chords per beat.</summary>
    private static AnalysisManifest Song(params string[] beatChords)
    {
        Chapter Chapter(int index, int firstBar)
        {
            var measures = Enumerable.Range(firstBar, 2).Select(b => new Measure(b, S(b * 2), S(b * 2 + 2), 120)
            {
                Beats = Enumerable.Range(0, 4).Select(i => S(b * 2 + i * 0.5)).ToList(),
            }).ToList();
            var chords = Enumerable.Range(firstBar * 4, 8).Select(i => new ChordSpan(S(i * 0.5), S(i * 0.5 + 0.5), beatChords[i])).ToList();
            return new Chapter(index, S(firstBar * 2), S(firstBar * 2 + 4), 120, measures, []) { Chords = chords };
        }
        return new AnalysisManifest(new Song("song.mp3", S(8), 44100, 2), DateTimeOffset.Now, AnalysisManifest.CurrentVersion,
            [Chapter(0, 0), Chapter(1, 2)]);
    }

    private static string Beats(AnalysisManifest m) =>
        string.Join(" ", Enumerable.Range(0, 16).Select(i => ChordEditor.RunAt(m, S(i * 0.5 + 0.1))?.Label ?? "-"));

    private static readonly string[] Start = ["C", "C", "C", "C", "G", "G", "G", "G", "Am", "Am", "Am", "Am", "F", "F", "F", "F"];

    [Fact]
    public void RunsJoinBeatsAndChapters()
    {
        var song = Song(["C", "C", "C", "C", "G", "G", "G", "G", "G", "G", "Am", "Am", "F", "F", "F", "F"]);
        Assert.Equal([("C", 0.0, 2.0), ("G", 2.0, 5.0), ("Am", 5.0, 6.0), ("F", 6.0, 8.0)],
            ChordEditor.Runs(song).Select(r => (r.Label, r.Start.TotalSeconds, r.End.TotalSeconds)));
    }

    [Fact]
    public void ChangingAChordRenamesItsWholeLength()
    {
        var edited = ChordEditor.Change(Song(Start), S(2.7), "Em");
        Assert.Equal("C C C C Em Em Em Em Am Am Am Am F F F F", Beats(edited));
        Assert.NotNull(edited.ChordsEdited);
    }

    [Fact]
    public void MovingAChangeEarlierTakesOverTheChordBefore()
    {
        var edited = ChordEditor.MoveChange(Song(Start), S(2), S(1));
        Assert.Equal("C C G G G G G G Am Am Am Am F F F F", Beats(edited));
    }

    [Fact]
    public void MovingAChangeLaterLetsTheChordBeforeLastLonger_AcrossAChapter()
    {
        var edited = ChordEditor.MoveChange(Song(Start), S(4), S(4.5));
        Assert.Equal("C C C C G G G G G Am Am Am F F F F", Beats(edited));
        Assert.Equal(S(4), edited.Chapters[1].Start);
        Assert.Contains(edited.Chapters[1].Chords, s => s.Label == "G" && s.Start == S(4));
    }

    [Fact]
    public void AMoveKeepsABeatOfEachChord()
    {
        var song = Song(Start);
        Assert.Equal("C G G G G G G G Am Am Am Am F F F F", Beats(ChordEditor.MoveChange(song, S(2), S(-3))));
        Assert.Equal("C C C C G G G G G G G Am F F F F", Beats(ChordEditor.MoveChange(song, S(4), S(7))));
    }

    [Fact]
    public void TheFirstChordHasNoChangeToMove()
    {
        var song = Song(Start);
        Assert.Same(song, ChordEditor.MoveChange(song, S(0), S(1)));
    }

    private static readonly string[] Twice = ["C", "C", "C", "C", "G", "G", "G", "G", "C", "C", "C", "C", "G", "G", "Am", "Am"];

    [Fact]
    public void ReplacesEveryChordOfALabel()
    {
        var edited = ChordEditor.ReplaceAll(Song(Twice), "C", "Cmaj7");
        Assert.Equal("Cmaj7 Cmaj7 Cmaj7 Cmaj7 G G G G Cmaj7 Cmaj7 Cmaj7 Cmaj7 G G Am Am", Beats(edited));
        Assert.NotNull(edited.ChordsEdited);
    }

    [Fact]
    public void ReplacesOnlyInTheChaptersGiven()
    {
        var edited = ChordEditor.ReplaceAll(Song(Twice), "G", "Em", new HashSet<int> { 1 });
        Assert.Equal("C C C C G G G G C C C C Em Em Am Am", Beats(edited));
    }

    [Fact]
    public void AReplaceOfAnAbsentChordChangesNothing()
    {
        var song = Song(Twice);
        Assert.Same(song, ChordEditor.ReplaceAll(song, "F", "Dm"));
    }

    [Fact]
    public void CountsHowOftenEachChordIsPlayed()
        => Assert.Equal([("C", 2), ("G", 2), ("Am", 1)], ChordEditor.Used(Song(Twice)));

    [Fact]
    public void SnapsToTheNearestBeat() => Assert.Equal(S(1.5), ChordEditor.Snap(Song(Start), S(1.6)));

    [Theory]
    [InlineData("C", "major", "C Dm Em F G Am Bdim")]
    [InlineData("A", "minor", "Am Bdim C Dm Em F G")]
    public void TheKeysOwnChords(string tonic, string mode, string expected)
        => Assert.Equal(expected, string.Join(" ", ChordEditor.Diatonic(new Scale(tonic, mode))));
}
