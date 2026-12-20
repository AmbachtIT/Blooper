using Blooper.Analyzer.Pipeline;

namespace Blooper.Analyzer.Tests;

public class MeasureDetectorTests
{
    private static double[] Range(double start, double step, int count)
        => Enumerable.Range(0, count).Select(i => start + i * step).ToArray();

    [Fact]
    public void BuildsMeasuresFromDownbeatToDownbeat()
    {
        // 120 BPM, 4/4, 3 complete bars starting at 1.0 s.
        var beats = Range(1.0, 0.5, 12);
        var downbeats = new[] { 1.0, 3.0, 5.0 };

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 10);

        Assert.Equal(4, grid.BeatsPerMeasure);
        Assert.Equal(3, grid.Measures.Count);
        Assert.Equal(120.0, grid.Bpm, 6);
        Assert.Equal(TimeSpan.FromSeconds(3), grid.Measures[0].End);
        Assert.Equal(TimeSpan.FromSeconds(7), grid.Measures[2].End);
        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
        Assert.Equal(grid.Measures[1].Start, grid.Measures[1].Beats[0]);
        Assert.False(grid.AssumedFourFour);
        Assert.Equal(1.0, grid.BarConsistency);
    }

    [Fact]
    public void FollowsTempoDriftPerMeasure()
    {
        // Bar 1 at 120 BPM (0.5 s beats), bar 2 at 100 BPM (0.6 s beats).
        var beats = new[] { 0.0, 0.5, 1.0, 1.5, 2.0, 2.6, 3.2, 3.8, 4.4 };
        var downbeats = new[] { 0.0, 2.0, 4.4 };

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 5);

        Assert.Equal(2, grid.Measures.Count); // bar starting at 4.4 has 1 beat: dropped
        Assert.Equal(120.0, grid.Measures[0].Bpm, 6);
        Assert.Equal(100.0, grid.Measures[1].Bpm, 6);
    }

    [Fact]
    public void IgnoresPickupBeatsBeforeFirstDownbeat()
    {
        var beats = Range(0.0, 0.5, 10);
        var downbeats = new[] { 1.0, 3.0 }; // beats at 0.0 and 0.5 are a pickup

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 6);

        Assert.Equal(TimeSpan.FromSeconds(1), grid.Measures[0].Start);
        Assert.Equal(2, grid.Measures.Count);
        // Last complete bar ends one beat period after its last beat.
        Assert.Equal(5.0, grid.Measures[1].End.TotalSeconds, 6);
    }

    [Fact]
    public void DetectsThreeFour()
    {
        var beats = Range(0.0, 0.5, 9);
        var downbeats = new[] { 0.0, 1.5, 3.0 };

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 5);

        Assert.Equal(3, grid.BeatsPerMeasure);
        Assert.Equal(3, grid.Measures.Count);
    }

    [Fact]
    public void ReadsTwoBeatBarsAsFourFour()
    {
        // Downbeat on every second beat (half-bar error on a drum loop).
        var beats = Range(0.0, 0.5, 16);
        var downbeats = Range(0.0, 1.0, 8);

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 9);

        Assert.Equal(4, grid.BeatsPerMeasure);
        Assert.Equal(4, grid.Measures.Count);
        Assert.Equal(TimeSpan.FromSeconds(2), grid.Measures[1].Start);
        Assert.True(grid.AssumedFourFour);
    }

    [Fact]
    public void PutsBackAMissedBeat()
    {
        // 120 BPM; the beat at 2.5 s is missing, so bar 2 would have 3 beats
        var beats = Range(0.0, 0.5, 16).Where(b => Math.Abs(b - 2.5) > 0.01).ToArray();
        var grid = MeasureDetector.BuildGrid(beats, [0.0, 2.0, 4.0, 6.0], durationSeconds: 9);

        Assert.Equal(1, grid.FilledBeats);
        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
        Assert.Equal(2.5, grid.Measures[1].Beats[1].TotalSeconds, 6);
    }

    [Fact]
    public void SplitsBarsTrackedAtHalfTempo()
    {
        // 120 BPM, but from 8 s to 16 s the tracker took every other beat (1 s apart) and put a
        // downbeat every 4 of those: two 4 s "bars" that are four real bars
        var beats = Range(0.0, 0.5, 16).Concat(Range(8.0, 1.0, 8)).Concat(Range(16.0, 0.5, 16)).ToArray();
        var downbeats = new[] { 0.0, 2.0, 4.0, 6.0, 8.0, 12.0, 16.0, 18.0, 20.0, 22.0 };

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 25);

        Assert.Equal(8, grid.FilledBeats);
        Assert.Equal(2, grid.AddedDownbeats);
        Assert.Equal(12, grid.Measures.Count);
        Assert.All(grid.Measures, m => Assert.Equal(2.0, (m.End - m.Start).TotalSeconds, 6));
        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
        Assert.Equal(1.0, grid.BarConsistency);
    }

    [Fact]
    public void RemovesBeatsCountedTwice()
    {
        // 120 BPM; at 4.0 s the tracker also put a beat (and a downbeat) 80 ms early, and a
        // stray beat at 5.58 next to 5.5
        var beats = Range(0.0, 0.5, 16).Append(3.92).Append(5.58).Order().ToArray();
        var downbeats = new[] { 0.0, 2.0, 3.92, 4.0, 6.0 };

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 9);

        Assert.Equal(2, grid.MergedBeats);
        Assert.Equal(4, grid.Measures.Count);
        Assert.All(grid.Measures, m => Assert.Equal(2.0, (m.End - m.Start).TotalSeconds, 6));
        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
        Assert.Equal(TimeSpan.FromSeconds(4), grid.Measures[2].Start);  // the on-grid beat stays
    }

    [Fact]
    public void ReadsAShortFirstBarAsAPickup()
    {
        // two beats with a downbeat on the first, then whole bars from 1.0 s
        var beats = Range(0.0, 0.5, 18);
        var grid = MeasureDetector.BuildGrid(beats, [0.0, 1.0, 3.0, 5.0, 7.0], durationSeconds: 10);
        Assert.Equal(TimeSpan.FromSeconds(1), grid.Measures[0].Start);
        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
        Assert.NotNull(grid.Pickup);
        Assert.Equal(2, grid.Pickup!.Beats.Count);
    }

    [Fact]
    public void KeepsTheBeatsBeforeTheFirstBarAsAPickup()
    {
        // a song that starts on beat 4: one beat at 0.5 s, then whole bars from 1.0 s
        var beats = Range(0.5, 0.5, 17);
        var grid = MeasureDetector.BuildGrid(beats, [1.0, 3.0, 5.0, 7.0], durationSeconds: 10);

        var pickup = Assert.IsType<Blooper.Core.Measure>(grid.Pickup);
        Assert.True(pickup.Pickup);
        Assert.Equal(-1, pickup.Index);
        Assert.Equal(TimeSpan.FromSeconds(0.5), pickup.Start);
        Assert.Equal(TimeSpan.FromSeconds(1.0), pickup.End);
        Assert.Single(pickup.Beats);
        Assert.Equal(120.0, pickup.Bpm, 6);  // the song's tempo, not a change
        Assert.Equal(TimeSpan.FromSeconds(1.0), grid.Measures[0].Start);
        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
    }

    [Fact]
    public void HasNoPickupWhenTheSongStartsOnABar()
    {
        var grid = MeasureDetector.BuildGrid(Range(1.0, 0.5, 16), [1.0, 3.0, 5.0, 7.0], durationSeconds: 10);
        Assert.Null(grid.Pickup);
    }

    [Fact]
    public void ABeatLongBeforeTheFirstBarIsNoPickup()
    {
        // a stray beat in the noise 3 s before the music
        var beats = new[] { 0.0 }.Concat(Range(3.0, 0.5, 16)).ToArray();
        var grid = MeasureDetector.BuildGrid(beats, [3.0, 5.0, 7.0, 9.0], durationSeconds: 12);
        Assert.Null(grid.Pickup);
    }

    [Fact]
    public void BeatsTheTrackerIsUnsureOfAreNoPickup()
    {
        // two beats before the first bar: the first unsure (a chord ringing), the second sure (an upbeat)
        var beats = Range(0.0, 0.5, 18);
        var strengths = beats.Select(t => t < 0.25 ? 0.55 : 0.99).ToArray();

        var grid = MeasureDetector.BuildGrid(beats, [1.0, 3.0, 5.0, 7.0], durationSeconds: 10, strengths);

        Assert.Single(grid.Pickup!.Beats);
        Assert.Equal(TimeSpan.FromSeconds(0.5), grid.Pickup.Start);
        Assert.Null(MeasureDetector.BuildGrid(beats, [1.0, 3.0, 5.0, 7.0], 10, beats.Select(_ => 0.6).ToArray()).Pickup);
    }

    [Fact]
    public void PutsThePickupInFrontOfTheFirstChapter()
    {
        var beats = Range(0.5, 0.5, 17);
        var grid = MeasureDetector.BuildGrid(beats, [1.0, 3.0, 5.0, 7.0], durationSeconds: 10);
        var chapters = new List<Blooper.Core.Chapter>
        {
            new(0, grid.Measures[0].Start, grid.Measures[1].End, 120, grid.Measures.Take(2).ToList(), []),
            new(1, grid.Measures[2].Start, grid.Measures[3].End, 120, grid.Measures.Skip(2).ToList(), []),
        };

        var withPickup = grid.WithPickup(chapters);

        Assert.Equal(TimeSpan.FromSeconds(0.5), withPickup[0].Start);
        Assert.Equal(3, withPickup[0].Measures.Count);
        Assert.True(withPickup[0].Measures[0].Pickup);
        Assert.Same(chapters[1], withPickup[1]);
    }

    [Fact]
    public void DropsDownbeatsOffTheBarPosition()
    {
        // 4/4 at 120 BPM for 32 bars; in bars 10-17 the tracker also marked beats 2 and 4 or 3
        var beats = Range(0.0, 0.5, 128);
        var downbeats = Enumerable.Range(0, 32).Select(b => b * 2.0).ToList();
        for (var bar = 10; bar < 18; bar++) downbeats.Add(bar * 2.0 + (bar % 2 == 0 ? 0.5 : 1.0));
        downbeats.Add(13 * 2.0 + 1.5);

        var grid = MeasureDetector.BuildGrid(beats, downbeats.Order().ToArray(), durationSeconds: 64);

        Assert.Equal(9, grid.OffPhaseDownbeats);
        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
    }

    [Fact]
    public void KeepsARealShiftOfTheBarStart()
    {
        // 12 bars of 4, one bar of 2, 12 bars of 4
        var beats = Range(0.0, 0.5, 102);
        var downbeats = Enumerable.Range(0, 12).Select(b => b * 4).Append(48)
            .Concat(Enumerable.Range(0, 13).Select(b => 50 + b * 4)).Select(i => i * 0.5).ToArray();

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 52);

        Assert.Equal(0, grid.OffPhaseDownbeats);
        Assert.Single(grid.Measures, m => m.Beats.Count == 2);
    }

    [Fact]
    public void KeepsAStretchInThreeFour()
    {
        // 16 bars of 4, 32 bars of 3, 16 bars of 4
        var downIdx = Enumerable.Range(0, 16).Select(b => b * 4)
            .Concat(Enumerable.Range(0, 32).Select(b => 64 + b * 3))
            .Concat(Enumerable.Range(0, 17).Select(b => 160 + b * 4)).ToList();
        var beats = Range(0.0, 0.5, 225);

        var grid = MeasureDetector.BuildGrid(beats, downIdx.Select(i => i * 0.5).ToArray(), durationSeconds: 115);

        Assert.Equal(0, grid.OffPhaseDownbeats);
        Assert.Equal(32, grid.Measures.Count(m => m.Beats.Count == 3));
    }

    [Fact]
    public void ReadsAShortStretchOfThreesAsTheSongsMeter()
    {
        // 16 bars of 4, 4 bars of 3, 16 bars of 4: too little evidence for a change of meter
        // (changes are rare; a few bars of downbeats 3 apart are as often the tracker's slip)
        var downIdx = Enumerable.Range(0, 16).Select(b => b * 4)
            .Concat(Enumerable.Range(0, 4).Select(b => 64 + b * 3))
            .Concat(Enumerable.Range(0, 17).Select(b => 76 + b * 4)).ToList();
        var beats = Range(0.0, 0.5, 141);

        var grid = MeasureDetector.BuildGrid(beats, downIdx.Select(i => i * 0.5).ToArray(), durationSeconds: 72);

        Assert.DoesNotContain(grid.Measures, m => m.Beats.Count == 3);
    }

    [Fact]
    public void IgnoresAFewDownbeatsOffTheBarStart()
    {
        // 4/4 for 32 bars, but in bars 12-15 the tracker put the downbeat on beat 3 (a shift by half
        // a bar and back): that made a 2-beat bar and a 6-beat bar
        var beats = Range(0.0, 0.5, 128);
        var downbeats = Enumerable.Range(0, 32).Select(b => b is >= 12 and < 16 ? b * 2.0 + 1.0 : b * 2.0).ToArray();

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 64);

        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
        Assert.Equal(4, grid.OffPhaseDownbeats);
    }

    [Fact]
    public void DoesNotTakeDenseDownbeatsForAnotherMeter()
    {
        // 4/4, but for 24 bars the tracker marks every beat as a downbeat (it does in busy passages):
        // that fits bars of 3 better than bars of 4, yet no run of downbeats 3 beats apart backs a change
        var beats = Range(0.0, 0.5, 160);
        var downbeats = Enumerable.Range(0, 160).Where(i => i % 4 == 0 || i is >= 32 and < 128).Select(i => i * 0.5).ToArray();

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 80);

        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
    }

    [Fact]
    public void FoldsADoubleTimeStretch()
    {
        // 120 BPM; from 8 to 12 s the tracker followed eighth notes (beats 0.25 s apart), with its
        // downbeats still every 2 s: that made bars of 8 short beats
        var beats = Range(0.0, 0.5, 16).Concat(Range(8.0, 0.25, 16)).Concat(Range(12.0, 0.5, 16)).ToArray();
        var downbeats = Range(0.0, 2.0, 10);

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 20);

        Assert.Equal(8, grid.FoldedBeats);
        Assert.All(grid.Measures, m => Assert.Equal(4, m.Beats.Count));
        Assert.All(grid.Measures, m => Assert.Equal(120.0, m.Bpm, 6));
    }

    [Fact]
    public void FoldsASongTrackedAtDoubleTimeThroughout()
    {
        // the tracker followed eighth notes all song long (0.25 s), downbeats every 2 s: 8 per bar
        var beats = Range(0.0, 0.25, 64);
        var grid = MeasureDetector.BuildGrid(beats, Range(0.0, 2.0, 8), durationSeconds: 17);

        Assert.Equal(4, grid.BeatsPerMeasure);
        Assert.Equal(120.0, grid.Bpm, 6);
    }

    [Fact]
    public void KeepsARealTempoChange()
    {
        // 120 BPM, then 100 BPM: not double time
        var beats = Range(0.0, 0.5, 32).Concat(Range(16.0, 0.6, 32)).ToArray();
        var grid = MeasureDetector.BuildGrid(beats, beats.Where((_, i) => i % 4 == 0).ToArray(), durationSeconds: 36);

        Assert.Equal(0, grid.FoldedBeats);
        Assert.Contains(grid.Measures, m => Math.Abs(m.Bpm - 100) < 1e-6);
    }

    [Fact]
    public void MovesAStretchTrackedOnTheOffBeatBackOntoTheBeat()
    {
        // 120 BPM; beats 8-15 came half a beat early (the tracker followed the off-beat), leaving a gap
        // of half a beat before them and one and a half after
        var beats = Range(0.0, 0.5, 32).Select((t, i) => i is >= 8 and < 16 ? t - 0.25 : t).ToArray();

        var realigned = MeasureDetector.RealignOffBeatStretches(beats, out var moved);

        Assert.Equal(8, moved);
        Assert.Equal(Range(0.0, 0.5, 32), realigned);
    }

    [Fact]
    public void LeavesSlowerTempoAlone()
    {
        // a ritardando to 1.5x the period is not missed beats
        var beats = Range(0.0, 0.5, 8).Concat(Range(4.0, 0.75, 8)).ToArray();
        var grid = MeasureDetector.BuildGrid(beats, [0.0, 2.0, 4.0, 7.0], durationSeconds: 11);
        Assert.Equal(0, grid.FilledBeats);
    }

    [Fact]
    public void SnapsDownbeatsToNearestBeat()
    {
        var beats = Range(0.0, 0.5, 8);
        var downbeats = new[] { 0.01, 1.98 };

        var grid = MeasureDetector.BuildGrid(beats, downbeats, durationSeconds: 5);

        Assert.Equal(TimeSpan.Zero, grid.Measures[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(2), grid.Measures[1].Start);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public async Task DetectsTempoOfDrumLoopFixture()
    {
        var work = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var log = new TestLogger();
            var decoded = await new Decoder(log).DecodeAsync(TestFixtures.BeckstromDrumLoop, work);

            var grid = await new MeasureDetector(log).DetectAsync(decoded.Decoded, work);

            // Fixture is labeled 127 BPM.
            Assert.InRange(grid.Bpm, 125.0, 129.0);
            Assert.Equal(4, grid.BeatsPerMeasure);
            Assert.Equal(8, grid.Measures.Count);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }
}

public class FreeTimeTests
{
    [Fact]
    public void FreeTimeGridIsOneBeatPerSecondInBarsOfFour()
    {
        var (beats, downbeats) = MeasureDetector.FreeTimeBeats(10.5);
        Assert.Equal(10, beats.Length);
        Assert.Equal([0.0, 4.0, 8.0], downbeats);
        var grid = MeasureDetector.BuildGrid(beats, downbeats, 10.5);
        Assert.Equal(4, grid.BeatsPerMeasure);
        Assert.Equal(60, grid.Bpm, 1);
    }

    [Fact]
    public void FreeTimeHasZeroBeatConfidence()
    {
        var grid = new MeasureGrid(60, 4, [], []) { FreeTime = true, BeatConfidence = 0.99, DownbeatConfidence = 0.99 };
        var score = SongAssessor.BeatConfidence(grid);
        Assert.Equal(0, score.Score);
        Assert.Contains("no musical pulse", score.Basis);
    }
}
