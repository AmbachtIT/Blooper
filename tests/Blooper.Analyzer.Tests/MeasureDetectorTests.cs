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

        // Fixture is labeled 127 BPM. Parabolic interpolation gets us within ±1.
        Assert.InRange(grid.Bpm, 126.0, 128.0);
        Assert.Equal(4, grid.BeatsPerMeasure);
        Assert.Equal(32, grid.BeatTimes.Count);
        Assert.Equal(8, grid.Measures.Count);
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
        // Synthetic click every 43 hops at 86 hops/sec = 60 * 86 / 43 = 120 BPM exactly.
        const int rate = 86;
        const int periodHops = 43;
        var onset = new float[rate * 8];
        for (var i = 0; i < onset.Length; i += periodHops) onset[i] = 1.0f;

        var bpm = MeasureDetector.EstimateTempo(onset, rate);

        Assert.InRange(bpm, 119.0, 121.0);
    }

    [Fact]
    public void EstimateTempoInterpolatesBetweenIntegerLags()
    {
        // Build a periodic signal at a NON-integer hop period (44.7 hops). The true BPM
        // is 60 * 86 / 44.7 ≈ 115.44. Without parabolic interpolation, the integer lag
        // (44 or 45) gives ~117.3 or ~114.7 — both >0.5 BPM off. With interpolation,
        // we expect to land within ~0.3 BPM of the true value.
        const double rate = 86.0;
        const double truePeriodHops = 44.7;
        var onset = new float[(int)(rate * 12)];
        var t = 0.0;
        while (t < onset.Length - 1)
        {
            var i = (int)Math.Round(t);
            // Triangular impulse so the peak straddles two samples; gives the
            // autocorrelation a smooth (parabolic) peak near the true lag.
            onset[i] = 1.0f;
            if (i + 1 < onset.Length) onset[i + 1] = 0.5f;
            if (i - 1 >= 0) onset[i - 1] = 0.5f;
            t += truePeriodHops;
        }

        var bpm = MeasureDetector.EstimateTempo(onset, rate);
        var trueBpm = 60.0 * rate / truePeriodHops;

        Assert.InRange(bpm, trueBpm - 0.6, trueBpm + 0.6);
    }

    [Fact]
    public void TempoPriorPrefers120OverHalfTempoOnAmbiguousSignal()
    {
        // Click track that has equal autocorrelation at lag 43 (120 BPM) and lag 86
        // (60 BPM, exactly 2x): every other click is missing. Naive autocorrelation
        // would tie or favor 60; the log-normal prior centered at 120 should break it.
        const int rate = 86;
        const int periodHops = 43;
        var onset = new float[rate * 16];
        for (var i = 0; i < onset.Length; i += periodHops) onset[i] = 1.0f;

        var bpm = MeasureDetector.EstimateTempo(onset, rate);

        // Should land at 120 (period 43), not 60 (period 86).
        Assert.InRange(bpm, 119.0, 121.0);
    }

    [Fact]
    public void EstimatePhasePicksEarlierOffsetWhenScoresAreClose()
    {
        // Two equally strong beat trains: one starts at offset 0, one at offset 20
        // (half the period of 40). With identical raw scores the early-offset bias
        // should pick offset 0.
        const double rate = 86.0;
        const int periodHops = 40;
        var onset = new float[344]; // ~4 seconds at 86 hops/sec
        for (var i = 0; i < onset.Length; i += periodHops) onset[i] = 1.0f;
        for (var i = 20; i < onset.Length; i += periodHops) onset[i] = 1.0f;

        var phase = MeasureDetector.EstimatePhase(onset, rate, periodHops / rate);

        Assert.InRange(phase, 0.0, 0.05);
    }
}
