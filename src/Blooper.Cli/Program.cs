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
    "lyrics" => await RunLyricsAsync(args, log),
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
        log.Error("Usage: blooper analyze <song-path> [options] (see `blooper help`)");
        return 2;
    }

    var path = args[1];
    if (!File.Exists(path))
    {
        log.Error($"File not found: {path}");
        return 2;
    }

    var vocalModel = StemSeparator.DefaultVocalModel;
    var instrumentModel = StemSeparator.DefaultInstrumentModel;
    var hpssMargin = HpssSplitter.DefaultMargin;
    var repetMarginBg = RepetSplitter.DefaultMarginBackground;
    var repetMarginFg = RepetSplitter.DefaultMarginForeground;
    string? lyricsPath = null;
    for (var i = 2; i < args.Length; i++)
    {
        if (args[i] == "--lyrics" && i + 1 < args.Length)
        {
            lyricsPath = args[++i];
            if (!File.Exists(lyricsPath))
            {
                log.Error($"Lyrics file not found: {lyricsPath}");
                return 2;
            }
            continue;
        }

        if ((args[i] == "--model" || args[i] == "-m") && i + 1 < args.Length)
        {
            instrumentModel = args[++i];
        }
        else if (args[i] == "--vocal-model" && i + 1 < args.Length)
        {
            vocalModel = args[++i];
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

    var stemModel = StemSeparator.Describe(vocalModel, instrumentModel);
    log.Info($"Analyzing: {path} (stems: {stemModel})");
    var sidecar = Decoder.GetDefaultSidecarDir(path);

    var decoded = await new Decoder(log).DecodeAsync(path, sidecar);
    log.Info($"  {(decoded.FromCache ? "cached" : "decoded")}: {decoded.Decoded.Path}");
    log.Info($"  duration: {decoded.Decoded.Duration:c}, {decoded.Decoded.SampleRate} Hz, {decoded.Decoded.ChannelCount} ch");

    var grid = await new MeasureDetector(log).DetectAsync(decoded.Decoded, sidecar);

    var stems = await new StemSeparator(log).SeparateAsync(
        decoded.Decoded, Path.Combine(sidecar, "stems-full"), vocalModel, instrumentModel);
    log.Info($"  {(stems.FromCache ? "cached" : "separated")} ({stems.Model}): {string.Join(", ", stems.Stems.Keys.Order())}");

    var features = await new FeatureExtractor(log).ExtractAsync(
        decoded.Decoded, stems, MeasureDetector.BeatsJsonPath(sidecar), Path.Combine(sidecar, "features.json"));
    var tuningCents = features.TuningSemitones * 100;

    var songScales = ScaleDetector.Analyze(features);
    log.Info($"  song scale: {FormatScales(songScales)} (tuning {tuningCents:+0;-0} cents)");

    var chords = ChordDetector.Detect(features);
    log.Info($"  chords: {chords.Count(c => c.Label != ChordDetector.NoChord)} chord spans");

    var fingerprints = MeasureFingerprinter.Fingerprint(features, grid.Measures);
    var chapters = new ChapterSegmenter(log).Segment(grid.Measures, fingerprints);
    log.Info($"  chapters: {chapters.Count}");

    var annotated = chapters.Select(ch => ch with
    {
        Scales = ScaleDetector.Analyze(features, ch.Measures.SelectMany(m => MeasureFingerprinter.BeatIndices(features, m))),
        Chords = ChordDetector.Clip(chords, ch.Start, ch.End),
    }).ToList();
    foreach (var ch in annotated)
        log.Info($"    [{ch.Index}] {ch.Label} {ch.Start:mm\\:ss\\.f}-{ch.End:mm\\:ss\\.f} {ch.Measures.Count,3} measures " +
                 $"@ {ch.Bpm:F1} BPM, {FormatScales(ch.Scales.Take(1).ToList())}; {FormatChords(ch)}");

    var withTracks = await new ChapterStemSlicer(log).SliceAsync(
        decoded.Decoded, stems, annotated, sidecar, hpssMargin, repetMarginBg, repetMarginFg);

    var manifest = new AnalysisManifest(
        Source: decoded.Source,
        AnalyzedAt: DateTimeOffset.UtcNow,
        AnalyzerVersion: AnalysisManifest.CurrentVersion,
        Chapters: withTracks)
    {
        Scales = songScales,
        TuningCents = tuningCents,
        StemModel = stems.Model,
    };
    manifest = WithLyrics(manifest, await LoadLyricsAsync(lyricsPath ?? LyricsReader.FindNextTo(path), log));
    var manifestPath = Path.Combine(sidecar, "manifest.json");
    await new ManifestWriter(log).WriteAsync(manifest, manifestPath);
    return 0;
}

static async Task<int> RunLyricsAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2 || args.Length > 3)
    {
        log.Error("Usage: blooper lyrics <song-path> [<lyrics-file>]");
        return 2;
    }

    var songPath = args[1];
    var manifestPath = Path.Combine(Decoder.GetDefaultSidecarDir(songPath), "manifest.json");
    if (!File.Exists(manifestPath))
    {
        log.Error($"No analysis found at {manifestPath}. Run `blooper analyze {songPath}` first.");
        return 2;
    }

    var lyricsPath = args.Length == 3 ? args[2] : LyricsReader.FindNextTo(songPath);
    if (lyricsPath is null || !File.Exists(lyricsPath))
    {
        log.Error(lyricsPath is null
            ? $"No lyrics file given and none found next to the song ({string.Join(" / ", LyricsReader.Extensions)})."
            : $"Lyrics file not found: {lyricsPath}");
        return 2;
    }

    var manifest = await ManifestWriter.ReadAsync(manifestPath);
    manifest = WithLyrics(manifest, await LoadLyricsAsync(lyricsPath, log));
    await new ManifestWriter(log).WriteAsync(manifest, manifestPath);
    return 0;
}

