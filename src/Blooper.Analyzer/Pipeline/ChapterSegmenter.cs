using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed class ChapterSegmenter
{
    // Tuned against a real 3-minute pop song (~86 measures): visible structural
    // peaks in consecutive-cosine-distance are around 0.05-0.10 with the v1
    // L2-normalized linear-mel fingerprint. 0.3 (orthogonal-vector threshold)
    // never triggers on real material.
    public const double DefaultDistanceThreshold = 0.05;
    // Set to one 8-bar phrase. Smaller values produce noisy mini-splits.
    public const int DefaultMinChapterMeasures = 8;

    // FUTURE: the current fingerprint (linear mel-band energies, L2-normalized) is too
    // smooth for typical pop-song structure detection. Two improvements that should
    // sharpen the boundary peaks and let us raise the threshold back up to a more
    // robust value:
    //   1. Log-compress mel energies before L2 normalization. Perceptually scaled,
    //      less dominated by bass-heavy bands, and discriminates between sections
    //      that share instrumentation but differ in arrangement.
    //   2. Sliding-window smoothing: replace each measure's fingerprint with the
    //      mean of a window of ~4-8 measures, then compute distances between
    //      windows. This emphasizes section-level changes over single-measure noise.
    // With both, the threshold should robustly land near 0.1-0.15 for real songs.

    private readonly IConsoleLogger _log;

    public ChapterSegmenter(IConsoleLogger log)
    {
        _log = log;
    }

    public IReadOnlyList<Chapter> Segment(
        IReadOnlyList<Measure> measures,
        IReadOnlyList<MeasureFingerprint> fingerprints,
        double distanceThreshold = DefaultDistanceThreshold,
        int minChapterMeasures = DefaultMinChapterMeasures)
    {
        if (measures.Count != fingerprints.Count)
            throw new ArgumentException(
                $"Measure count ({measures.Count}) must match fingerprint count ({fingerprints.Count}).");
        if (measures.Count == 0) return [];

        if (measures.Count <= minChapterMeasures)
        {
            _log.Info($"  too few measures ({measures.Count}) for segmentation; one chapter.");
            return [BuildChapter(0, measures, 0, measures.Count)];
        }

        var distances = new double[measures.Count - 1];
        for (var i = 0; i < distances.Length; i++)
            distances[i] = CosineDistance(fingerprints[i].Features, fingerprints[i + 1].Features);

        var rawBoundaries = new List<int>();
        for (var i = 0; i < distances.Length; i++)
            if (distances[i] > distanceThreshold) rawBoundaries.Add(i + 1);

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

        _log.Info($"  segmented into {chapters.Count} chapter(s); boundary distances: " +
                  $"[{string.Join(", ", distances.Select(d => d.ToString("F2")))}]");
        return chapters;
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
