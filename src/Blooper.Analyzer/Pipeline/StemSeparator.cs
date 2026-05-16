using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed class StemSeparator
{
    public const string DefaultModel = "htdemucs_ft";

    private readonly IConsoleLogger _log;

    public StemSeparator(IConsoleLogger log)
    {
        _log = log;
        EnvironmentRefresh.RefreshPath();
    }

    public async Task<StemSet> SeparateAsync(
        WaveFile input,
        string outputDir,
        string model = DefaultModel,
        CancellationToken ct = default)
    {
        var basename = Path.GetFileNameWithoutExtension(input.Path);
        var stemDir = Path.Combine(outputDir, model, basename);

        if (IsCached(input.Path, stemDir))
        {
            _log.Info($"Using cached stems: {stemDir}");
            return await BuildStemSetAsync(model, stemDir, fromCache: true, ct);
        }

        Directory.CreateDirectory(outputDir);
        _log.Info($"Running demucs ({model}) on {Path.GetFileName(input.Path)}…");

        // --mp3 saves through lameenc; bypasses torchaudio.save which (in 2.10+) hard-requires
        // torchcodec, and torchcodec only supports FFmpeg <= 7 while winget ships FFmpeg 8.
        var result = await ProcessRunner.RunAsync(
            "python",
            ["-m", "demucs", "-n", model, "--mp3", "--mp3-bitrate", "320",
             "-o", outputDir, input.Path],
            _log, streamOutput: true, ct);

        if (!result.Succeeded)
            throw new InvalidOperationException(
                $"demucs failed (exit {result.ExitCode}):{Environment.NewLine}{result.Stderr}");

        if (!Directory.Exists(stemDir))
            throw new InvalidOperationException(
                $"demucs completed but expected output dir not found: {stemDir}");

        return await BuildStemSetAsync(model, stemDir, fromCache: false, ct);
    }

    private static bool IsCached(string input, string stemDir)
    {
        if (!Directory.Exists(stemDir)) return false;
        var stems = EnumerateStemFiles(stemDir).ToList();
        if (stems.Count == 0) return false;
        var inputMtime = File.GetLastWriteTimeUtc(input);
        return stems.All(w => File.GetLastWriteTimeUtc(w) >= inputMtime);
    }

    private static IEnumerable<string> EnumerateStemFiles(string stemDir)
    {
        var extensions = new[] { "*.mp3", "*.wav", "*.flac" };
        return extensions.SelectMany(ext => Directory.EnumerateFiles(stemDir, ext));
    }

    private static async Task<StemSet> BuildStemSetAsync(
        string model, string stemDir, bool fromCache, CancellationToken ct)
    {
        var stems = new Dictionary<string, WaveFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var wav in EnumerateStemFiles(stemDir))
        {
            var name = Path.GetFileNameWithoutExtension(wav);
            stems[name] = await WavProbe.ProbeAsync(wav, ct);
        }

        if (stems.Count == 0)
            throw new InvalidOperationException($"No stems found in {stemDir}.");

        return new StemSet(model, stems, fromCache);
    }
}
