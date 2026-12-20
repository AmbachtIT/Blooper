using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Two-stage separation (scripts/separate.py): a vocal model splits vocals from the
/// instrumental, then an instrument model splits the instrumental into drums / bass /
/// other. Per-stem model choice: RoFormer is far stronger on vocals than Demucs, while
/// htdemucs_ft remains a good drums/bass splitter. Stems are float WAV and sum to the mix.
/// </summary>
public sealed class StemSeparator
{
    /// <summary>BS-RoFormer (viperx), vocals SDR 12.98 dB vs 10.79 for htdemucs_ft.</summary>
    public const string DefaultVocalModel = "model_bs_roformer_ep_317_sdr_12.9755.ckpt";
    public const string DefaultInstrumentModel = "BS-Roformer-SW.ckpt";

    /// <summary>MDX23C DrumSep: kick, snare, toms, hi-hat, ride, crash from the drum stem.</summary>
    public const string DefaultDrumModel = "MDX23C-DrumSep-aufr33-jarredou.ckpt";

    /// <summary>Friendly names for models that are awkward to type.</summary>
    public static readonly IReadOnlyDictionary<string, string> ModelAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bs_roformer"] = DefaultVocalModel,
            ["bs_roformer_sw"] = "BS-Roformer-SW.ckpt",
            ["drumsep"] = DefaultDrumModel,
        };

    public static string ResolveModel(string name) => ModelAliases.TryGetValue(name, out var m) ? m : name;

    internal static readonly string[] RequiredStems = ["vocals", "drums", "bass", "other"];

    /// <summary>Where <see cref="SeparateAsync"/> keeps (and looks for) the stems of these models under <paramref name="outputDir"/>.</summary>
    public static string CacheDir(string outputDir, string vocalModel = DefaultVocalModel, string instrumentModel = DefaultInstrumentModel,
        string? drumModel = DefaultDrumModel)
        => Path.Combine(outputDir, $"{ShortName(ResolveModel(vocalModel))}__{ShortName(ResolveModel(instrumentModel))}"
                                   + (drumModel is null ? "" : $"__{ShortName(ResolveModel(drumModel))}"));

    private readonly IConsoleLogger _log;

    public StemSeparator(IConsoleLogger log)
    {
        _log = log;
    }

    public static string Describe(string vocalModel, string instrumentModel, string? drumModel = null)
        => $"{ShortName(vocalModel)} + {ShortName(instrumentModel)}" + (drumModel is null ? "" : $" + {ShortName(drumModel)}");

    public async Task<StemSet> SeparateAsync(
        WaveFile input,
        string outputDir,
        string vocalModel = DefaultVocalModel,
        string instrumentModel = DefaultInstrumentModel,
        string? drumModel = DefaultDrumModel,
        CancellationToken ct = default)
    {
        vocalModel = ResolveModel(vocalModel);
        instrumentModel = ResolveModel(instrumentModel);
        drumModel = drumModel is null ? null : ResolveModel(drumModel);
        var description = Describe(vocalModel, instrumentModel, drumModel);
        var dirName = $"{ShortName(vocalModel)}__{ShortName(instrumentModel)}" + (drumModel is null ? "" : $"__{ShortName(drumModel)}");
        var stemDir = Path.Combine(outputDir, dirName);

        if (IsCached(input.Path, stemDir, drumModel is not null))
        {
            _log.Info($"Using cached stems: {stemDir}");
            return await BuildStemSetAsync(description, stemDir, fromCache: true, ct);
        }

        Directory.CreateDirectory(stemDir);
        _log.Info($"Separating stems ({description}) from {Path.GetFileName(input.Path)}…");

        List<string> args =
        [
            input.Path, stemDir,
            "--vocal-model", vocalModel,
            "--instrument-model", WithModelExtension(instrumentModel),
            "--model-dir", PythonEnvironment.ModelDir,
        ];
        if (drumModel is not null) args.AddRange(["--drum-model", drumModel]);
        await PythonEnvironment.RunScriptAsync("separate.py", args, _log, streamOutput: false, ct);

        if (!IsCached(input.Path, stemDir, drumModel is not null))
            throw new InvalidOperationException($"Separation finished but stems are missing in {stemDir}.");

        return await BuildStemSetAsync(description, stemDir, fromCache: false, ct);
    }

    // Demucs models are addressed by their YAML in audio-separator ("htdemucs_ft.yaml").
    internal static string WithModelExtension(string model)
        => Path.HasExtension(model) ? model : model + ".yaml";

    // "model_bs_roformer_ep_317_sdr_12.9755.ckpt" -> "bs_roformer_ep_317"; "htdemucs_ft.yaml" -> "htdemucs_ft".
    internal static string ShortName(string model)
    {
        var name = Path.GetFileNameWithoutExtension(WithModelExtension(model));
        if (name.StartsWith("model_", StringComparison.Ordinal)) name = name["model_".Length..];
        var sdr = name.IndexOf("_sdr_", StringComparison.Ordinal);
        return sdr > 0 ? name[..sdr] : name;
    }

    private static bool IsCached(string input, string stemDir, bool withDrumParts)
    {
        if (!Directory.Exists(stemDir)) return false;
        var inputMtime = File.GetLastWriteTimeUtc(input);
        bool Fresh(string path) => File.Exists(path) && File.GetLastWriteTimeUtc(path) >= inputMtime;
        return Fresh(Path.Combine(stemDir, "separation.json"))
            && RequiredStems.All(s => Fresh(Path.Combine(stemDir, s + ".wav")))
            && (!withDrumParts || Directory.EnumerateFiles(stemDir, "drums_*.wav").Any(Fresh));
    }

    private static async Task<StemSet> BuildStemSetAsync(
        string model, string stemDir, bool fromCache, CancellationToken ct)
    {
        var stems = new Dictionary<string, WaveFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var wav in Directory.EnumerateFiles(stemDir, "*.wav").Order(StringComparer.OrdinalIgnoreCase))
            stems[Path.GetFileNameWithoutExtension(wav)] = await WavProbe.ProbeAsync(wav, ct);

        if (stems.Count == 0)
            throw new InvalidOperationException($"No stems found in {stemDir}.");

        double? unassigned = null, drumUnassigned = null;
        var statsPath = Path.Combine(stemDir, "separation.json");
        if (File.Exists(statsPath))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(statsPath, ct));
            if (doc.RootElement.TryGetProperty("unassigned_ratio", out var u)) unassigned = u.GetDouble();
            if (doc.RootElement.TryGetProperty("drum_unassigned_ratio", out var du)) drumUnassigned = du.GetDouble();
        }

        return new StemSet(model, stems, fromCache) { UnassignedRatio = unassigned, DrumUnassignedRatio = drumUnassigned };
    }
}
