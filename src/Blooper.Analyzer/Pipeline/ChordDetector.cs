using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

/// <param name="BeatLabels">The chord on each beat ("N" = no chord).</param>
/// <param name="BeatFit">Cosine similarity between each beat's chroma and its chord's template (NaN for "N").</param>
public sealed record ChordAnalysis(IReadOnlyList<ChordSpan> Spans, IReadOnlyList<string> BeatLabels, IReadOnlyList<double> BeatFit);

/// <summary>
/// Beat-level chord recognition: major/minor triad templates matched against the
/// beat-synchronous chord chroma (upper harmony plus bass, log-compressed), plus a bonus
/// for the chord whose root the bass is playing, smoothed with Viterbi decoding so a
/// chord only changes when the evidence for the new one outweighs a fixed change penalty.
/// </summary>
/// <remarks>
/// Settings chosen on the Isophonics Beatles annotations (benchmarks/chords): against
/// plain chroma of all harmonic stems, majmin recall went from 0.738 to 0.792 on 18 songs
/// (0.738 to 0.784 on the half not used for tuning); deciding major/minor from the upper
/// harmony alone where it clearly disagrees: 0.792 to 0.801 (all of it from one song, none
/// worse). 7th chords and inversions read from
/// chroma were wrong more often than right there, so they are not reported.
/// </remarks>
public static class ChordDetector
{
    public const string NoChord = "N";

    // Cost of a chord change, in cosine-similarity units per beat. Higher = fewer,
    // longer chords; lower = follows passing tones and noise.
    public const double DefaultChangePenalty = 0.12;

    // Weight of the bass playing the chord's root (the bass chroma sums to 1 per beat).
    public const double BassRootWeight = 0.3;
    // Major or minor is re-decided per chord from the upper harmony alone when one third is at
    // least this much stronger there than the other: the bass's overtones include the major
    // third (an E bass sounds a G#), which can turn a minor chord major (Zombie: Em read as E).
    public const double UpperThirdMargin = 0.15;
    // Beats whose harmonic stems are this far below the song's loudest beat are "N".
    public const double DefaultSilenceDb = 40.0;

    private static readonly (string Label, int[] Intervals)[] Qualities =
    [
        ("", [0, 4, 7]),   // major
        ("m", [0, 3, 7]),  // minor
    ];

    internal static readonly IReadOnlyList<(string Label, double[] Template)> Templates = BuildTemplates();

    // Root pitch class of each template (templates are built quality by quality, root 0..11).
    private static readonly int[] Roots = Enumerable.Range(0, Templates.Count).Select(i => i % 12).ToArray();

    public static IReadOnlyList<ChordSpan> Detect(
        BeatFeatures features,
        double changePenalty = DefaultChangePenalty,
        double silenceDb = DefaultSilenceDb)
        => Analyze(features, changePenalty, silenceDb).Spans;

