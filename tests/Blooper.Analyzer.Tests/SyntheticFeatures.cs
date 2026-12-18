using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

internal static class SyntheticFeatures
{
    public const double BeatSeconds = 0.5;

    /// <summary>Major/minor triad chroma, e.g. Triad(0) = C major, Triad(9, minor: true) = A minor.</summary>
    public static double[] Triad(int root, bool minor = false)
    {
        var c = new double[12];
        c[root % 12] = 1.0;
        c[(root + (minor ? 3 : 4)) % 12] = 0.8;
        c[(root + 7) % 12] = 0.9;
        return c;
    }

    /// <summary>One beat per chroma row, 0.5 s apart, all stems at -20 dB.</summary>
    public static BeatFeatures FromChroma(IReadOnlyList<double[]> chroma, double[]? harmonicDb = null)
    {
        var n = chroma.Count;
        var db = harmonicDb ?? Enumerable.Repeat(-20.0, n).ToArray();
        return new BeatFeatures(
            Enumerable.Range(0, n).Select(i => i * BeatSeconds).ToList(),
            chroma,
            Enumerable.Range(0, n).Select(_ => new double[13]).ToList(),
            new Dictionary<string, double[]> { ["bass"] = db, ["other"] = db },
            TuningSemitones: 0);
    }

    public static List<Measure> Measures(int count, int beatsPerMeasure = 4)
        => Enumerable.Range(0, count).Select(i =>
        {
            var start = i * beatsPerMeasure * BeatSeconds;
            return new Measure(i, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(start + beatsPerMeasure * BeatSeconds), 120)
            {
                Beats = Enumerable.Range(0, beatsPerMeasure).Select(b => TimeSpan.FromSeconds(start + b * BeatSeconds)).ToList(),
            };
        }).ToList();
}
