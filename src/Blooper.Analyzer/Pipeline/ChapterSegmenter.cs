using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed class ChapterSegmenter
{
    // Tuned with the log-mel fingerprint and the W=4 windowed novelty curve below.
    // Real-song peaks at structural boundaries land around 0.15-0.4; intra-section
    // values are typically <0.05.
    public const double DefaultDistanceThreshold = 0.10;
    // One 8-bar phrase. Smaller values let mini-splits through.
    public const int DefaultMinChapterMeasures = 8;
    // Half-window for the left/right comparison. 4 measures ≈ a chord progression
    // at typical pop tempos; section-scale structure shows up as a clear peak.
    public const int DefaultWindowMeasures = 4;

    private readonly IConsoleLogger _log;

    public ChapterSegmenter(IConsoleLogger log)
    {
        _log = log;
    }

    public IReadOnlyList<Chapter> Segment(
        IReadOnlyList<Measure> measures,
        IReadOnlyList<MeasureFingerprint> fingerprints,
        double distanceThreshold = DefaultDistanceThreshold,
        int minChapterMeasures = DefaultMinChapterMeasures,
        int windowMeasures = DefaultWindowMeasures)
    {
        if (measures.Count != fingerprints.Count)
            throw new ArgumentException(
                $"Measure count ({measures.Count}) must match fingerprint count ({fingerprints.Count}).");
        if (windowMeasures < 1)
            throw new ArgumentOutOfRangeException(nameof(windowMeasures));
        if (measures.Count == 0) return [];

        if (measures.Count <= minChapterMeasures || measures.Count < 2 * windowMeasures)
        {
            _log.Info($"  too few measures ({measures.Count}) for segmentation; one chapter.");
            return [BuildChapter(0, measures, 0, measures.Count)];
        }

        // Mean-center the raw log-mel fingerprints across the song, then L2-normalize.
        // Each measure becomes a unit vector capturing how its spectrum deviates from
        // the song's average. Without centering, log-mel vectors all sit in the
        // same all-negative octant and their L2-normalized directions are nearly
        // identical — every novelty distance collapses to ~0.
        var centered = MeanCenterAndNormalize(fingerprints);

        // Novelty curve: for each candidate split p in [W, N-W], compare the mean of
        // the W measures before p against the mean of the W measures from p onward.
        // The cosine distance between those two summaries is the boundary score.
        var pStart = windowMeasures;
        var pEnd = measures.Count - windowMeasures; // exclusive
        var distances = new double[pEnd - pStart];
        for (var idx = 0; idx < distances.Length; idx++)
        {
            var p = pStart + idx;
            var left = WindowMean(centered, p - windowMeasures, windowMeasures);
            var right = WindowMean(centered, p, windowMeasures);
            distances[idx] = CosineDistance(left, right);
        }

        // Local-max peak picking above the threshold. Without the local-max filter,
        // wide humps in the novelty curve produce many adjacent boundary candidates.
        var rawBoundaries = new List<int>();
        for (var idx = 0; idx < distances.Length; idx++)
        {
            if (distances[idx] <= distanceThreshold) continue;
            var leftOk = idx == 0 || distances[idx] >= distances[idx - 1];
            var rightOk = idx == distances.Length - 1 || distances[idx] >= distances[idx + 1];
            if (leftOk && rightOk) rawBoundaries.Add(pStart + idx);
        }

        var boundaries = EnforceMinLength(rawBoundaries, measures.Count, minChapterMeasures);

        var starts = new List<int> { 0 };
        starts.AddRange(boundaries);

        var chapters = new List<Chapter>(starts.Count);
        for (var c = 0; c < starts.Count; c++)
        {
            var first = starts[c];
            var lastExclusive = c + 1 < starts.Count ? starts[c + 1] : measures.Count;
            chapters.Add(BuildChapter(c, measures, first, lastExclusive));
        }

        _log.Info($"  segmented into {chapters.Count} chapter(s); novelty curve: " +
                  $"[{string.Join(", ", distances.Select(d => d.ToString("F2")))}]");
        return chapters;
    }

    internal static double[][] MeanCenterAndNormalize(IReadOnlyList<MeasureFingerprint> fingerprints)
    {
        var n = fingerprints.Count;
        var dim = fingerprints[0].Features.Length;

        var mean = new double[dim];
        for (var i = 0; i < n; i++)
            for (var d = 0; d < dim; d++) mean[d] += fingerprints[i].Features[d];
        for (var d = 0; d < dim; d++) mean[d] /= n;

        var result = new double[n][];
        for (var i = 0; i < n; i++)
        {
            var v = new double[dim];
            for (var d = 0; d < dim; d++) v[d] = fingerprints[i].Features[d] - mean[d];
            L2NormalizeInPlace(v);
            result[i] = v;
        }
        return result;
    }

    internal static double[] WindowMean(double[][] vectors, int start, int length)
    {
        var dim = vectors[0].Length;
        var mean = new double[dim];
        for (var m = start; m < start + length; m++)
            for (var d = 0; d < dim; d++) mean[d] += vectors[m][d];
        for (var d = 0; d < dim; d++) mean[d] /= length;
        L2NormalizeInPlace(mean);
        return mean;
    }

    private static void L2NormalizeInPlace(double[] v)
    {
        double norm = 0;
        for (var d = 0; d < v.Length; d++) norm += v[d] * v[d];
        norm = Math.Sqrt(norm);
        if (norm > 1e-12)
            for (var d = 0; d < v.Length; d++) v[d] /= norm;
    }

    internal static double CosineDistance(double[] a, double[] b)
    {
        double dot = 0, magA = 0, magB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            magA += a[i] * a[i];
            magB += b[i] * b[i];
        }
        if (magA < 1e-12 || magB < 1e-12) return 0;
        return 1.0 - dot / (Math.Sqrt(magA) * Math.Sqrt(magB));
    }

    // Drop boundaries that would create chapters shorter than minLength. If the trailing
    // chapter would be too short, drop the last accepted boundary so the short tail
    // merges back into the previous chapter.
    internal static List<int> EnforceMinLength(
        IReadOnlyList<int> candidates, int totalMeasures, int minLength)
    {
        var accepted = new List<int>();
        var lastStart = 0;
        foreach (var b in candidates)
        {
            if (b - lastStart >= minLength)
            {
                accepted.Add(b);
                lastStart = b;
            }
        }
        if (accepted.Count > 0 && totalMeasures - accepted[^1] < minLength)
            accepted.RemoveAt(accepted.Count - 1);
        return accepted;
    }

    private static Chapter BuildChapter(int chapterIndex, IReadOnlyList<Measure> measures, int firstMeasure, int lastExclusive)
    {
        var slice = new List<Measure>(lastExclusive - firstMeasure);
        for (var m = firstMeasure; m < lastExclusive; m++) slice.Add(measures[m]);
        var bpm = slice[0].Bpm;
        return new Chapter(chapterIndex, slice[0].Start, slice[^1].End, bpm, slice, []);
    }
}
