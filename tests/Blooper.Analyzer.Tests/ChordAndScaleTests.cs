using Blooper.Analyzer.Pipeline;
using static Blooper.Analyzer.Tests.SyntheticFeatures;

namespace Blooper.Analyzer.Tests;

public class ChordAndScaleTests
{
    [Fact]
    public void RecognizesProgressionAndMergesRepeatedBeats()
    {
        // C C C C | G G G G | Am Am Am Am
        var chroma = Enumerable.Repeat(Triad(0), 4)
            .Concat(Enumerable.Repeat(Triad(7), 4))
            .Concat(Enumerable.Repeat(Triad(9, minor: true), 4))
            .ToList();

        var spans = ChordDetector.Detect(FromChroma(chroma));

        Assert.Equal(["C", "G", "Am"], spans.Select(s => s.Label));
        Assert.Equal(TimeSpan.FromSeconds(2), spans[1].Start);
        Assert.Equal(TimeSpan.FromSeconds(6), spans[2].End);
    }

    [Fact]
    public void SmoothsOverASingleOddBeat()
    {
        // A lone E-minor-ish beat inside a bar of C should not become its own chord.
        var chroma = new List<double[]> { Triad(0), Triad(0), Triad(4, minor: true), Triad(0), Triad(0), Triad(0) };

        var spans = ChordDetector.Detect(FromChroma(chroma), changePenalty: 0.3);

        Assert.Single(spans);
        Assert.Equal("C", spans[0].Label);
    }

    [Fact]
    public void SilentBeatsAreNoChord()
    {
        var chroma = Enumerable.Repeat(Triad(2), 6).ToList();
        var db = new[] { -80.0, -80.0, -20, -20, -20, -20 };

        var spans = ChordDetector.Detect(FromChroma(chroma, db));

        Assert.Equal([ChordDetector.NoChord, "D"], spans.Select(s => s.Label));
    }

    [Fact]
    public void ClipTrimsSpansToRange()
    {
        var spans = ChordDetector.Detect(FromChroma(
            Enumerable.Repeat(Triad(0), 4).Concat(Enumerable.Repeat(Triad(5), 4)).ToList()));

        var clipped = ChordDetector.Clip(spans, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));

        Assert.Equal(["C", "F"], clipped.Select(s => s.Label));
        Assert.Equal(TimeSpan.FromSeconds(1), clipped[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(3), clipped[1].End);
    }

    [Fact]
    public void ScaleOfIFourFiveProgressionIsTheTonic()
    {
        // G major: G C D G, weighted toward the tonic.
        var chroma = new List<double[]> { Triad(7), Triad(0), Triad(2), Triad(7), Triad(7) };

        var scales = ScaleDetector.Analyze(FromChroma(chroma));

        Assert.Equal("G major", scales[0].Scale.ToString());
    }

    [Fact]
    public void ScaleIgnoresSilentBeats()
    {
        // Loud A minor (Am Dm E Am); a near-silent F# major beat must not matter.
        var chroma = new List<double[]> { Triad(9, true), Triad(2, true), Triad(4), Triad(9, true), Triad(6) };
        var db = new[] { -20.0, -20, -20, -20, -90 };

        var scales = ScaleDetector.Analyze(FromChroma(chroma, db));

        Assert.Equal("A minor", scales[0].Scale.ToString());
    }
}
