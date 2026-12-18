using System.Globalization;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Cuts the full-song stems at chapter boundaries and runs the `other` sub-splits
/// (HPSS, REPET) per chapter.
/// </summary>
/// <remarks>
/// Separation runs once on the whole song rather than again per chapter: the models
/// only look at ~8-second windows, so a chapter-sized input gives them no extra
/// context, while re-running doubles the cost and adds artifacts at chapter edges.
/// </remarks>
public sealed class ChapterStemSlicer
{
    private const double DurationToleranceSeconds = 0.05;

    private readonly IConsoleLogger _log;
    private readonly HpssSplitter _hpss;
    private readonly RepetSplitter _repet;

    public ChapterStemSlicer(IConsoleLogger log)
    {
        _log = log;
        _hpss = new HpssSplitter(log);
        _repet = new RepetSplitter(log);
        EnvironmentRefresh.RefreshPath();
    }

    public async Task<IReadOnlyList<Chapter>> SliceAsync(
        WaveFile decoded,
        StemSet stems,
        IReadOnlyList<Chapter> chapters,
        string sidecarDir,
        double hpssMargin = HpssSplitter.DefaultMargin,
        double repetMarginBackground = RepetSplitter.DefaultMarginBackground,
        double repetMarginForeground = RepetSplitter.DefaultMarginForeground,
        CancellationToken ct = default)
    {
        var result = new List<Chapter>(chapters.Count);
        foreach (var chapter in chapters)
        {
            _log.Info($"Chapter {chapter.Index} ({chapter.Label}): {chapter.Start:c} - {chapter.End:c}");
            var chapterDir = Path.Combine(sidecarDir, "chapters", chapter.Index.ToString(CultureInfo.InvariantCulture));
            var stemsDir = Path.Combine(chapterDir, "stems");
            Directory.CreateDirectory(stemsDir);

            await SliceFileAsync(decoded, chapter, Path.Combine(chapterDir, "chapter.wav"), floatOutput: false, ct);

            var tracks = new List<Track>();
            WaveFile? other = null;
            foreach (var (name, stem) in stems.Stems.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                var slice = await SliceFileAsync(stem, chapter, Path.Combine(stemsDir, name + ".wav"), floatOutput: true, ct);
                tracks.Add(new Track(name, slice));
                if (name.Equals("other", StringComparison.OrdinalIgnoreCase)) other = slice;
            }

            if (other is not null)
            {
                var hpss = await _hpss.SplitAsync(other, Path.Combine(stemsDir, "hpss"), hpssMargin, hpssMargin, ct);
                tracks.Add(new Track("other_harmonic", hpss.Harmonic));
                tracks.Add(new Track("other_percussive", hpss.Percussive));

                var repet = await _repet.SplitAsync(
                    other, Path.Combine(stemsDir, "repet"), repetMarginBackground, repetMarginForeground, ct: ct);
                tracks.Add(new Track("other_background", repet.Background));
                tracks.Add(new Track("other_foreground", repet.Foreground));
            }

            result.Add(chapter with { Tracks = tracks });
        }
        return result;
    }

    private async Task<WaveFile> SliceFileAsync(
        WaveFile source, Chapter chapter, string slicePath, bool floatOutput, CancellationToken ct)
    {
        var expectedDuration = chapter.End - chapter.Start;
        if (IsSliceCached(source.Path, slicePath, expectedDuration))
            return await WavProbe.ProbeAsync(slicePath, ct);

        var ffmpegArgs = new List<string>
        {
            "-y", "-hide_banner", "-nostats", "-loglevel", "error",
            // -ss before -i is sample-accurate on uncompressed PCM input.
            "-ss", chapter.Start.TotalSeconds.ToString("F6", CultureInfo.InvariantCulture),
            "-i", source.Path,
            "-t", expectedDuration.TotalSeconds.ToString("F6", CultureInfo.InvariantCulture),
            "-ar", Decoder.CanonicalSampleRate.ToString(CultureInfo.InvariantCulture),
            "-ac", Decoder.CanonicalChannels.ToString(CultureInfo.InvariantCulture),
        };
        // Stems are float so they keep summing to the mix (no clipping, no requantization).
        ffmpegArgs.AddRange(floatOutput ? ["-c:a", "pcm_f32le"] : ["-sample_fmt", Decoder.CanonicalSampleFormat]);
        ffmpegArgs.Add(slicePath);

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
