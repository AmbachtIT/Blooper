using System.Globalization;
using Blooper.Analyzer.Pipeline;
using Blooper.Core;
using Blooper.Tools;

var log = new ConsoleLogger();
var command = args.Length == 0 ? "help" : args[0].ToLowerInvariant();

return command switch
{
    "bootstrap" => await RunBootstrapAsync(log),
    "analyze" => await RunAnalyzeAsync(args, log),
    "help" or "-h" or "--help" => PrintHelp(),
    _ => Unknown(command),
};

static async Task<int> RunBootstrapAsync(IConsoleLogger log)
{
    log.Info("Checking required tools…");
    var bootstrap = new ToolBootstrap(log);
    var reports = await bootstrap.EnsureAllAsync();
    PrintReports(reports, log);
    return reports.All(r => r.Ok) ? 0 : 1;
}

static async Task<int> RunAnalyzeAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2)
    {
        log.Error("Usage: blooper analyze <song-path> [--model <name>] [--hpss-margin <value>]");
        return 2;
    }

    var path = args[1];
    if (!File.Exists(path))
    {
        log.Error($"File not found: {path}");
        return 2;
    }

    var model = StemSeparator.DefaultModel;
    var hpssMargin = HpssSplitter.DefaultMargin;
    var repetMarginBg = RepetSplitter.DefaultMarginBackground;
    var repetMarginFg = RepetSplitter.DefaultMarginForeground;
    for (var i = 2; i < args.Length; i++)
    {
        if ((args[i] == "--model" || args[i] == "-m") && i + 1 < args.Length)
        {
            model = args[++i];
        }
        else if (args[i] == "--hpss-margin" && i + 1 < args.Length)
        {
            if (!TryParsePositive(args[++i], out hpssMargin))
            {
                log.Error($"Invalid --hpss-margin value: {args[i]} (expected a positive number).");
                return 2;
            }
        }
        else if (args[i] == "--repet-margin-bg" && i + 1 < args.Length)
        {
            if (!TryParsePositive(args[++i], out repetMarginBg))
            {
                log.Error($"Invalid --repet-margin-bg value: {args[i]} (expected a positive number).");
                return 2;
            }
        }
        else if (args[i] == "--repet-margin-fg" && i + 1 < args.Length)
        {
            if (!TryParsePositive(args[++i], out repetMarginFg))
            {
                log.Error($"Invalid --repet-margin-fg value: {args[i]} (expected a positive number).");
                return 2;
            }
        }
        else
        {
            log.Error($"Unknown or incomplete option: {args[i]}");
            return 2;
        }
    }

    static bool TryParsePositive(string s, out double value)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value > 0;

    log.Info("Checking required tools…");
    var bootstrap = new ToolBootstrap(log);
    var reports = await bootstrap.EnsureAllAsync();
    PrintReports(reports, log);
    if (reports.Any(r => !r.Ok))
    {
        log.Error("One or more required tools are missing. Aborting.");
        return 1;
    }

    log.Info($"Analyzing: {path} (model: {model}, hpss-margin: {hpssMargin.ToString("G", CultureInfo.InvariantCulture)}, repet-margin: bg={repetMarginBg.ToString("G", CultureInfo.InvariantCulture)}/fg={repetMarginFg.ToString("G", CultureInfo.InvariantCulture)})");
    var sidecar = Decoder.GetDefaultSidecarDir(path);

    var decoder = new Decoder(log);
    var decoded = await decoder.DecodeAsync(path, sidecar);
    var decodeLabel = decoded.FromCache ? "cached" : "decoded";
    log.Info($"  {decodeLabel}: {decoded.Decoded.Path}");
    log.Info($"  duration: {decoded.Decoded.Duration:c}");
    log.Info($"  sample rate: {decoded.Decoded.SampleRate} Hz, channels: {decoded.Decoded.ChannelCount}");

    var separator = new StemSeparator(log);
    var stemsDir = Path.Combine(sidecar, "stems-full");
    var stems = await separator.SeparateAsync(decoded.Decoded, stemsDir, model);
    var stemLabel = stems.FromCache ? "cached" : "separated";
    log.Info($"  {stemLabel} ({stems.Model}): {string.Join(", ", stems.Stems.Keys.OrderBy(k => k))}");

    var scaleDetector = new ScaleDetector(log);
    log.Info("Detecting scale (song)…");
    var songScales = await scaleDetector.AnalyzeAsync(SongHarmonicStems(stems));
    log.Info($"  song scale: {FormatScales(songScales)}");

    var detector = new MeasureDetector(log);
    var grid = await detector.DetectAsync(stems.Drums);
    log.Info($"  BPM: {grid.Bpm:F2}, beats: {grid.BeatTimes.Count}, measures ({grid.BeatsPerMeasure}/beat): {grid.Measures.Count}");

    var fingerprinter = new MeasureFingerprinter(log);
    var fingerprints = await fingerprinter.FingerprintAsync(decoded.Decoded, grid.Measures);

    var segmenter = new ChapterSegmenter(log);
    var chapters = segmenter.Segment(grid.Measures, fingerprints);
    log.Info($"  chapters: {chapters.Count}");
    foreach (var ch in chapters)
        log.Info($"    [{ch.Index}] {ch.Start:c} - {ch.End:c} ({ch.Measures.Count} measures @ {ch.Bpm:F2} BPM)");

    var perChapter = new PerChapterSeparator(log);
    var chaptersWithTracks = await perChapter.SeparateAsync(
        decoded.Decoded, chapters, sidecar, model, hpssMargin, repetMarginBg, repetMarginFg);
    foreach (var ch in chaptersWithTracks)
        log.Info($"    [{ch.Index}] tracks: {string.Join(", ", ch.Tracks.Select(t => t.Stem))}");

    log.Info("Detecting scales (per chapter)…");
    var chaptersWithScales = new List<Chapter>(chaptersWithTracks.Count);
    foreach (var ch in chaptersWithTracks)
    {
        var scales = await scaleDetector.AnalyzeAsync(ChapterHarmonicStems(ch));
        log.Info($"    [{ch.Index}] {FormatScales(scales)}");
        chaptersWithScales.Add(ch with { Scales = scales });
    }

    var manifest = new AnalysisManifest(
        Source: decoded.Source,
        AnalyzedAt: DateTimeOffset.UtcNow,
        AnalyzerVersion: AnalysisManifest.CurrentVersion,
        Chapters: chaptersWithScales)
    {
        Scales = songScales,
    };
    var manifestPath = Path.Combine(sidecar, "manifest.json");
    await new ManifestWriter(log).WriteAsync(manifest, manifestPath);
    return 0;
}

