using System.Text.Json;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

/// <summary>Beat-synchronous features from scripts/features.py.</summary>
public sealed record BeatFeatures(
    IReadOnlyList<double> BeatTimes,
    IReadOnlyList<double[]> Chroma,
    IReadOnlyList<double[]> Mfcc,
    IReadOnlyDictionary<string, double[]> StemRmsDb,
    double TuningSemitones)
{
    /// <summary>
    /// Per stem (drums, bass, other), per beat, onset strength at each of the four
    /// 16th-note positions, relative to the stem's 95th percentile (about 1 = a clear hit).
    /// </summary>
    public IReadOnlyDictionary<string, double[][]> Onsets16 { get; init; } = new Dictionary<string, double[][]>();

    /// <summary>
    /// Chroma for chord recognition: the upper harmony (guitar, piano, other) and the bass,
    /// each log-compressed, summed per pitch class. Empty for features from before 0.6.
    /// </summary>
    public IReadOnlyList<double[]> ChordChroma { get; init; } = [];

    /// <summary>The upper-harmony part of <see cref="ChordChroma"/> (without the bass). Empty before 0.7.</summary>
    public IReadOnlyList<double[]> UpperChroma { get; init; } = [];

    /// <summary>The bass stem's pitch classes per beat (summing to 1, or all 0 without bass).</summary>
    public IReadOnlyList<double[]> BassChroma { get; init; } = [];

    /// <summary>
    /// The bass stem's pitch classes per beat from C2..B4, uncompressed, summing to 1 (0 without
    /// bass): which note the bass plays, for slash chords. Empty before 0.8.
    /// </summary>
    public IReadOnlyList<double[]> BassNotes { get; init; } = [];

    /// <summary><see cref="ChordChroma"/> per half beat (two rows a beat). Empty before 0.10.</summary>
    public IReadOnlyList<double[]> ChordChromaHalf { get; init; } = [];

    /// <summary><see cref="BassChroma"/> per half beat (two rows a beat). Empty before 0.10.</summary>
    public IReadOnlyList<double[]> BassChromaHalf { get; init; } = [];

    /// <summary>Upper-harmony stems for <see cref="ChordChroma"/>: the harmonic stems without bass.</summary>
    public static readonly string[] UpperStemNames = ["guitar", "piano", "other"];

    public int Count => BeatTimes.Count;

    /// <summary>Loudness of the harmonic stems (bass, other, guitar, piano) per beat, in dB.</summary>
    public double[] HarmonicRmsDb()
    {
        var result = new double[Count];
        for (var i = 0; i < Count; i++)
        {
            double power = 0;
            foreach (var name in StemSet.HarmonicStemNames)
                if (StemRmsDb.TryGetValue(name, out var db)) power += Math.Pow(10, db[i] / 10);
            result[i] = 10 * Math.Log10(power + 1e-12);
        }
        return result;
    }

    internal static BeatFeatures Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        static double[] Row(JsonElement e) => e.EnumerateArray().Select(x => x.GetDouble()).ToArray();

        var stems = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in root.GetProperty("stem_rms_db").EnumerateObject())
            stems[p.Name] = Row(p.Value);

        var onsets = new Dictionary<string, double[][]>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("onsets16", out var o))
            foreach (var p in o.EnumerateObject())
                onsets[p.Name] = p.Value.EnumerateArray().Select(Row).ToArray();

        static List<double[]> Rows(JsonElement root, string name)
            => root.TryGetProperty(name, out var e) ? e.EnumerateArray().Select(Row).ToList() : [];

        return new BeatFeatures(
            Row(root.GetProperty("beat_times")),
            root.GetProperty("chroma").EnumerateArray().Select(Row).ToList(),
            root.GetProperty("mfcc").EnumerateArray().Select(Row).ToList(),
            stems,
            root.GetProperty("tuning").GetDouble())
        {
            Onsets16 = onsets,
            ChordChroma = Rows(root, "chord_chroma"),
            BassChroma = Rows(root, "bass_chroma"),
            UpperChroma = Rows(root, "upper_chroma"),
            BassNotes = Rows(root, "bass_notes"),
            ChordChromaHalf = Rows(root, "chord_chroma_half"),
            BassChromaHalf = Rows(root, "bass_chroma_half"),
        };
    }
}

