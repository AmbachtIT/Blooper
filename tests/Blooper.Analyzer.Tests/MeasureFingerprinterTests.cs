using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class MeasureFingerprinterTests
{
    [Fact]
    public async Task FingerprintsAreFiniteAndExpectedShape()
    {
        var probe = await WavProbe.ProbeAsync(TestFixtures.BeckstromDrumLoop, CancellationToken.None);
        var measures = new List<Measure>
        {
            new(0, TimeSpan.Zero, TimeSpan.FromSeconds(5), 120),
            new(1, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), 120),
            new(2, TimeSpan.FromSeconds(10), probe.Duration, 120),
        };

        var prints = await new MeasureFingerprinter(new TestLogger()).FingerprintAsync(probe, measures);

        Assert.Equal(measures.Count, prints.Count);
        foreach (var p in prints)
        {
            Assert.Equal(MeasureFingerprinter.NumMelBands, p.Features.Length);
            foreach (var x in p.Features) Assert.False(double.IsNaN(x) || double.IsInfinity(x));
            // Log-mel: values are typically negative (log of small linear energies).
            // No normalization here — the segmenter handles centering/normalizing.
        }
    }

    [Fact]
    public void HannWindowEndpointsAreZeroAndMidpointIsOne()
    {
        var w = MeasureFingerprinter.HannWindow(8);
        Assert.Equal(0.0, w[0], 9);
        Assert.Equal(0.0, w[^1], 9);
        Assert.InRange(w[w.Length / 2], 0.95, 1.0);
    }

    [Fact]
    public void MelEdgesAreMonotonicallyIncreasing()
    {
        var edges = MeasureFingerprinter.ComputeMelBinEdges(
            numEdges: 15, minHz: 100, maxHz: 8000,
            sampleRate: 44100, frameSize: 1024);

        Assert.Equal(15, edges.Length);
        for (var i = 1; i < edges.Length; i++)
            Assert.True(edges[i] > edges[i - 1], $"Edge {i} ({edges[i]}) not greater than {edges[i - 1]}");
    }
}
