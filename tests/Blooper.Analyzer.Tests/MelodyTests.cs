using Blooper.Analyzer.Library;
using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class MelodyTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    private static MelodyNote Note(double start, double end, int midi, double confidence = 0.9, double cents = 0)
        => new(S(start), S(end), midi, confidence) { Cents = cents };

    private static LyricLine Line(double start, double end, params (string Text, double Start)[] words)
        => new(string.Join(" ", words.Select(w => w.Text)), S(start), S(end))
        {
            Words = words.Select(w => new LyricWord(w.Text, S(w.Start), null)).ToList(),
        };

    [Fact]
    public void ParsesTheScriptOutput()
    {
        var m = MelodyDetector.Parse("""
            {"frame_seconds":0.01,"notes":[{"start":1.0,"end":1.5,"midi":65,"confidence":0.9,"cents":-12.5}],
             "sung":[[0.9,1.6]],"voiced_seconds":3.0,"confident_seconds":0.5,"trackers":"t"}
            """);
        var n = Assert.Single(m.Notes);
        Assert.Equal((65, -12.5), (n.Midi, n.Cents));
        Assert.Equal(S(0.9), Assert.Single(m.Sung).Start);
    }

    [Fact]
    public void LineGetsItsMelodyOnlyWhenTheSingingIsCovered()
    {
        var line = Line(1, 3, ("la", 1.0), ("la", 2.0));
        var notes = new[] { Note(1.0, 1.6, 60), Note(1.6, 2.2, 62), Note(2.2, 2.8, 64) };
        var covered = new Melody(notes, 2, 1.8, "t") { Sung = [new TimeRange(S(1.0), S(3.0))] };
        Assert.NotNull(ChordSheet.LineMelody(covered, line, null));

        // the same notes, but singing heard for twice as long: too much is missing
        var gaps = covered with { Sung = [new TimeRange(S(0.8), S(3.0)), new TimeRange(S(3.1), S(4.0))] };
        Assert.Null(ChordSheet.LineMelody(gaps, line, S(4.5)));
    }

    [Fact]
    public void UnclearNotesDoNotCount()
    {
        var line = Line(1, 3, ("la", 1.0));
        var sung = new[] { new TimeRange(S(1.0), S(2.8)) };
        var offPitch = new Melody([Note(1.0, 1.6, 60), Note(1.6, 2.2, 62, cents: 45), Note(2.2, 2.8, 64)], 2, 1.8, "t") { Sung = sung };
        Assert.Null(ChordSheet.LineMelody(offPitch, line, null)); // the off-pitch note drops out: only 2 notes left
    }

    [Theory]
    [InlineData(64, "E4", false, 30, 0)]  // bottom line of the treble staff
    [InlineData(65, "F4", false, 31, 0)]
    [InlineData(70, "Bb4", false, 34, -1)] // B line with a flat
    [InlineData(66, "F#4", false, 31, 1)]
    [InlineData(52, "E3", true, 30, 0)]   // male range: written an octave up
    public void NotesSitOnTheRightStaffPosition(int midi, string name, bool male, int step, int accidental)
    {
        var lines = new[] { new SheetLine(SheetLineKind.Melody, "") { Notes = [new SheetNote(0, 1, male ? 50 : 70, "x")] } };
        var staff = new MelodyStaff(10, 6, 40, lines);
        Assert.Equal(male, staff.OctaveDown);
        Assert.Equal((step, accidental), staff.Position(new SheetNote(0, 1, midi, name)));
    }

    [Fact]
    public void MelodyChordsAndLyricStayOnOnePage()
    {
        var lines = new[]
        {
            new SheetLine(SheetLineKind.Melody, "C4"), new SheetLine(SheetLineKind.Chords, "C"),
            new SheetLine(SheetLineKind.Lyric, "la"), new SheetLine(SheetLineKind.Lyric, "la"),
        };
        Assert.Equal([3, 1], TabsPdf.Blocks(lines).Select(b => b.Count).ToArray());
    }

    [Fact]
    public void InKeyShareIsWeightedByDuration()
    {
        var m = new Melody([Note(0, 3, 65), Note(3, 4, 66)], 4, 4, "t"); // F (in F major) 3 s, F# 1 s
        Assert.Equal(0.75, ChordSheet.InKeyShare(m, new Scale("F", "major")), 6);
    }
}

public class NoteTranscriberTests
{
    [Fact]
    public void ParsesStemsInOrderWithNotesSorted()
    {
        var json = """
            {"transcriber": "basic-pitch (ICASSP 2022)", "stems": {
              "other": [{"start": 1.0, "end": 2.0, "midi": 64, "velocity": 0.5}],
              "bass": [{"start": 0.5, "end": 1.0, "midi": 40, "velocity": 0.9}, {"start": 0.0, "end": 0.5, "midi": 38, "velocity": 0.8}]}}
            """;
        var stems = NoteTranscriber.Parse(json);
        Assert.Equal(["bass", "other"], stems.Select(s => s.Stem).ToArray());
        Assert.Equal([38, 40], stems[0].Notes.Select(n => n.Midi).ToArray());
        Assert.Equal(TimeSpan.FromSeconds(1), stems[1].Notes[0].Start);
        Assert.Equal(0.5, stems[1].Notes[0].Velocity);
        Assert.Equal("basic-pitch (ICASSP 2022)", stems[0].Transcriber);
    }
}