static async Task<Lyrics?> LoadLyricsAsync(string? path, IConsoleLogger log)
{
    if (path is null) return null;
    var (lyrics, warnings) = await LyricsReader.ReadAsync(path);
    foreach (var w in warnings) log.Warn($"  lyrics: {w}");
    var words = lyrics.Lines.Sum(l => l.Words.Count);
    log.Info($"  lyrics: {lyrics.Lines.Count} lines from {Path.GetFileName(path)}" +
             (lyrics.IsTimed ? $", timed{(words > 0 ? $" (incl. {words} timed words)" : "")}" : ", untimed"));
    return lyrics;
}

static AnalysisManifest WithLyrics(AnalysisManifest manifest, Lyrics? lyrics)
{
    var chapters = manifest.Chapters.Select((ch, i) => ch with
    {
        Lyrics = LyricsReader.ForChapter(lyrics, ch, isFirst: i == 0, isLast: i == manifest.Chapters.Count - 1),
    }).ToList();
    return manifest with { Lyrics = lyrics, Chapters = chapters };
}

static int PrintHelp()
{
    Console.WriteLine("""
        blooper - analyze a song into chapters and tracks

        Usage:
          blooper bootstrap                       Check / install required tools (ffmpeg, Python env with
                                                  torch, beat_this, audio-separator, librosa)
          blooper analyze <path> [options]        Analyze an MP3 or WAV.
            --vocal-model <name>                    Vocal separation model (default: BS-RoFormer,
                                                    model_bs_roformer_ep_317_sdr_12.9755.ckpt).
            --model <name>                          Instrument model for drums/bass/other (default: htdemucs_ft).
                                                    htdemucs_6s adds piano + guitar.
            --hpss-margin <value>                   HPSS margin for the other_harmonic / other_percussive split
                                                    (default: 1.0 = librosa soft mask; higher = more aggressive).
            --repet-margin-bg <value>               REPET background-mask margin for other_background (default: 2.0).
            --repet-margin-fg <value>               REPET foreground-mask margin for other_foreground (default: 10.0).
                                                    Higher margins = stricter separation but more residual loss.
            --lyrics <file>                         Lyrics file: .lrc (timed, optionally per word) or .txt (untimed).
                                                    Default: <song>.lrc or <song>.txt next to the song, if present.
          blooper lyrics <path> [<file>]          Add or replace lyrics in an existing analysis (no re-analysis).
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

static string FormatChords(Chapter chapter)
{
    // First chord of each measure, e.g. "C | F | G | C | ...", capped for the log.
    var perMeasure = chapter.Measures.Select(m =>
        chapter.Chords.LastOrDefault(c => c.Start <= m.Start + TimeSpan.FromMilliseconds(50))?.Label ?? "?");
    var shown = perMeasure.Take(8).ToList();
    return string.Join(" | ", shown) + (chapter.Measures.Count > shown.Count ? " | …" : "");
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
