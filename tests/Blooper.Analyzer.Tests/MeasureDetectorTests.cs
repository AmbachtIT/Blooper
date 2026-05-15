using Blooper.Analyzer.Pipeline;

namespace Blooper.Analyzer.Tests;

public class MeasureDetectorTests
{
    [Fact]
    public async Task DetectsTempoOfDrumLoopFixture()
    {
        var probe = await WavProbe.ProbeAsync(TestFixtures.BeckstromDrumLoop, CancellationToken.None);
        var detector = new MeasureDetector(new TestLogger());

        var grid = await detector.DetectAsync(probe);

        // Fixture is labeled 127 BPM; allow ±2 to account for autocorrelation lag resolution.
        Assert.InRange(grid.Bpm, 125.0, 129.0);
        Assert.Equal(4, grid.BeatsPerMeasure);
        // 15.12s at 127 BPM = 32 beats. Phase offset may drop the last partial measure.
        Assert.InRange(grid.BeatTimes.Count, 30, 33);
        Assert.InRange(grid.Measures.Count, 7, 8);
    }

    [Fact]
    public void OnsetStrengthReturnsEmptyForShortInput()
    {
        var samples = new float[100];
        var onset = MeasureDetector.ComputeOnsetStrength(samples);
        Assert.Empty(onset);
    }

    [Fact]
    public void EstimateTempoOnSyntheticClickTrack()
    {
        // Build a synthetic 86 Hz onset envelope with a click every 43 samples (= 120 BPM
        // at 86.13 hops/sec). Verify the autocorrelation picks the right lag.
        const int rate = 86; // hops per second
        const int periodHops = 43;
        var onset = new float[rate * 8]; // 8 seconds
        for (var i = 0; i < onset.Length; i += periodHops) onset[i] = 1.0f;

        var bpm = MeasureDetector.EstimateTempo(onset, rate);

        // 60 * 86 / 43 = 120
        Assert.InRange(bpm, 118.0, 122.0);
    }
}
