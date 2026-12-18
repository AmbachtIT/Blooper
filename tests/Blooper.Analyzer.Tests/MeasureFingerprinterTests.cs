using Blooper.Analyzer.Pipeline;
using static Blooper.Analyzer.Tests.SyntheticFeatures;

namespace Blooper.Analyzer.Tests;

public class MeasureFingerprinterTests
{
    [Fact]
    public void OneFiniteVectorPerMeasure()
    {
        var chroma = Enumerable.Range(0, 16).Select(i => Triad(i / 4 * 5)).ToList();
        var features = FromChroma(chroma);
        var measures = Measures(4);

        var prints = MeasureFingerprinter.Fingerprint(features, measures);

        Assert.Equal(4, prints.Count);
        foreach (var p in prints)
        {
            Assert.All(p.Features, x => Assert.True(double.IsFinite(x)));
            Assert.Equal(12, p.Harmony.Length);
        }
    }

    [Fact]
    public void BeatIndicesSelectBeatsInsideMeasure()
    {
        var features = FromChroma(Enumerable.Repeat(Triad(0), 8).ToList());
        var measures = Measures(2);

        Assert.Equal([0, 1, 2, 3], MeasureFingerprinter.BeatIndices(features, measures[0]));
        Assert.Equal([4, 5, 6, 7], MeasureFingerprinter.BeatIndices(features, measures[1]));
    }

    [Fact]
    public void ZScoreCentersAndScalesColumns()
    {
        var rows = new[] { new double[] { 1, 5 }, new double[] { 3, 5 } };

        MeasureFingerprinter.ZScoreColumns(rows);

        Assert.Equal(-1.0, rows[0][0], 9);
        Assert.Equal(1.0, rows[1][0], 9);
        Assert.Equal(0.0, rows[0][1], 9); // constant column: centered, not blown up
    }

    [Fact]
    public void SameChordsGiveSameHarmony()
    {
        // Measures 0 and 2 play C, measures 1 and 3 play F#.
        var chroma = Enumerable.Range(0, 16).Select(i => Triad((i / 4) % 2 == 0 ? 0 : 6)).ToList();
        var prints = MeasureFingerprinter.Fingerprint(FromChroma(chroma), Measures(4));

        Assert.Equal(0.0, ChapterSegmenter.CosineDistance(prints[0].Harmony, prints[2].Harmony), 6);
        Assert.True(ChapterSegmenter.CosineDistance(prints[0].Harmony, prints[1].Harmony) > 1.0);
    }
}
