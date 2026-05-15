using System.Globalization;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed class Decoder
{
    public const int CanonicalSampleRate = 44100;
    public const int CanonicalChannels = 2;
    public const string CanonicalSampleFormat = "s16";

    private readonly IConsoleLogger _log;

    public Decoder(IConsoleLogger log)
    {
        _log = log;
        EnvironmentRefresh.RefreshPath();
    }

    public async Task<DecodeResult> DecodeAsync(
        string sourcePath,
        string? outputDir = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Source song not found.", sourcePath);

        var sidecar = outputDir ?? GetDefaultSidecarDir(sourcePath);
        Directory.CreateDirectory(sidecar);
        var outputPath = Path.Combine(sidecar, "decoded.wav");

        if (IsCached(sourcePath, outputPath))
        {
            _log.Info($"Using cached decoded WAV: {outputPath}");
            var cached = await WavProbe.ProbeAsync(outputPath, ct);
            return new DecodeResult(BuildSong(sourcePath, cached), cached, FromCache: true);
        }

        _log.Info($"Decoding {Path.GetFileName(sourcePath)} -> {outputPath}");
        var result = await ProcessRunner.RunAsync(
            "ffmpeg",
            [
                "-y", "-hide_banner", "-nostats", "-loglevel", "error",
                "-i", sourcePath,
                "-ar", CanonicalSampleRate.ToString(CultureInfo.InvariantCulture),
                "-ac", CanonicalChannels.ToString(CultureInfo.InvariantCulture),
                "-sample_fmt", CanonicalSampleFormat,
                outputPath,
            ],
            ct: ct);

        if (!result.Succeeded)
        {
            // Don't leave a half-written file confusing the cache check on the next run.
            TryDelete(outputPath);
            throw new InvalidOperationException(
                $"ffmpeg decode failed (exit {result.ExitCode}):{Environment.NewLine}{result.Stderr}");
        }

        var wave = await WavProbe.ProbeAsync(outputPath, ct);
        return new DecodeResult(BuildSong(sourcePath, wave), wave, FromCache: false);
    }

    public static string GetDefaultSidecarDir(string sourcePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(sourcePath)) ?? ".";
        var name = Path.GetFileName(sourcePath);
        return Path.Combine(dir, $"{name}.blooper");
    }

    private static bool IsCached(string source, string decoded)
    {
        if (!File.Exists(decoded)) return false;
        return File.GetLastWriteTimeUtc(decoded) >= File.GetLastWriteTimeUtc(source);
    }

    private static Song BuildSong(string sourcePath, WaveFile wave)
        => new(sourcePath, wave.Duration, wave.SampleRate, wave.ChannelCount);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed record DecodeResult(Song Source, WaveFile Decoded, bool FromCache);
