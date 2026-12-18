using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

/// <summary>What the segmenter saw, for confidence estimation.</summary>
/// <param name="BoundaryNovelty">Novelty score at each chosen boundary.</param>
/// <param name="Distances">Chapter-to-chapter distances used for labeling.</param>
public sealed record SegmentationDiagnostics(
    IReadOnlyList<double> BoundaryNovelty,
    double DistanceThreshold,
    double[,] Distances,
    double LabelThreshold);

public sealed class ChapterSegmenter
{
    /// <summary>Diagnostics of the most recent <see cref="Segment"/> call.</summary>
    public SegmentationDiagnostics? LastDiagnostics { get; private set; }

    // With the harmony + timbre + instrumentation fingerprint, the boundaries chosen
    // on Hush scored 0.86-1.61 while quiet stretches stayed under 0.25. (Tuned on one
    // song, so treat it as a starting point.)
    public const double DefaultDistanceThreshold = 0.5;
    // One 8-bar phrase. Smaller values let mini-splits through.
    public const int DefaultMinChapterMeasures = 8;
    // Half-window for the left/right comparison. 4 measures ≈ a chord progression
    // at typical pop tempos; section-scale structure shows up as a clear peak.
    public const int DefaultWindowMeasures = 4;
    // Section boundaries in most popular music fall on 4-bar phrase boundaries.
    // Candidates are restricted to that grid (1 disables the restriction).
    public const int DefaultPhraseMeasures = 4;
    // Chapters whose chord progressions are closer than this share a label. On Hush,
    // repeated sections scored 0.08-0.28 and different sections 0.67 and up.
    public const double DefaultLabelThreshold = 0.35;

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
        int windowMeasures = DefaultWindowMeasures,
        int phraseMeasures = DefaultPhraseMeasures,
        double labelThreshold = DefaultLabelThreshold)
    {
        if (measures.Count != fingerprints.Count)
            throw new ArgumentException(
                $"Measure count ({measures.Count}) must match fingerprint count ({fingerprints.Count}).");
        if (windowMeasures < 1)
            throw new ArgumentOutOfRangeException(nameof(windowMeasures));
        if (phraseMeasures < 1)
            throw new ArgumentOutOfRangeException(nameof(phraseMeasures));
        if (measures.Count == 0) return [];

        var centered = MeanCenterAndNormalize(fingerprints);

        LastDiagnostics = new SegmentationDiagnostics([], distanceThreshold, new double[1, 1], labelThreshold);
        if (measures.Count <= minChapterMeasures || measures.Count < 2 * windowMeasures)
        {
            _log.Info($"  too few measures ({measures.Count}) for segmentation; one chapter.");
            return Label([BuildChapter(0, measures, 0, measures.Count)], fingerprints, centered, labelThreshold);
        }

        // Novelty curve: for each candidate split p in [W, N-W], compare the mean of
        // the W measures before p against the mean of the W measures from p onward.
        var pStart = windowMeasures;
        var pEnd = measures.Count - windowMeasures; // inclusive: a split right before the last window
        var novelty = new double[measures.Count + 1];
        for (var p = pStart; p <= pEnd; p++)
        {
            var left = WindowMean(centered, p - windowMeasures, windowMeasures);
            var right = WindowMean(centered, p, windowMeasures);
            novelty[p] = CosineDistance(left, right);
        }

        var phase = PhrasePhase(novelty, pStart, pEnd, phraseMeasures);
        var candidates = PickPeaks(novelty, pStart, pEnd, phraseMeasures, phase, distanceThreshold);
        var boundaries = SelectBoundaries(candidates, measures.Count, minChapterMeasures);
        LastDiagnostics = LastDiagnostics with { BoundaryNovelty = boundaries.Select(b => novelty[b]).ToList() };

        var starts = new List<int> { 0 };
        starts.AddRange(boundaries);
        var chapters = new List<Chapter>(starts.Count);
        for (var c = 0; c < starts.Count; c++)
        {
            var first = starts[c];
            var lastExclusive = c + 1 < starts.Count ? starts[c + 1] : measures.Count;
            chapters.Add(BuildChapter(c, measures, first, lastExclusive));
        }

        var curve = string.Join(" ", Enumerable.Range(pStart, pEnd - pStart + 1)
            .Select(p => $"{p}:{novelty[p]:F2}{(boundaries.Contains(p) ? "*" : "")}"));
        _log.Info($"  segmented into {chapters.Count} chapter(s) (phrase grid {phraseMeasures}, phase {phase}); novelty: {curve}");
        return Label(chapters, fingerprints, centered, labelThreshold);
    }

    /// <summary>
    /// Offset of the phrase grid: the phase (mod phraseMeasures) whose positions carry
    /// the most novelty. Usually 0, but an odd-length intro shifts it.
    /// </summary>
    internal static int PhrasePhase(double[] novelty, int pStart, int pEnd, int phraseMeasures)
    {
        if (phraseMeasures == 1) return 0;
        var sums = new double[phraseMeasures];
        for (var p = pStart; p <= pEnd; p++) sums[p % phraseMeasures] += novelty[p];
        var best = 0;
        for (var k = 1; k < phraseMeasures; k++) if (sums[k] > sums[best] + 1e-12) best = k;
        return best;
    }

    /// <summary>
    /// Local maxima of the novelty curve on the phrase grid, above the threshold.
    /// Neighbors are the adjacent grid positions, so a broad hump yields one peak.
    /// </summary>
    internal static List<(int Position, double Score)> PickPeaks(
        double[] novelty, int pStart, int pEnd, int phraseMeasures, int phase, double threshold)
    {
        var grid = Enumerable.Range(pStart, pEnd - pStart + 1).Where(p => p % phraseMeasures == phase).ToList();
        var peaks = new List<(int, double)>();
        for (var i = 0; i < grid.Count; i++)
        {
            var v = novelty[grid[i]];
            if (v <= threshold) continue;
            var leftOk = i == 0 || v >= novelty[grid[i - 1]];
            var rightOk = i == grid.Count - 1 || v > novelty[grid[i + 1]];
            if (leftOk && rightOk) peaks.Add((grid[i], v));
        }
        return peaks;
    }

    /// <summary>
    /// Accept boundaries strongest-first, skipping any that would leave a chapter
    /// shorter than minLength (at the song's edges or next to an accepted boundary).
    /// When two boundaries compete, the weaker one goes, not the later one.
    /// </summary>
    internal static List<int> SelectBoundaries(
        IReadOnlyList<(int Position, double Score)> candidates, int totalMeasures, int minLength)
    {
        var accepted = new List<int>();
        foreach (var (p, _) in candidates.OrderByDescending(c => c.Score))
        {
            if (p < minLength || totalMeasures - p < minLength) continue;
            if (accepted.Any(a => Math.Abs(a - p) < minLength)) continue;
            accepted.Add(p);
        }
        accepted.Sort();
        return accepted;
    }

    /// <summary>
    /// Assign section letters: a chapter gets the label of the most similar earlier
    /// chapter if it is close enough, otherwise the next unused letter.
    /// </summary>
    internal IReadOnlyList<Chapter> Label(
        IReadOnlyList<Chapter> chapters,
        IReadOnlyList<MeasureFingerprint> fingerprints,
        double[][] centered,
        double labelThreshold)
    {
        var first = chapters[0].Measures[0].Index;
        var distances = new double[chapters.Count, chapters.Count];
        for (var i = 0; i < chapters.Count; i++)
            for (var j = 0; j < i; j++)
                distances[i, j] = distances[j, i] = ChapterDistance(chapters[i], chapters[j], fingerprints, centered, first);

        LastDiagnostics = (LastDiagnostics ?? new SegmentationDiagnostics([], DefaultDistanceThreshold, distances, labelThreshold))
            with { Distances = distances, LabelThreshold = labelThreshold };

        var labels = new string[chapters.Count];
        var next = 0;
        for (var i = 0; i < chapters.Count; i++)
        {
            var best = -1;
            for (var j = 0; j < i; j++)
                if (best < 0 || distances[i, j] < distances[i, best]) best = j;
            labels[i] = best >= 0 && distances[i, best] < labelThreshold ? labels[best] : LabelName(next++);
        }

        if (chapters.Count > 1)
        {
            var rows = Enumerable.Range(0, chapters.Count).Select(i =>
                $"[{i}] {labels[i]}: " + string.Join(" ", Enumerable.Range(0, chapters.Count)
                    .Select(j => i == j ? "  -  " : distances[i, j].ToString("F2", System.Globalization.CultureInfo.InvariantCulture).PadLeft(5))));
            _log.Info($"  chapter distances (label threshold {labelThreshold:F2}):{Environment.NewLine}    " +
                      string.Join(Environment.NewLine + "    ", rows));
        }
        return chapters.Select((c, i) => c with { Label = labels[i] }).ToList();
    }

    /// <summary>
    /// How different two chapters are. With harmony available: mean cosine distance
    /// between their measures, compared position by position over the shorter chapter
    /// (so the same chord progression matches even with new instruments on top).
    /// Without it: cosine distance between the chapters' mean fingerprints.
    /// </summary>
    internal static double ChapterDistance(
        Chapter a, Chapter b, IReadOnlyList<MeasureFingerprint> fingerprints, double[][] centered, int firstIndex)
    {
        var length = Math.Min(a.Measures.Count, b.Measures.Count);
        var ia = a.Measures[0].Index - firstIndex;
        var ib = b.Measures[0].Index - firstIndex;
        if (fingerprints[ia].Harmony.Length == 0)
            return CosineDistance(
                WindowMean(centered, ia, a.Measures.Count),
                WindowMean(centered, ib, b.Measures.Count));

        double sum = 0;
        for (var k = 0; k < length; k++)
            sum += CosineDistance(fingerprints[ia + k].Harmony, fingerprints[ib + k].Harmony);
        return sum / length;
    }

    private static string LabelName(int n) => n < 26 ? ((char)('A' + n)).ToString() : $"S{n}";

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

    private static Chapter BuildChapter(int chapterIndex, IReadOnlyList<Measure> measures, int firstMeasure, int lastExclusive)
    {
        var slice = new List<Measure>(lastExclusive - firstMeasure);
        for (var m = firstMeasure; m < lastExclusive; m++) slice.Add(measures[m]);
        // Chapter tempo: beats per second over the whole chapter, so drift averages out.
        var seconds = (slice[^1].End - slice[0].Start).TotalSeconds;
        var bpm = slice.All(m => m.Beats.Count > 0) && seconds > 0
            ? 60.0 * slice.Sum(m => m.Beats.Count) / seconds
            : slice.Average(m => m.Bpm);
        return new Chapter(chapterIndex, slice[0].Start, slice[^1].End, bpm, slice, []);
    }
}