static int PrintHelp()
{
    Console.WriteLine("""
        blooper - analyze a song into chapters and tracks

        Usage:
          blooper bootstrap                       Check / install required tools (ffmpeg, python, demucs, librosa)
          blooper analyze <path> [options]        Analyze an MP3 or WAV.
            --model <name>                          Demucs model (default: htdemucs_ft). htdemucs_6s adds piano + guitar.
            --hpss-margin <value>                   HPSS margin for the other_harmonic / other_percussive split
                                                    (default: 1.0 = librosa soft mask; higher = more aggressive).
            --repet-margin-bg <value>               REPET background-mask margin for other_background (default: 2.0).
            --repet-margin-fg <value>               REPET foreground-mask margin for other_foreground (default: 10.0).
                                                    Higher margins = stricter separation but more residual loss.
          blooper help                            Show this help
        """);
    return 0;
}

static int Unknown(string command)
{
    Console.Error.WriteLine($"Unknown command: {command}");
    PrintHelp();
    return 2;
}

static string FormatScales(IReadOnlyList<ScaleCandidate> scales)
{
    if (scales.Count == 0) return "(no candidates)";
    return string.Join(", ", scales.Select(c =>
        $"{c.Scale} ({c.Fitness.ToString("F2", CultureInfo.InvariantCulture)})"));
}

static IReadOnlyList<WaveFile> SongHarmonicStems(StemSet stems)
{
    var result = new List<WaveFile>();
    if (stems.Bass is { } b) result.Add(b);
    if (stems.Other is { } o) result.Add(o);
    if (stems.Vocals is { } v) result.Add(v);
    if (result.Count == 0)
        throw new InvalidOperationException(
            $"No harmonic stems (bass/other/vocals) from model '{stems.Model}'.");
    return result;
}

static IReadOnlyList<WaveFile> ChapterHarmonicStems(Chapter chapter)
{
    var result = chapter.Tracks
        .Where(t => t.Stem is "bass" or "other" or "vocals")
        .Select(t => t.Wave)
        .ToList();
    if (result.Count == 0)
        throw new InvalidOperationException(
            $"Chapter {chapter.Index} has no harmonic stems (bass/other/vocals).");
    return result;
}

static void PrintReports(IReadOnlyList<ToolReport> reports, IConsoleLogger log)
{
    foreach (var r in reports)
    {
        var prefix = r.State switch
        {
            ToolState.AlreadyInstalled => "ok ",
            ToolState.Installed => "new",
            ToolState.Missing => "!! ",
            _ => "?  ",
        };
        var version = r.Version is null ? "" : $" ({r.Version})";
        var line = $"  [{prefix}] {r.Name}{version}: {r.Message}";
        if (r.Ok) log.Info(line);
        else log.Error(line);
    }
}
