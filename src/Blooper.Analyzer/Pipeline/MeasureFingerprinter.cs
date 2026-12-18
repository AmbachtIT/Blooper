using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// One feature vector per measure for chapter segmentation, built by averaging the
/// beat-synchronous features over the measure's beats. Three blocks:
/// <list type="bullet">
/// <item>harmony: 12-bin CQT chroma (which chords are playing)</item>
/// <item>timbre: MFCC 1-12 of the mix (how it sounds; MFCC 0 is plain loudness)</item>
/// <item>instrumentation: per-stem loudness in dB (who is playing)</item>
/// </list>
/// Every dimension is z-scored across the song, and each block is scaled by
/// weight / sqrt(dimension count), so a block's influence on distances does not
/// depend on how many dimensions it has.
/// </summary>
public static class MeasureFingerprinter
{
    public const double DefaultChromaWeight = 1.0;
    public const double DefaultTimbreWeight = 1.0;
    public const double DefaultStemWeight = 1.0;

    // Silence in a stem reads as -inf dB; anything below this is "not playing".
    private const double StemFloorDb = -60.0;
    private const double MinStd = 1e-6;

    public static readonly string[] StemOrder = ["vocals", "drums", "bass", "other"];

    public static IReadOnlyList<MeasureFingerprint> Fingerprint(
        BeatFeatures features,
        IReadOnlyList<Measure> measures,
        double chromaWeight = DefaultChromaWeight,
        double timbreWeight = DefaultTimbreWeight,
        double stemWeight = DefaultStemWeight)
    {
        if (measures.Count == 0) return [];

        var stems = StemOrder.Where(features.StemRmsDb.ContainsKey).ToArray();
        var blocks = new List<(double[][] Rows, double Weight)>
        {
            (measures.Select(m => Mean(features, m, i => features.Chroma[i])).ToArray(), chromaWeight),
            (measures.Select(m => Mean(features, m, i => features.Mfcc[i][1..])).ToArray(), timbreWeight),
        };
        if (stems.Length > 0)
            blocks.Add((measures.Select(m => Mean(features, m, i =>
                stems.Select(s => Math.Max(StemFloorDb, features.StemRmsDb[s][i])).ToArray())).ToArray(), stemWeight));

        // Keep a copy of the z-scored chroma for repetition detection.
        var harmony = blocks[0].Rows.Select(r => (double[])r.Clone()).ToArray();
        ZScoreColumns(harmony);

        var combined = new double[measures.Count][];
        for (var m = 0; m < measures.Count; m++) combined[m] = [];
        foreach (var (rows, weight) in blocks)
        {
            if (weight <= 0) continue;
            ZScoreColumns(rows);
            var scale = weight / Math.Sqrt(rows[0].Length);
            for (var m = 0; m < measures.Count; m++)
                combined[m] = [.. combined[m], .. rows[m].Select(x => x * scale)];
        }

        return measures.Select((m, i) => new MeasureFingerprint(m.Index, combined[i]) { Harmony = harmony[i] }).ToList();
    }

    /// <summary>Indices into features.BeatTimes of the beats that start inside the measure.</summary>
    public static IEnumerable<int> BeatIndices(BeatFeatures features, Measure measure)
    {
        const double tolerance = 1e-3;
        var start = measure.Start.TotalSeconds - tolerance;
        var end = measure.End.TotalSeconds - tolerance;
        for (var i = 0; i < features.Count; i++)
        {
            var t = features.BeatTimes[i];
            if (t >= start && t < end) yield return i;
        }
    }

    private static double[] Mean(BeatFeatures features, Measure measure, Func<int, double[]> row)
    {
        double[]? sum = null;
        var n = 0;
        foreach (var i in BeatIndices(features, measure))
        {
            var r = row(i);
            sum ??= new double[r.Length];
            for (var d = 0; d < r.Length; d++) sum[d] += r[d];
            n++;
        }
        if (sum is null)
        {
            // Measure without a feature beat (shouldn't happen): use the nearest beat.
            var nearest = Enumerable.Range(0, features.Count)
                .MinBy(i => Math.Abs(features.BeatTimes[i] - measure.Start.TotalSeconds));
            return (double[])row(nearest).Clone();
        }
        for (var d = 0; d < sum.Length; d++) sum[d] /= n;
        return sum;
    }

    internal static void ZScoreColumns(double[][] rows)
    {
        var dim = rows[0].Length;
        for (var d = 0; d < dim; d++)
        {
            var mean = rows.Average(r => r[d]);
            var std = Math.Sqrt(rows.Average(r => (r[d] - mean) * (r[d] - mean)));
            if (std < MinStd) std = 1.0; // constant column: centered to zero, no amplification
            foreach (var r in rows) r[d] = (r[d] - mean) / std;
        }
    }
}
