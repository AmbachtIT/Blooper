using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

/// <param name="BeatLabels">The chord on each beat ("N" = no chord).</param>
/// <param name="BeatFit">Cosine similarity between each beat's chroma and its chord's template (NaN for "N").</param>
public sealed record ChordAnalysis(IReadOnlyList<ChordSpan> Spans, IReadOnlyList<string> BeatLabels, IReadOnlyList<double> BeatFit);

/// <summary>
/// Beat-level chord recognition: major/minor triad templates matched against the
/// beat-synchronous chroma, smoothed with Viterbi decoding so a chord only changes
/// when the evidence for the new one outweighs a fixed change penalty.
/// </summary>
public static class ChordDetector
{
    public const string NoChord = "N";

    // Cost of a chord change, in cosine-similarity units per beat. Higher = fewer,
    // longer chords; lower = follows passing tones and noise.
    public const double DefaultChangePenalty = 0.15;
    // Beats whose harmonic stems are this far below the song's loudest beat are "N".
    public const double DefaultSilenceDb = 40.0;

    private static readonly (string Label, int[] Intervals)[] Qualities =
    [
        ("", [0, 4, 7]),   // major
        ("m", [0, 3, 7]),  // minor
    ];

    internal static readonly IReadOnlyList<(string Label, double[] Template)> Templates = BuildTemplates();

    public static IReadOnlyList<ChordSpan> Detect(
        BeatFeatures features,
        double changePenalty = DefaultChangePenalty,
        double silenceDb = DefaultSilenceDb)
        => Analyze(features, changePenalty, silenceDb).Spans;

    public static ChordAnalysis Analyze(
        BeatFeatures features,
        double changePenalty = DefaultChangePenalty,
        double silenceDb = DefaultSilenceDb)
    {
        var n = features.Count;
        if (n == 0) return new ChordAnalysis([], [], []);

        var loudness = features.HarmonicRmsDb();
        var silent = loudness.Max() - silenceDb;

        // Emission scores: cosine similarity to each template; N wins only on silence.
        var states = Templates.Count + 1;
        var noChord = Templates.Count;
        var emission = new double[n][];
        for (var i = 0; i < n; i++)
        {
            emission[i] = new double[states];
            var isSilent = loudness[i] < silent;
            for (var s = 0; s < Templates.Count; s++)
                emission[i][s] = isSilent ? -1 : Cosine(features.Chroma[i], Templates[s].Template);
            emission[i][noChord] = isSilent ? 1 : -1;
        }

        var path = Viterbi(emission, changePenalty);

        var labels = path.Select(s => s == noChord ? NoChord : Templates[s].Label).ToArray();
        var fit = path.Select((s, i) => s == noChord ? double.NaN : emission[i][s]).ToArray();
        var period = MeasureDetector.Median(Enumerable.Range(1, n - 1)
            .Select(i => features.BeatTimes[i] - features.BeatTimes[i - 1]));
        var spans = new List<ChordSpan>();
        var startBeat = 0;
        for (var i = 1; i <= n; i++)
        {
            if (i < n && labels[i] == labels[startBeat]) continue;
            var end = i < n ? features.BeatTimes[i] : features.BeatTimes[n - 1] + period;
            spans.Add(new ChordSpan(
                TimeSpan.FromSeconds(features.BeatTimes[startBeat]), TimeSpan.FromSeconds(end), labels[startBeat]));
            startBeat = i;
        }
        return new ChordAnalysis(spans, labels, fit);
    }

    /// <summary>The spans overlapping [start, end), clipped to that range.</summary>
    public static IReadOnlyList<ChordSpan> Clip(IReadOnlyList<ChordSpan> spans, TimeSpan start, TimeSpan end)
        => spans
            .Where(s => s.End > start && s.Start < end)
            .Select(s => s with { Start = s.Start < start ? start : s.Start, End = s.End > end ? end : s.End })
            .Where(s => s.End - s.Start > TimeSpan.FromMilliseconds(1))
            .ToList();

    internal static int[] Viterbi(double[][] emission, double changePenalty)
    {
        var n = emission.Length;
        var states = emission[0].Length;
        var score = (double[])emission[0].Clone();
        var back = new int[n][];
        for (var i = 1; i < n; i++)
        {
            back[i] = new int[states];
            var bestPrev = 0;
            for (var s = 1; s < states; s++) if (score[s] > score[bestPrev]) bestPrev = s;

            var next = new double[states];
            for (var s = 0; s < states; s++)
            {
                // Either stay in s, or switch from the best state paying the penalty.
                var stay = score[s];
                var change = score[bestPrev] - changePenalty;
                if (stay >= change) { next[s] = stay; back[i][s] = s; }
                else { next[s] = change; back[i][s] = bestPrev; }
                next[s] += emission[i][s];
            }
            score = next;
        }

        var path = new int[n];
        var last = 0;
        for (var s = 1; s < states; s++) if (score[s] > score[last]) last = s;
        path[n - 1] = last;
        for (var i = n - 1; i > 0; i--) path[i - 1] = back[i][path[i]];
        return path;
    }

    private static List<(string, double[])> BuildTemplates()
    {
        var result = new List<(string, double[])>();
        foreach (var (quality, intervals) in Qualities)
        {
            for (var root = 0; root < 12; root++)
            {
                var t = new double[12];
                foreach (var iv in intervals) t[(root + iv) % 12] = 1;
                result.Add((ScaleDetector.TonicNames[root] + quality, t));
            }
        }
        return result;
    }

    private static double Cosine(double[] a, double[] b)
    {
        double dot = 0, ma = 0, mb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; ma += a[i] * a[i]; mb += b[i] * b[i]; }
        return ma < 1e-12 || mb < 1e-12 ? 0 : dot / Math.Sqrt(ma * mb);
    }
}
