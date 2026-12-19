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
        Assert.Equal(2, grid.SplitBars);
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
