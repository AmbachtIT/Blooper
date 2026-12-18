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
    public const string DefaultInstrumentModel = "htdemucs_ft";

    private static readonly string[] RequiredStems = ["vocals", "drums", "bass", "other"];

    private readonly IConsoleLogger _log;

    public StemSeparator(IConsoleLogger log)
    {
        _log = log;
    }

    public static string Describe(string vocalModel, string instrumentModel)
        => $"{ShortName(vocalModel)} + {ShortName(instrumentModel)}";

    public async Task<StemSet> SeparateAsync(
        WaveFile input,
        string outputDir,
        string vocalModel = DefaultVocalModel,
        string instrumentModel = DefaultInstrumentModel,
        CancellationToken ct = default)
    {
        var description = Describe(vocalModel, instrumentModel);
        var stemDir = Path.Combine(outputDir, $"{ShortName(vocalModel)}__{ShortName(instrumentModel)}");

        if (IsCached(input.Path, stemDir))
        {
            _log.Info($"Using cached stems: {stemDir}");
            return await BuildStemSetAsync(description, stemDir, fromCache: true, ct);
        }

        Directory.CreateDirectory(stemDir);
        _log.Info($"Separating stems ({description}) from {Path.GetFileName(input.Path)}…");

        await PythonEnvironment.RunScriptAsync(
            "separate.py",
            [
                input.Path, stemDir,
                "--vocal-model", vocalModel,
                "--instrument-model", WithModelExtension(instrumentModel),
                "--model-dir", PythonEnvironment.ModelDir,
            ],
            _log, streamOutput: false, ct);

        if (!IsCached(input.Path, stemDir))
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

    private static bool IsCached(string input, string stemDir)
    {
        if (!Directory.Exists(stemDir)) return false;
        var inputMtime = File.GetLastWriteTimeUtc(input);
        return RequiredStems.All(s =>
        {
            var path = Path.Combine(stemDir, s + ".wav");
            return File.Exists(path) && File.GetLastWriteTimeUtc(path) >= inputMtime;
        });
    }

    private static async Task<StemSet> BuildStemSetAsync(
        string model, string stemDir, bool fromCache, CancellationToken ct)
    {
        var stems = new Dictionary<string, WaveFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var wav in Directory.EnumerateFiles(stemDir, "*.wav"))
            stems[Path.GetFileNameWithoutExtension(wav)] = await WavProbe.ProbeAsync(wav, ct);

        if (stems.Count == 0)
            throw new InvalidOperationException($"No stems found in {stemDir}.");

        return new StemSet(model, stems, fromCache);
    }
}
