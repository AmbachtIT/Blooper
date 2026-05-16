using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed class ScaleDetector
{
    public const int DefaultTopN = 3;

    // Krumhansl-Kessler key profiles (Krumhansl, "Cognitive Foundations of
    // Musical Pitch"). Indices are scale-degree distances from the tonic.
    private static readonly double[] KrumhanslMajor =
        { 6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88 };
    private static readonly double[] KrumhanslMinor =
        { 6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17 };

    private static readonly string[] TonicNames =
        { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    private const int AnalysisSampleRate = 22050;

    private readonly IConsoleLogger _log;

    public ScaleDetector(IConsoleLogger log)
    {
        _log = log;
    }

    public async Task<IReadOnlyList<ScaleCandidate>> AnalyzeAsync(
        IReadOnlyList<WaveFile> stems,
        int topN = DefaultTopN,
        CancellationToken ct = default)
    {
        if (stems.Count == 0)
            throw new ArgumentException("At least one stem is required.", nameof(stems));

        var buffers = new List<AudioBuffer>(stems.Count);
        foreach (var stem in stems)
            buffers.Add(await AudioReader.ReadMonoAsync(stem.Path, AnalysisSampleRate, ct));

        var minLen = buffers.Min(b => b.Samples.Length);
        var mix = new float[minLen];
        foreach (var buf in buffers)
        {
            var span = buf.Samples.AsSpan(0, minLen);
            for (var i = 0; i < minLen; i++) mix[i] += span[i];
        }

        var chroma = ChromaProfiler.Profile(mix, AnalysisSampleRate);
        return RankCandidates(chroma, topN);
    }

    private static List<ScaleCandidate> RankCandidates(double[] chroma, int topN)
    {
        var candidates = new List<ScaleCandidate>(24);
        for (var tonic = 0; tonic < 12; tonic++)
        {
            AddCandidate(candidates, chroma, tonic, "major", KrumhanslMajor);
            AddCandidate(candidates, chroma, tonic, "minor", KrumhanslMinor);
        }
        candidates.Sort((a, b) => b.Fitness.CompareTo(a.Fitness));
        if (candidates.Count > topN) candidates.RemoveRange(topN, candidates.Count - topN);
        return candidates;
    }

    private static void AddCandidate(
        List<ScaleCandidate> dest, double[] chroma, int tonic, string mode, double[] profile)
    {
        var rotated = new double[12];
        for (var i = 0; i < 12; i++) rotated[(i + tonic) % 12] = profile[i];
        var r = Pearson(chroma, rotated);
        dest.Add(new ScaleCandidate(new Scale(TonicNames[tonic], mode), r));
    }

    private static double Pearson(double[] a, double[] b)
    {
        var n = a.Length;
        double sumA = 0.0, sumB = 0.0;
        for (var i = 0; i < n; i++) { sumA += a[i]; sumB += b[i]; }
        var meanA = sumA / n;
        var meanB = sumB / n;
        double cov = 0.0, varA = 0.0, varB = 0.0;
        for (var i = 0; i < n; i++)
        {
            var da = a[i] - meanA;
            var db = b[i] - meanB;
            cov += da * db;
            varA += da * da;
            varB += db * db;
        }
        var denom = Math.Sqrt(varA * varB);
        return denom > 0.0 ? cov / denom : 0.0;
    }
}
