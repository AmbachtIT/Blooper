using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class RiffFinderTests
{
    private static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    /// <summary>bars of 4 beats at 120 BPM (2 s a bar).</summary>
    private static Chapter Section(int bars)
    {
        var measures = Enumerable.Range(0, bars).Select(b => new Measure(b, S(b * 2), S(b * 2 + 2), 120)
        {
            Beats = Enumerable.Range(0, 4).Select(i => S(b * 2 + i * 0.5)).ToList(),
        }).ToList();
        return new Chapter(0, S(0), S(bars * 2), 120, measures, []);
    }

    // Seven Nation Army's riff over 2 bars (beats): E E G E D C B
    private static readonly (double Beat, double Beats, int Midi)[] Riff =
        [(0, 1.5, 40), (1.5, 0.5, 40), (2, 0.75, 43), (2.75, 0.75, 40), (3.5, 0.5, 38), (4, 2, 36), (6, 2, 35)];

    private static List<PlayedNote> Repeat(int times, Func<int, int, bool>? drop = null, double jitter = 0)
    {
        var rng = new Random(1);
        var notes = new List<PlayedNote>();
        for (var r = 0; r < times; r++)
            for (var i = 0; i < Riff.Length; i++)
            {
                if (drop?.Invoke(r, i) == true) continue;
                var start = r * 4 + Riff[i].Beat * 0.5 + (rng.NextDouble() - 0.5) * jitter;
                notes.Add(new PlayedNote(S(start), S(start + Riff[i].Beats * 0.5 * 0.9), Riff[i].Midi, 0.8));
            }
        return notes;
    }

    [Fact]
    public void FindsARepeatedLineAsItsPattern()
    {
        var riff = RiffFinder.FindIn(Section(8), new StemNotes("bass", Repeat(4, jitter: 0.03), "t"));
        Assert.NotNull(riff);
        Assert.Equal(2, riff.Bars);
        Assert.Equal(4, riff.Repeats);
        Assert.Equal(Riff.Select(r => r.Midi), riff.Notes.Select(n => n.Midi));
        Assert.Equal(Riff.Select(r => r.Beat), riff.Notes.Select(n => n.Beat));
    }

    [Fact]
    public void ARepeatThatMissesANoteDoesNotChangeThePattern()
    {
        // the transcription lost the G in one repeat and the D in another
        var notes = Repeat(4, (r, i) => r == 1 && i == 2 || r == 3 && i == 4);
        var riff = RiffFinder.FindIn(Section(8), new StemNotes("guitar", notes, "t"))!;
        Assert.Equal(Riff.Select(r => r.Midi), riff.Notes.Select(n => n.Midi));
        Assert.True(riff.Agreement < 1);
    }

    [Fact]
    public void ChordsAreNoRiff()
    {
        var notes = Enumerable.Range(0, 32).SelectMany(b => new[] { 60, 64, 67 }
            .Select(k => new PlayedNote(S(b * 0.5), S(b * 0.5 + 1.5), k, 0.8))).ToList();  // held, overlapping chords
        Assert.Null(RiffFinder.FindIn(Section(8), new StemNotes("piano", notes, "t")));
    }

    [Fact]
    public void ALineThatDoesNotRepeatIsNoRiff()
    {
        var rng = new Random(7);
        var notes = Enumerable.Range(0, 64).Select(i => new PlayedNote(S(i * 0.25), S(i * 0.25 + 0.2), 50 + rng.Next(20), 0.8)).ToList();
        Assert.Null(RiffFinder.FindIn(Section(8), new StemNotes("other", notes, "t")));
    }

    [Fact]
    public void DoubledNotesBecomeOneLine()
    {
        // an octave doubling on every note (a power chord's root and octave)
        var notes = Repeat(4).SelectMany(n => new[] { n, n with { Midi = n.Midi + 12 } }).OrderBy(n => n.Start).ToList();
        var riff = RiffFinder.FindIn(Section(8), new StemNotes("guitar", notes, "t"))!;
        Assert.Equal(Riff.Select(r => r.Midi), riff.Notes.Select(n => n.Midi));  // the lowest of each pair
    }
}