public sealed class FeatureExtractor
{
    private readonly IConsoleLogger _log;

    public FeatureExtractor(IConsoleLogger log)
    {
        _log = log;
    }

    public async Task<BeatFeatures> ExtractAsync(
        WaveFile mix, StemSet stems, string beatsJson, string outputPath, CancellationToken ct = default)
    {
        var inputs = new[] { mix.Path, beatsJson }.Concat(stems.Stems.Values.Select(s => s.Path));
        var cached = File.Exists(outputPath)
            && inputs.All(p => File.GetLastWriteTimeUtc(outputPath) >= File.GetLastWriteTimeUtc(p))
            && (await File.ReadAllTextAsync(outputPath, ct)) is var text
            && text.Contains("\"onsets16\"", StringComparison.Ordinal)
            && text.Contains("\"bass_notes\"", StringComparison.Ordinal)
            && (text.Contains("\"chord_chroma_half\"", StringComparison.Ordinal) || !text.Contains("\"chord_chroma\"", StringComparison.Ordinal));

        if (!cached)
        {
            _log.Info("Extracting beat-synchronous features (chroma, MFCC, stem loudness)…");
            var harmonic = StemSet.HarmonicStemNames
                .Select(n => stems.Stems.GetValueOrDefault(n)).OfType<WaveFile>().Select(w => w.Path).ToList();
            if (harmonic.Count == 0)
                throw new InvalidOperationException("Feature extraction needs a bass or other stem.");

            await PythonEnvironment.RunScriptAsync(
                "features.py",
                [
                    "--mix", mix.Path,
                    "--harmonic", .. harmonic,
                    "--stem", .. stems.Stems.Where(kv => !StemSet.IsDrumPart(kv.Key)).Select(kv => $"{kv.Key}={kv.Value.Path}"),
                    "--beats", beatsJson,
                    .. ChordStemArgs(stems.Stems.ToDictionary(kv => kv.Key, kv => kv.Value.Path)),
                    "--out", outputPath,
                ],
                _log, streamOutput: false, ct);
        }
        else
        {
            _log.Info($"Using cached features: {outputPath}");
        }

        return BeatFeatures.Parse(await File.ReadAllTextAsync(outputPath, ct));
    }

    /// <summary>
    /// Only what chord recognition needs (chroma, chord chroma, stem loudness), from stem
    /// files by name: used to redo the chords of an analysis without separating again.
    /// </summary>
    public async Task<BeatFeatures> ExtractForChordsAsync(
        IReadOnlyDictionary<string, string> stems, string beatsJson, string outputPath, CancellationToken ct = default)
    {
        var harmonic = StemSet.HarmonicStemNames.Where(stems.ContainsKey).Select(n => stems[n]).ToList();
        if (harmonic.Count == 0) throw new InvalidOperationException("No harmonic stems (bass, guitar, piano, other).");
        await PythonEnvironment.RunScriptAsync(
            "features.py",
            [
                "--chords-only",
                "--harmonic", .. harmonic,
                "--stem", .. harmonic.Select(p => $"{Path.GetFileNameWithoutExtension(p)}={p}"),
                "--beats", beatsJson,
                .. ChordStemArgs(stems),
                "--out", outputPath,
            ],
            _log, streamOutput: false, ct);
        return BeatFeatures.Parse(await File.ReadAllTextAsync(outputPath, ct));
    }

    private static IEnumerable<string> ChordStemArgs(IReadOnlyDictionary<string, string> stems)
    {
        var upper = BeatFeatures.UpperStemNames.Where(stems.ContainsKey).Select(n => stems[n]).ToList();
        if (upper.Count > 0) { yield return "--upper"; foreach (var p in upper) yield return p; }
        if (stems.TryGetValue("bass", out var bass)) { yield return "--bass"; yield return bass; }
    }
}