    public static ChordAnalysis Analyze(
        BeatFeatures features,
        double changePenalty = DefaultChangePenalty,
        double silenceDb = DefaultSilenceDb,
        IReadOnlySet<int>? strongBeats = null)
    {
        var n = features.Count;
        if (n == 0) return new ChordAnalysis([], [], []);

        var loudness = features.HarmonicRmsDb();
        var silent = loudness.Max() - silenceDb;
        // Chord chroma when the features have it (0.6+), else the plain harmonic chroma.
        var chroma = features.ChordChroma.Count == n ? features.ChordChroma : features.Chroma;
        var bass = features.BassChroma.Count == n ? features.BassChroma : null;

        // Emission scores: cosine similarity to each template; N wins only on silence.
        var states = Templates.Count + 1;
        var noChord = Templates.Count;
        var emission = new double[n][];
        for (var i = 0; i < n; i++)
        {
            emission[i] = new double[states];
            var isSilent = loudness[i] < silent;
            for (var s = 0; s < Templates.Count; s++)
                emission[i][s] = isSilent ? -1
                    : Cosine(chroma[i], Templates[s].Template) + (bass is null ? 0 : BassRootWeight * bass[i][Roots[s]]);
            emission[i][noChord] = isSilent ? 1 : -1;
        }

        var path = Viterbi(emission, changePenalty);
        if (strongBeats is not null && features.ChordChromaHalf.Count == 2 * n)
            DelayPushedChords(path, strongBeats, noChord, (beat, s) =>
                Cosine(features.ChordChromaHalf[2 * beat], Templates[s].Template)
                + (features.BassChromaHalf.Count == 2 * n ? BassRootWeight * features.BassChromaHalf[2 * beat][Roots[s]] : 0));
        if (features.UpperChroma.Count == n) ThirdsFromUpper(path, features.UpperChroma, noChord);

        var labels = path.Select(s => s == noChord ? NoChord : Templates[s].Label).ToArray();
        // Fit without the bass bonus, so it stays a cosine similarity (used by the confidence estimate).
        var fit = path.Select((s, i) => s == noChord ? double.NaN : Cosine(chroma[i], Templates[s].Template)).ToArray();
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

    // A chord change on the beat before a strong beat moves to that strong beat unless the new chord fits
    // the first half of its beat better than the old one by at least this much.
    public const double PushedChordMargin = 0.1;

    /// <summary>
    /// The beats chords usually change on, as indexes into the features' beats: the first of every bar,
    /// and the third of a bar of four. Pickups have none.
    /// </summary>
    public static IReadOnlySet<int> StrongBeats(BeatFeatures features, IEnumerable<Measure> measures)
    {
        var strong = new HashSet<int>();
        foreach (var measure in measures.Where(m => !m.Pickup))
        {
            var beats = MeasureFingerprinter.BeatIndices(features, measure).ToList();
            if (beats.Count > 0) strong.Add(beats[0]);
            if (beats.Count == 4) strong.Add(beats[2]);
        }
        return strong;
    }

    /// <summary>
    /// Pushed chords: players often strike a chord on the "and" before the bar and let it ring into it. It
    /// fills half of the beat before, enough to win that whole beat, which put chords a beat early (against
    /// chords corrected by hand: 32 early, 1 late). So a change on the beat before a strong beat moves to
    /// the strong beat, unless the first half of its own beat is already clearly the new chord
    /// (<paramref name="firstHalf"/>: how well a chord fits the first half of a beat). Only chords that last
    /// into the strong beat move; a change on a strong beat stays.
    /// </summary>
    internal static void DelayPushedChords(int[] path, IReadOnlySet<int> strongBeats, int noChord, Func<int, int, double> firstHalf)
    {
        var before = path[0];  // the chord on the beat before, as detected (not as moved)
        for (var i = 1; i < path.Length - 1; i++)
        {
            var (old, now) = (before, path[i]);
            before = now;
            if (now == old || path[i + 1] != now || old == noChord || now == noChord) continue;
            if (!strongBeats.Contains(i + 1) || strongBeats.Contains(i)) continue;
            if (firstHalf(i, now) - firstHalf(i, old) < PushedChordMargin) path[i] = old;
        }
    }

    /// <summary>
    /// For each run of one chord, switches major/minor (same root) when the upper harmony's
    /// thirds clearly say the other; templates are major for 0..11, minor for 12..23.
    /// </summary>
    internal static void ThirdsFromUpper(int[] path, IReadOnlyList<double[]> upper, int noChord)
    {
        var start = 0;
        for (var i = 1; i <= path.Length; i++)
        {
            if (i < path.Length && path[i] == path[start]) continue;
            var s = path[start];
            if (s != noChord)
            {
                var root = s % 12;
                var minor = s >= 12;
                double m3 = 0, M3 = 0;
                for (var b = start; b < i; b++) { m3 += upper[b][(root + 3) % 12]; M3 += upper[b][(root + 4) % 12]; }
                var flip = minor ? M3 > m3 * (1 + UpperThirdMargin) : m3 > M3 * (1 + UpperThirdMargin);
                if (flip)
                    for (var b = start; b < i; b++) path[b] = minor ? root : 12 + root;
            }
            start = i;
        }
    }

    // A beat's bass note: its strongest pitch class in the bass stem, if it has this share of the beat.
    public const double BassNoteShare = 0.3;

    // A bass note outside the chord (a slash chord) must have this share on every beat of the chord, ...
    public const double OutsideBassShare = 0.4;

    // ... over at least this many beats.
    public const int OutsideBassBeats = 2;

    private static readonly string[] NoteNames = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    /// <summary>
    /// Slash chords: when the bass stem clearly plays another note than the root, on the chord's
    /// first beat and on at least half of its beats (that note has at least
    /// <see cref="BassNoteShare"/> of the beat's bass, C2..B4), the chord gets it ("D/F#"). A note
    /// outside the chord needs more (<see cref="OutsideBassShare"/> on every beat, at least
    /// <see cref="OutsideBassBeats"/> beats): with the same evidence as a chord tone, bass notes
    /// outside the chord made majmin_inv worse (Beatles 0.798 -> 0.788, Billboard 0.672 -> 0.660);
    /// with this they are rare (0.07% of the time; the Beatles reference has 1.3%) and neutral.
    /// </summary>
    /// <remarks>
    /// Run after <see cref="ChordQualityRefiner"/>, which fixes the roots of inversions the bass
    /// bonus got wrong. Inversions alone, measured on the Beatles: majmin_inv 0.797 -> 0.800; on 9
    /// Billboard songs 0.672 -> 0.673. A lower share (0.25, 0.2), or the strongest note over the
    /// whole chord, made majmin_inv worse on both.
    /// </remarks>
    public static IReadOnlyList<ChordSpan> AddBassNotes(IReadOnlyList<ChordSpan> spans, BeatFeatures features)
        => features.BassNotes.Count != features.Count ? spans
            : spans.Select(s => BassNote(s, features.BeatTimes, features.BassNotes) is { } bass
                ? s with { Label = ChordLabel.WithBass(s.Label, Array.IndexOf(ChordLabel.NoteNames, bass)) } : s).ToList();


    /// <summary>The note the bass clearly holds under the chord when it is not the root, or null.</summary>
    internal static string? BassNote(ChordSpan span, IReadOnlyList<double> beatTimes, IReadOnlyList<double[]> bassNotes)
    {
        var label = ChordLabel.Parse(span.Label);
        if (span.Label == NoChord || label.Bass is not null) return null;
        if (ChordLabel.RootOf(label.Chord) is not var (root, _)) return null;

        var start = span.Start.TotalSeconds - 1e-3;
        var end = span.End.TotalSeconds - 1e-3;
        var notes = Enumerable.Range(0, Math.Min(beatTimes.Count, bassNotes.Count))
            .Where(i => beatTimes[i] >= start && beatTimes[i] < end)
            .Select(i => bassNotes[i] is { Length: 12 } row && row.Max() >= BassNoteShare ? Array.IndexOf(row, row.Max()) : -1)
            .ToList();
        if (notes.Count == 0 || notes[0] < 0 || notes[0] == root || notes.Count(n => n == notes[0]) * 2 < notes.Count) return null;
        var interval = ((notes[0] - root) % 12 + 12) % 12;
        if (ChordLabel.TonesOf(ChordLabel.RootOf(label.Chord)!.Value.Suffix) is { } tones && tones.Contains(interval))
            return NoteNames[notes[0]];
        // A note outside the chord needs more: held on every beat of at least OutsideBassBeats, with
        // OutsideBassShare of the bass on each (a passing note is not a slash chord).
        var strong = Enumerable.Range(0, Math.Min(beatTimes.Count, bassNotes.Count))
            .Where(i => beatTimes[i] >= start && beatTimes[i] < end)
            .All(i => bassNotes[i] is { Length: 12 } row && row[notes[0]] >= OutsideBassShare);
        return strong && notes.Count >= OutsideBassBeats ? NoteNames[notes[0]] : null;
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
