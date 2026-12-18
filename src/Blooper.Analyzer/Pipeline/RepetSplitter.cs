using System.Globalization;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed record RepetResult(WaveFile Background, WaveFile Foreground);

public sealed class RepetSplitter
{
    public const double DefaultMarginBackground = 2.0;
    public const double DefaultMarginForeground = 10.0;
    public const double DefaultWidthSeconds = 2.0;
    public const double DefaultPower = 2.0;

    private readonly IConsoleLogger _log;
    private readonly string _scriptName;

    public RepetSplitter(IConsoleLogger log)
    {
        _log = log;
        _scriptName = "repet.py";
    }

    public async Task<RepetResult> SplitAsync(
        WaveFile input,
        string outputDir,
        double marginBackground = DefaultMarginBackground,
        double marginForeground = DefaultMarginForeground,
        double widthSeconds = DefaultWidthSeconds,
        double power = DefaultPower,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDir);
        var backgroundPath = Path.Combine(outputDir, "other_background.wav");
        var foregroundPath = Path.Combine(outputDir, "other_foreground.wav");

        _log.Info($"  REPET split (margin bg={marginBackground}, fg={marginForeground}, width={widthSeconds}s) on {Path.GetFileName(input.Path)}…");
        await PythonEnvironment.RunScriptAsync(
            _scriptName,
            [
                input.Path,
                "--background", backgroundPath,
                "--foreground", foregroundPath,
                "--margin-bg", marginBackground.ToString("G", CultureInfo.InvariantCulture),
                "--margin-fg", marginForeground.ToString("G", CultureInfo.InvariantCulture),
                "--width-seconds", widthSeconds.ToString("G", CultureInfo.InvariantCulture),
                "--power", power.ToString("G", CultureInfo.InvariantCulture),
            ],
            _log, streamOutput: false, ct);

        return new RepetResult(
            await WavProbe.ProbeAsync(backgroundPath, ct),
            await WavProbe.ProbeAsync(foregroundPath, ct));
    }
}
