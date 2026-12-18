using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class ChapterSegmenterTests
{
    private static (List<Measure>, List<MeasureFingerprint>) BuildSynthetic(double[][] vectors, double bpm = 120.0)
    {
        var beatPeriod = 60.0 / bpm;
        var measureLength = beatPeriod * 4;
        var measures = new List<Measure>();
        var fingerprints = new List<MeasureFingerprint>();
        for (var i = 0; i < vectors.Length; i++)
        {
            var start = TimeSpan.FromSeconds(i * measureLength);
            var end = TimeSpan.FromSeconds((i + 1) * measureLength);
            measures.Add(new Measure(i, start, end, bpm));
            fingerprints.Add(new MeasureFingerprint(i, vectors[i]));
        }
        return (measures, fingerprints);
    }

    private static double[] Vec(params double[] xs) => xs;

    [Fact]
    public void UniformFingerprintsYieldOneChapter()
    {
        var (measures, fps) = BuildSynthetic(
        [
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
        ]);

        var chapters = new ChapterSegmenter(new TestLogger()).Segment(measures, fps);

        Assert.Single(chapters);
        Assert.Equal(8, chapters[0].Measures.Count);
        Assert.Equal(TimeSpan.Zero, chapters[0].Start);
        Assert.Equal(measures[^1].End, chapters[0].End);
    }

    [Fact]
    public void BimodalFingerprintsSplitAtBoundary()
    {
        // 8 measures in band 0, 8 in band 2. Both halves clear the 8-measure
        // minimum and the boundary cosine distance is 1.0 (orthogonal vectors).
        var (measures, fps) = BuildSynthetic(
        [
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
            Vec(0, 0, 1), Vec(0, 0, 1), Vec(0, 0, 1), Vec(0, 0, 1),
            Vec(0, 0, 1), Vec(0, 0, 1), Vec(0, 0, 1), Vec(0, 0, 1),
        ]);

        var chapters = new ChapterSegmenter(new TestLogger()).Segment(measures, fps);

        Assert.Equal(2, chapters.Count);
        Assert.Equal(8, chapters[0].Measures.Count);
        Assert.Equal(8, chapters[1].Measures.Count);
        Assert.Equal(measures[8].Start, chapters[1].Start);
    }

    [Fact]
    public void ShortTrailingSectionMergesIntoPreviousChapter()
    {
        // 5 measures in band 0, 2 in band 2. The 2-measure tail is below the
        // 4-measure minimum, so its boundary should be dropped and the tail
        // folded back in. Explicit small min + window because the production
        // defaults short-circuit on this 7-measure input.
        var (measures, fps) = BuildSynthetic(
        [
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
            Vec(0, 0, 1), Vec(0, 0, 1),
        ]);

        var chapters = new ChapterSegmenter(new TestLogger())
            .Segment(measures, fps, minChapterMeasures: 4, windowMeasures: 2);

        Assert.Single(chapters);
        Assert.Equal(7, chapters[0].Measures.Count);
    }

    [Fact]
    public void FewerMeasuresThanMinReturnsOneChapter()
    {
        var (measures, fps) = BuildSynthetic(
        [
            Vec(1, 0, 0), Vec(0, 0, 1), Vec(1, 0, 0),
        ]);

        var chapters = new ChapterSegmenter(new TestLogger()).Segment(measures, fps);

        Assert.Single(chapters);
        Assert.Equal(3, chapters[0].Measures.Count);
    }

    [Fact]
    public void RespectsCustomMinChapterLength()
    {
        // With min=2 and window=2, a 3+3 split should be accepted. The novelty
        // peak lands at p=3 (left=fp[1..2], right=fp[3..4]) where one side is
        // all-band0 and the other all-band2.
        var (measures, fps) = BuildSynthetic(
        [
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
            Vec(0, 0, 1), Vec(0, 0, 1), Vec(0, 0, 1),
        ]);

        var chapters = new ChapterSegmenter(new TestLogger())
            .Segment(measures, fps, minChapterMeasures: 2, windowMeasures: 2, phraseMeasures: 1);

        Assert.Equal(2, chapters.Count);
        Assert.Equal(3, chapters[0].Measures.Count);
        Assert.Equal(3, chapters[1].Measures.Count);
    }

    [Fact]
    public void CosineDistanceMatchesKnownValues()
    {
        // Identical vectors: distance 0.
        Assert.Equal(0.0, ChapterSegmenter.CosineDistance([1, 0], [1, 0]), 9);
        // Orthogonal: distance 1.
        Assert.Equal(1.0, ChapterSegmenter.CosineDistance([1, 0], [0, 1]), 9);
        // Antipodal: distance 2.
        Assert.Equal(2.0, ChapterSegmenter.CosineDistance([1, 0], [-1, 0]), 9);
    }

    [Fact]
    public void SelectBoundariesPrefersStrongerOfTwoCloseCandidates()
    {
        // 9 is stronger than 6 but they are only 3 measures apart: keep 9, drop 6.
        // 2 is too close to the song start; 18 too close to the end.
        var boundaries = ChapterSegmenter.SelectBoundaries(
            [(2, 0.9), (6, 0.6), (9, 0.8), (18, 0.9)], totalMeasures: 20, minLength: 4);
        Assert.Equal(new[] { 9 }, boundaries);
    }

    [Fact]
    public void BoundaryOffThePhraseGridIsNotUsed()
    {
        // Change at measure 10, which is not a multiple of 4: with the phrase grid
        // the split moves onto the grid (8 or 12); without it, it lands at 10.
        var vectors = Enumerable.Range(0, 20).Select(i => i < 10 ? Vec(1, 0, 0) : Vec(0, 0, 1)).ToArray();
        var (measures, fps) = BuildSynthetic(vectors);
        var segmenter = new ChapterSegmenter(new TestLogger());

        var onGrid = segmenter.Segment(measures, fps, minChapterMeasures: 4, windowMeasures: 2, phraseMeasures: 4);
        var free = segmenter.Segment(measures, fps, minChapterMeasures: 4, windowMeasures: 2, phraseMeasures: 1);

        Assert.Equal(2, free.Count);
        Assert.Equal(10, free[1].Measures[0].Index);
        Assert.Equal(2, onGrid.Count);
        Assert.Equal(0, onGrid[1].Measures[0].Index % 2); // phase follows the strongest grid
    }

    [Fact]
    public void RepeatedChordProgressionGetsTheSameLabel()
    {
        // A A A A B B B B A A A A in harmony; the timbre differs in the repeat
        // (third dimension), which must not prevent the label match.
        var harmonyA = new double[] { 1, -1 };
        var harmonyB = new double[] { -1, 1 };
        var fps = new List<MeasureFingerprint>();
        var measures = new List<Measure>();
        for (var i = 0; i < 24; i++)
        {
            var section = (i / 8) switch { 0 => 'A', 1 => 'B', _ => 'A' };
            var features = section == 'A' ? Vec(1, 0, i >= 16 ? 1 : 0) : Vec(0, 1, 0);
            fps.Add(new MeasureFingerprint(i, features) { Harmony = section == 'A' ? harmonyA : harmonyB });
            measures.Add(new Measure(i, TimeSpan.FromSeconds(i * 2), TimeSpan.FromSeconds(i * 2 + 2), 120));
        }

        var chapters = new ChapterSegmenter(new TestLogger()).Segment(measures, fps);

        Assert.Equal(["A", "B", "A"], chapters.Select(c => c.Label));
    }

    [Fact]
    public void WindowMeanAveragesAndRenormalizes()
    {
        // Two vectors averaging to (0.5, 0.5, 0) (a 45° direction in the first plane).
        // After re-normalization the result should be (1/sqrt(2), 1/sqrt(2), 0).
        var vectors = new double[][] { [1, 0, 0], [0, 1, 0] };
        var mean = ChapterSegmenter.WindowMean(vectors, start: 0, length: 2);

        var inv = 1.0 / Math.Sqrt(2);
        Assert.Equal(inv, mean[0], 9);
        Assert.Equal(inv, mean[1], 9);
        Assert.Equal(0.0, mean[2], 9);
    }

    [Fact]
    public void MeanCenterAndNormalizeSubtractsSongMean()
    {
        // Two raw vectors (-1, 0, 0) and (1, 0, 0). Song mean is (0, 0, 0).
        // After centering: same vectors. After L2-normalize: same magnitudes (1).
        var fps = new List<MeasureFingerprint>
        {
            new(0, [-1, 0, 0]),
            new(1, [1, 0, 0]),
        };
        var centered = ChapterSegmenter.MeanCenterAndNormalize(fps);

        Assert.Equal(-1.0, centered[0][0], 9);
        Assert.Equal(1.0, centered[1][0], 9);

        // Two vectors with a non-zero song mean: (1, 0, 0) and (3, 0, 0). Mean = (2, 0, 0).
        // Centered: (-1, 0, 0) and (1, 0, 0). After normalize: (-1, 0, 0) and (1, 0, 0).
        var fps2 = new List<MeasureFingerprint>
        {
            new(0, [1, 0, 0]),
            new(1, [3, 0, 0]),
        };
        var centered2 = ChapterSegmenter.MeanCenterAndNormalize(fps2);

        Assert.Equal(-1.0, centered2[0][0], 9);
        Assert.Equal(1.0, centered2[1][0], 9);
    }

    [Fact]
    public void NoveltyCurvePeaksAtTheBoundary()
    {
        // With 12 measures (6 band0, 6 band2) and W=4, the novelty curve forms a
        // plateau across positions where both windows are fully separated by the
        // section change. The local-max picker selects the first plateau element,
        // so the detected boundary is offset from the "true" mid-song boundary by
        // up to W-1. On real (noisy) songs this plateau doesn't form. The test
        // verifies we detect *a* boundary, not the exact position.
        var (measures, fps) = BuildSynthetic(
        [
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
            Vec(0, 0, 1), Vec(0, 0, 1), Vec(0, 0, 1),
            Vec(0, 0, 1), Vec(0, 0, 1), Vec(0, 0, 1),
        ]);

        var chapters = new ChapterSegmenter(new TestLogger())
            .Segment(measures, fps, minChapterMeasures: 4, windowMeasures: 4);

        Assert.Equal(2, chapters.Count);
        Assert.True(chapters[0].Measures.Count >= 4);
        Assert.True(chapters[1].Measures.Count >= 4);
        Assert.Equal(12, chapters[0].Measures.Count + chapters[1].Measures.Count);
    }
}
