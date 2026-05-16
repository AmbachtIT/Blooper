using System.Globalization;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed class PerChapterSeparator
{
    private const double DurationToleranceSeconds = 0.05;

    private readonly IConsoleLogger _log;
    private readonly StemSeparator _stems;
    private readonly HpssSplitter _hpss;
    private readonly RepetSplitter _repet;

    public PerChapterSeparator(IConsoleLogger log)
    {
        _log = log;
        _stems = new StemSeparator(log);
        _hpss = new HpssSplitter(log);
        _repet = new RepetSplitter(log);
        EnvironmentRefresh.RefreshPath();
    }

    public async Task<IReadOnlyList<Chapter>> SeparateAsync(
        WaveFile decoded,
        IReadOnlyList<Chapter> chapters,
        string sidecarDir,
        string model = StemSeparator.DefaultModel,
        double hpssMargin = HpssSplitter.DefaultMargin,
        double repetMarginBackground = RepetSplitter.DefaultMarginBackground,
        double repetMarginForeground = RepetSplitter.DefaultMarginForeground,
        CancellationToken ct = default)
    {
        var result = new List<Chapter>(chapters.Count);
        foreach (var chapter in chapters)
        {
            _log.Info($"Chapter {chapter.Index}: {chapter.Start:c} - {chapter.End:c}");
            var chapterDir = Path.Combine(sidecarDir, "chapters", chapter.Index.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(chapterDir);

            var sliceWav = await SliceChapterAsync(decoded, chapter, chapterDir, ct);
            var stemsDir = Path.Combine(chapterDir, "stems");
            var stemSet = await _stems.SeparateAsync(sliceWav, stemsDir, model, ct);

            var tracks = stemSet.Stems
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new Track(kv.Key, kv.Value))
                .ToList();

            if (stemSet.Other is { } otherStem)
            {
                var hpssDir = Path.Combine(stemsDir, "hpss");
                var hpss = await _hpss.SplitAsync(otherStem, hpssDir, hpssMargin, hpssMargin, ct);
                tracks.Add(new Track("other_harmonic", hpss.Harmonic));
                tracks.Add(new Track("other_percussive", hpss.Percussive));

                var repetDir = Path.Combine(stemsDir, "repet");
                var repet = await _repet.SplitAsync(
                    otherStem, repetDir,
                    repetMarginBackground, repetMarginForeground,
                    ct: ct);
                tracks.Add(new Track("other_background", repet.Background));
                tracks.Add(new Track("other_foreground", repet.Foreground));
            }

            result.Add(chapter with { Tracks = tracks });
        }
        return result;
    }

    private async Task<WaveFile> SliceChapterAsync(
        WaveFile source, Chapter chapter, string chapterDir, CancellationToken ct)
    {
        var slicePath = Path.Combine(chapterDir, "chapter.wav");
        var expectedDuration = chapter.End - chapter.Start;

        if (IsSliceCached(source.Path, slicePath, expectedDuration))
        {
            _log.Info($"  using cached slice: {slicePath}");
            return await WavProbe.ProbeAsync(slicePath, ct);
        }

        _log.Info($"  slicing {expectedDuration:c} from {source.Path}");
        var ffmpegArgs = new List<string>
        {
            "-y", "-hide_banner", "-nostats", "-loglevel", "error",
            // -ss before -i is sample-accurate on uncompressed PCM input.
            "-ss", chapter.Start.TotalSeconds.ToString("F6", CultureInfo.InvariantCulture),
            "-i", source.Path,
            "-t", expectedDuration.TotalSeconds.ToString("F6", CultureInfo.InvariantCulture),
            "-ar", Decoder.CanonicalSampleRate.ToString(CultureInfo.InvariantCulture),
            "-ac", Decoder.CanonicalChannels.ToString(CultureInfo.InvariantCulture),
            "-sample_fmt", Decoder.CanonicalSampleFormat,
            slicePath,
        };

        var result = await ProcessRunner.RunAsync("ffmpeg", ffmpegArgs, ct: ct);
        if (!result.Succeeded)
        {
            TryDelete(slicePath);
            throw new InvalidOperationException(
                $"ffmpeg slice failed (exit {result.ExitCode}):{Environment.NewLine}{result.Stderr}");
        }

        return await WavProbe.ProbeAsync(slicePath, ct);
    }

    private static bool IsSliceCached(string sourcePath, string slicePath, TimeSpan expectedDuration)
    {
        if (!File.Exists(slicePath)) return false;
        if (File.GetLastWriteTimeUtc(slicePath) < File.GetLastWriteTimeUtc(sourcePath)) return false;
        try
        {
            var probe = WavProbe.ProbeAsync(slicePath, CancellationToken.None).GetAwaiter().GetResult();
            return Math.Abs((probe.Duration - expectedDuration).TotalSeconds) <= DurationToleranceSeconds;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
