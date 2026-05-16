using System.Globalization;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed record HpssResult(WaveFile Harmonic, WaveFile Percussive);

public sealed class HpssSplitter
{
    public const double DefaultMargin = 1.0;

    private readonly IConsoleLogger _log;
    private readonly string _scriptPath;

    public HpssSplitter(IConsoleLogger log)
    {
        _log = log;
        _scriptPath = Path.Combine(AppContext.BaseDirectory, "scripts", "hpss.py");
        EnvironmentRefresh.RefreshPath();
    }

    public async Task<HpssResult> SplitAsync(
        WaveFile input,
        string outputDir,
        double marginHarmonic = DefaultMargin,
        double marginPercussive = DefaultMargin,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDir);
        var harmonicPath = Path.Combine(outputDir, "other_harmonic.wav");
        var percussivePath = Path.Combine(outputDir, "other_percussive.wav");

        if (!File.Exists(_scriptPath))
            throw new InvalidOperationException($"HPSS script not found at {_scriptPath}.");

        _log.Info($"  HPSS split (margin h={marginHarmonic}, p={marginPercussive}) on {Path.GetFileName(input.Path)}…");
        var result = await ProcessRunner.RunAsync(
            "python",
            [
                _scriptPath, input.Path,
                "--harmonic", harmonicPath,
                "--percussive", percussivePath,
                "--margin-h", marginHarmonic.ToString("G", CultureInfo.InvariantCulture),
                "--margin-p", marginPercussive.ToString("G", CultureInfo.InvariantCulture),
            ],
            _log, streamOutput: false, ct);

        if (!result.Succeeded)
            throw new InvalidOperationException(
                $"HPSS script failed (exit {result.ExitCode}):{Environment.NewLine}{result.Stderr}");

        return new HpssResult(
            await WavProbe.ProbeAsync(harmonicPath, ct),
            await WavProbe.ProbeAsync(percussivePath, ct));
    }
}
