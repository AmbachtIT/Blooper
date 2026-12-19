using System.Text.Json;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Refines the detected triads with the BTC chord model (scripts/btc_chords.py, large
/// vocabulary): it changes the root and settles major vs minor where it is confident and
/// disagrees, and adds 7ths and sus chords only where it is very sure and agrees with the triad.
/// </summary>
/// <remarks>
/// Root: when BTC gives another root (all its chords there together) a probability of at least
/// <see cref="MinRootProbability"/>, the chord becomes BTC's major or minor triad on that root.
/// Our bass bonus can make the bass note the root of an inversion (D/F# read as F#m, G/B as Bm,
/// Eb/G as Gm). Measured on the Beatles (majmin 0.811 -> 0.829, optimistic: BTC was trained on
/// them) and, out of sample, on 9 McGill Billboard songs (majmin 0.670 -> 0.684, root
/// 0.705 -> 0.721); 0.5 was worse on Billboard, 0.7 and 0.8 gained less.
/// Major/minor: when BTC gives the other
/// quality family (major: maj, 7, maj7, maj6; minor: min, m7, m6, minmaj7) at the same root a
/// probability of at least <see cref="MinFlipProbability"/>, the triad follows BTC. Distorted
/// guitars and bass overtones can make a minor chord read as major (Zombie: Em as E, fixed by
/// this); on the Beatles benchmark majmin 0.792 -> 0.808 (BTC knows those songs, so optimistic).
/// Extensions: BTC decides them. Its probabilities are averaged over each chord
/// span on the non-vocal stems. An extension is used when BTC's most likely chord there has the
/// same root, a compatible quality (7 and maj7 on a major chord, m7 on a minor one, sus2/sus4 on
/// either) and a probability of at least the extension's threshold.
/// On the Isophonics Beatles benchmark, dominant 7ths at p >= 0.8 cover about 1% of the time and
/// are right 97% of that time (sevenths 0.726 -> 0.737; triad scores unchanged); m7, maj7 and sus
/// never reached 0.8 there (m7 at 0.7: 67% right), so they have no measured precision and need
/// 0.85. BTC was trained partly on those annotations, so expect it to be right somewhat less
/// often on other songs. A check of the 7th in our own chroma did not separate right from wrong
/// (overtones), so it is not used.
/// </remarks>
public sealed class ChordQualityRefiner
{
    /// <summary>Threshold for dominant 7ths (measured); the other extensions need <see cref="MinProbabilityUnmeasured"/>.</summary>
    public const double MinProbability = 0.8, MinProbabilityUnmeasured = 0.85;

    /// <summary>BTC's probability for the other quality family needed to switch major/minor.</summary>
    public const double MinFlipProbability = 0.7;

    /// <summary>BTC's probability for another root (all its chords together) needed to change the root.</summary>
    public const double MinRootProbability = 0.6;

    private static readonly HashSet<string> MajorFamily = ["maj", "7", "maj7", "maj6"];
    private static readonly HashSet<string> MinorFamily = ["min", "min7", "min6", "minmaj7"];

    /// <summary>BTC quality -> chord suffix, the triad it may extend (null: either) and the minimum probability.</summary>
    private static readonly Dictionary<string, (string Suffix, string? Triad, double MinP)> Extensions = new()
    {
        ["7"] = ("7", "maj", MinProbability), ["maj7"] = ("maj7", "maj", MinProbabilityUnmeasured),
        ["min7"] = ("m7", "min", MinProbabilityUnmeasured),
        ["sus4"] = ("sus4", null, MinProbabilityUnmeasured), ["sus2"] = ("sus2", null, MinProbabilityUnmeasured),
    };

    private static readonly string[] Roots = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    private readonly IConsoleLogger _log;

    public ChordQualityRefiner(IConsoleLogger log) => _log = log;

    /// <summary>The chords with extensions where BTC is sure; unchanged when BTC is not installed or fails.</summary>
    public async Task<IReadOnlyList<ChordSpan>> RefineAsync(IReadOnlyList<ChordSpan> chords, IReadOnlyList<string> audio,
        string workDir, CancellationToken ct = default)
    {
        if (!ToolBootstrap.BtcAvailable)
        {
            _log.Warn("  BTC chord model not installed (run `blooper bootstrap`): no 7ths or sus chords.");
            return chords;
        }
        if (audio.Count == 0 || chords.All(c => c.Label == ChordDetector.NoChord)) return chords;

        Directory.CreateDirectory(workDir);
        var spansJson = Path.Combine(workDir, "btc-spans.json");
        var outJson = Path.Combine(workDir, "btc-chords.json");
        await File.WriteAllTextAsync(spansJson,
            JsonSerializer.Serialize(chords.Select(c => new[] { c.Start.TotalSeconds, c.End.TotalSeconds })), ct);
        try
        {
            await PythonEnvironment.RunScriptAsync("btc_chords.py",
                [outJson, "--btc", ToolBootstrap.BtcDir, "--spans", spansJson, "--audio", .. audio], _log, streamOutput: false, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warn($"  BTC failed, chords stay triads: {e.Message}");
            return chords;
        }
        var refined = Apply(chords, await File.ReadAllTextAsync(outJson, ct));
        var changed = refined.Zip(chords).Count(p => p.First.Label != p.Second.Label);
        _log.Info($"  chords refined by BTC (major/minor where it disagrees, 7ths/sus where very sure): {changed} of {chords.Count} spans");
        return refined;
    }

    internal static IReadOnlyList<ChordSpan> Apply(IReadOnlyList<ChordSpan> chords, string btcJson)
    {
        using var doc = JsonDocument.Parse(btcJson);
        var labels = doc.RootElement.GetProperty("labels").EnumerateArray().Select(l => l.GetString() ?? "").ToArray();
        var spans = doc.RootElement.GetProperty("spans").EnumerateArray()
            .Select(s => s.EnumerateArray().Select(v => v.GetDouble()).ToArray()).ToArray();
        return chords.Select((c, i) => i < spans.Length && Extend(c.Label, labels, spans[i]) is { } label ? c with { Label = label } : c).ToList();
    }

    internal static string? Extend(string label, string[] labels, double[] probs)
    {
        if (label == ChordDetector.NoChord || probs.Length != labels.Length || probs.Length == 0) return null;
        var rootName = label.Length > 1 && label[1] == '#' ? label[..2] : label[..1];
        var root = Array.IndexOf(Roots, rootName);
        var triad = label[rootName.Length..] == "m" ? "min" : label.Length == rootName.Length ? "maj" : null;
        if (root < 0 || triad is null) return null;

        // BTC's probabilities summed per root, and per root for each quality family
        var rootP = new double[12];
        var majorP = new double[12];
        var minorP = new double[12];
        for (var i = 0; i < labels.Length; i++)
        {
            if (labels[i].Split(':') is not [var r0, var q0]) continue;
            var k = Array.IndexOf(Roots, r0);
            if (k < 0) continue;
            rootP[k] += probs[i];
            if (MajorFamily.Contains(q0)) majorP[k] += probs[i];
            if (MinorFamily.Contains(q0)) minorP[k] += probs[i];
        }

        // the root: follow BTC when it is confident about another one (the bass bonus can make
        // the bass note the root: D/F# read as F#m), with BTC's major/minor at that root
        var btcRoot = Array.IndexOf(rootP, rootP.Max());
        var flipped = false;
        if (btcRoot != root && rootP[btcRoot] >= MinRootProbability)
        {
            root = btcRoot;
            rootName = Roots[root];
            triad = minorP[root] > majorP[root] ? "min" : "maj";
            flipped = true;
        }
        // major/minor: follow BTC when it is confident about the other family at this root
        else if (triad == "min" ? majorP[root] >= MinFlipProbability : minorP[root] >= MinFlipProbability)
        {
            triad = triad == "min" ? "maj" : "min";
            flipped = true;
        }
        var basic = rootName + (triad == "min" ? "m" : "");

        var best = Array.IndexOf(probs, probs.Max());
        if (probs[best] >= MinProbability && labels[best].Split(':') is [var r, var q]
            && Array.IndexOf(Roots, r) == root && Extensions.TryGetValue(q, out var ext) && probs[best] >= ext.MinP
            && (ext.Triad is null || ext.Triad == triad))
            return rootName + ext.Suffix;
        return flipped ? basic : null;
    }
}
