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
        // folded back in. Explicit min=4 here because the production default
        // is 8, which would short-circuit on this 7-measure input.
        var (measures, fps) = BuildSynthetic(
        [
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
            Vec(0, 0, 1), Vec(0, 0, 1),
        ]);

        var chapters = new ChapterSegmenter(new TestLogger())
            .Segment(measures, fps, minChapterMeasures: 4);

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
        // With a min of 2 measures, a 3+3 split should be accepted.
        var (measures, fps) = BuildSynthetic(
        [
            Vec(1, 0, 0), Vec(1, 0, 0), Vec(1, 0, 0),
            Vec(0, 0, 1), Vec(0, 0, 1), Vec(0, 0, 1),
        ]);

        var chapters = new ChapterSegmenter(new TestLogger())
            .Segment(measures, fps, minChapterMeasures: 2);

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
    public void EnforceMinLengthKeepsValidBoundariesAndDropsShortTail()
    {
        var boundaries = ChapterSegmenter.EnforceMinLength([2, 5, 9], totalMeasures: 10, minLength: 4);
        Assert.Equal(new[] { 5 }, boundaries);
    }
}
