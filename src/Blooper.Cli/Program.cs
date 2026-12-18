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
    string? drumModel = StemSeparator.DefaultDrumModel;
    var silenceDb = ChapterStemSlicer.DefaultSilenceDb;
    var hpssMargin = HpssSplitter.DefaultMargin;
    var repetMarginBg = RepetSplitter.DefaultMarginBackground;
    var repetMarginFg = RepetSplitter.DefaultMarginForeground;
    var lyricsOptions = new LyricsOptions();
    for (var i = 2; i < args.Length; i++)
    {
        switch (TryParseLyricsOption(args, ref i, ref lyricsOptions, log))
        {
            case true: continue;
            case null: return 2;
        }

        if ((args[i] == "--model" || args[i] == "-m") && i + 1 < args.Length)
        {
            instrumentModel = args[++i];
        }
        else if (args[i] == "--vocal-model" && i + 1 < args.Length)
        {
            vocalModel = args[++i];
        }
        else if (args[i] == "--drum-model" && i + 1 < args.Length)
        {
            var name = args[++i];
            drumModel = name.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : name;
        }
        else if (args[i] == "--silence-db" && i + 1 < args.Length)
        {
            if (!TryParsePositive(args[++i], out silenceDb))
            {
                log.Error("--silence-db must be a positive number.");
                return 2;
            }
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
        decoded.Decoded, Path.Combine(sidecar, "stems-full"), vocalModel, instrumentModel, drumModel);
    log.Info($"  {(stems.FromCache ? "cached" : "separated")} ({stems.Model}): {string.Join(", ", stems.Stems.Keys.Order())}");

    var features = await new FeatureExtractor(log).ExtractAsync(
        decoded.Decoded, stems, MeasureDetector.BeatsJsonPath(sidecar), Path.Combine(sidecar, "features.json"));
    var tuningCents = features.TuningSemitones * 100;

    var songScales = ScaleDetector.Analyze(features);
    log.Info($"  song scale: {FormatScales(songScales)} (tuning {tuningCents:+0;-0} cents)");

    var chordAnalysis = ChordDetector.Analyze(features);
    var chords = chordAnalysis.Spans;
    log.Info($"  chords: {chords.Count(c => c.Label != ChordDetector.NoChord)} chord spans");

    var fingerprints = MeasureFingerprinter.Fingerprint(features, grid.Measures);
    var segmenter = new ChapterSegmenter(log);
    var chapters = segmenter.Segment(grid.Measures, fingerprints);
    log.Info($"  chapters: {chapters.Count}");

    var annotated = chapters.Select(ch => ch with
    {
        Scales = ScaleDetector.Analyze(features, ch.Measures.SelectMany(m => MeasureFingerprinter.BeatIndices(features, m))),
        Chords = ChordDetector.Clip(chords, ch.Start, ch.End),
    }).ToList();
    foreach (var ch in annotated)
        log.Info($"    [{ch.Index}] {ch.Label} {ch.Start:mm\\:ss\\.f}-{ch.End:mm\\:ss\\.f} {ch.Measures.Count,3} measures " +
                 $"@ {ch.Bpm:F1} BPM, {FormatScales(ch.Scales.Take(1).ToList())}; {FormatChords(ch)}");

    var sliced = await new ChapterStemSlicer(log).SliceAsync(
        decoded.Decoded, stems, annotated, sidecar, hpssMargin, repetMarginBg, repetMarginFg, silenceDb);
    // Rhythmic complexity counts only the stems that actually play in the chapter.
    var withTracks = sliced.Select(ch => ch with
    {
        Complexity = SongAssessor.AssessSection(
            features, chordAnalysis, songScales.FirstOrDefault(),
            ch.Measures.SelectMany(m => MeasureFingerprinter.BeatIndices(features, m)).ToList(),
            grid.BeatsPerMeasure, ch.Bpm, ch.Tracks.Select(t => t.Stem).ToHashSet()),
    }).ToList();
    var (songStems, silentSongStems) = StemTracks(decoded.Decoded, stems, silenceDb);
    if (silentSongStems.Count > 0) log.Info($"  silent in the whole song, no track: {string.Join(", ", silentSongStems)}");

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
    var lyrics = await ResolveLyricsAsync(
        lyricsOptions with { FilePath = lyricsOptions.FilePath ?? LyricsReader.FindNextTo(path) },
        stems.Vocals, sidecar, log);
    manifest = WithLyrics(manifest with
    {
        Stems = songStems,
        SilentStems = silentSongStems,
        Complexity = SongAssessor.AssessSong(features, chordAnalysis, songScales.FirstOrDefault(), grid, withTracks, null,
            songStems.Select(t => t.Stem).ToHashSet()),
        Confidence = SongAssessor.AssessConfidence(grid, stems, songScales, chordAnalysis, segmenter.LastDiagnostics, null),
    }, lyrics);
    LogAssessment(manifest, log);
    var manifestPath = Path.Combine(sidecar, "manifest.json");
    await new ManifestWriter(log).WriteAsync(manifest, manifestPath);
    return 0;
}

static async Task<int> RunLyricsAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2)
    {
        log.Error("Usage: blooper lyrics <song-path> [<lyrics-file>] [--no-auto-lyrics] [--lyrics-model <m>] [--lyrics-language <code>]");
        return 2;
    }

    var songPath = args[1];
    var sidecar = Decoder.GetDefaultSidecarDir(songPath);
    var manifestPath = Path.Combine(sidecar, "manifest.json");
    if (!File.Exists(manifestPath))
    {
        log.Error($"No analysis found at {manifestPath}. Run `blooper analyze {songPath}` first.");
        return 2;
    }

    var options = new LyricsOptions();
    for (var i = 2; i < args.Length; i++)
    {
        switch (TryParseLyricsOption(args, ref i, ref options, log))
        {
            case true: continue;
            case null: return 2;
        }
        if (options.FilePath is null && !args[i].StartsWith("--", StringComparison.Ordinal) && File.Exists(args[i]))
        {
            options = options with { FilePath = args[i] };
            continue;
        }
        log.Error($"Unknown option or missing file: {args[i]}");
        return 2;
    }
    options = options with { FilePath = options.FilePath ?? LyricsReader.FindNextTo(songPath) };

    var manifest = await ManifestWriter.ReadAsync(manifestPath);
    var vocalsTrack = manifest.Stems.FirstOrDefault(t => t.Stem == "vocals");
    if (options.Auto && vocalsTrack is null)
        log.Warn("  This analysis predates full-song stems in the manifest; re-run `blooper analyze` to enable lyric recognition.");

    if (options.FilePath is null && (!options.Auto || vocalsTrack is null))
    {
        log.Error($"No lyrics file given or found next to the song ({string.Join(" / ", LyricsReader.Extensions)}).");
        return 2;
    }

    var lyrics = await ResolveLyricsAsync(options, vocalsTrack?.Wave, sidecar, log);
    manifest = WithLyrics(manifest, lyrics);
    LogAssessment(manifest, log);
    await new ManifestWriter(log).WriteAsync(manifest, manifestPath);
    return 0;
}

/// <summary>
/// Parses a lyrics option at args[i]. true: consumed (i advanced past its value);
/// false: not a lyrics option; null: invalid (error logged).
/// </summary>
static bool? TryParseLyricsOption(string[] args, ref int i, ref LyricsOptions options, IConsoleLogger log)
{
    switch (args[i])
    {
        case "--lyrics" when i + 1 < args.Length:
            if (!File.Exists(args[i + 1]))
            {
                log.Error($"Lyrics file not found: {args[i + 1]}");
                return null;
            }
            options = options with { FilePath = args[++i] };
            return true;
        case "--no-auto-lyrics":
            options = options with { Auto = false };
            return true;
        case "--lyrics-model" when i + 1 < args.Length:
            options = options with { Model = args[++i] };
            return true;
        case "--lyrics-language" when i + 1 < args.Length:
            options = options with { Language = args[++i] };
            return true;
        default:
            return false;
    }
}

/// <summary>
/// Where lyrics come from:
/// timed file -> as is; untimed file -> timing from speech recognition (unless
/// --no-auto-lyrics); no file -> transcribed from the vocals (unless --no-auto-lyrics).
/// </summary>
static async Task<Lyrics?> ResolveLyricsAsync(LyricsOptions options, WaveFile? vocals, string sidecar, IConsoleLogger log)
{
    Lyrics? fromFile = null;
    if (options.FilePath is { } path)
    {
        var (lyrics, warnings) = await LyricsReader.ReadAsync(path);
        foreach (var w in warnings) log.Warn($"  lyrics: {w}");
        var words = lyrics.Lines.Sum(l => l.Words.Count);
        log.Info($"  lyrics: {lyrics.Lines.Count} lines from {Path.GetFileName(path)}" +
                 (lyrics.IsTimed ? $", timed{(words > 0 ? $" (incl. {words} timed words)" : "")}" : ", untimed"));
        if (lyrics.IsTimed || !options.Auto || vocals is null) return lyrics;
        fromFile = lyrics;
    }
    else if (!options.Auto || vocals is null)
    {
        return null;
    }

    var transcript = await new LyricsTranscriber(log).TranscribeAsync(vocals, sidecar, options.Model, options.Language);
    var recognizedWords = transcript.Words.Count;

    if (fromFile is not null)
    {
        if (recognizedWords == 0)
        {
            log.Warn("  lyrics: no words recognized in the vocals; keeping the lyrics untimed.");
            return fromFile;
        }
        var (aligned, matched) = LyricsAligner.Align(fromFile, transcript);
        log.Info($"  lyrics: aligned to {recognizedWords} recognized words; {matched:P0} of the file's words matched, " +
                 $"{aligned.Lines.Count(l => l.Start is not null)}/{aligned.Lines.Count} lines timed");
        if (matched < 0.3)
            log.Warn("  lyrics: few words matched — does the lyrics file belong to this recording?");
        return aligned;
    }

    var transcribed = LyricsTranscriber.ToLyrics(transcript, vocals.Path);
    log.Info(transcribed is null
        ? "  lyrics: no vocals recognized (instrumental?)"
        : $"  lyrics: transcribed {transcribed.Lines.Count} lines, {recognizedWords} words ({transcript.Language})");
    return transcribed;
}

static (IReadOnlyList<Track> Tracks, IReadOnlyList<string> Silent) StemTracks(WaveFile mix, StemSet stems, double silenceDb)
{
    var mixDb = WavLevel.PeakWindowDb(mix.Path);
    var tracks = new List<Track>();
    var silent = new List<string>();
    foreach (var (name, wave) in stems.Stems.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
    {
        var level = WavLevel.PeakWindowDb(wave.Path) - mixDb;
        if (level < -silenceDb) silent.Add(name);
        else tracks.Add(new Track(name, wave) { LevelDb = Math.Round(level, 1) });
    }
    return (tracks, silent);
}

static AnalysisManifest WithLyrics(AnalysisManifest manifest, Lyrics? lyrics)
{
    var chapters = manifest.Chapters.Select((ch, i) => ch with
    {
        Lyrics = LyricsReader.ForChapter(lyrics, ch, isFirst: i == 0, isLast: i == manifest.Chapters.Count - 1),
    }).ToList();
    return manifest with
    {
        Lyrics = lyrics,
        Chapters = chapters,
        Complexity = manifest.Complexity is { } c ? SongAssessor.WithLyrics(c, lyrics) : null,
        Confidence = manifest.Confidence is { } f ? SongAssessor.WithLyrics(f, lyrics) : null,
    };
}

static void LogAssessment(AnalysisManifest manifest, IConsoleLogger log)
{
    static string F(double? x) => x is { } v ? v.ToString("F2", CultureInfo.InvariantCulture) : "-";
    if (manifest.Complexity is { } c)
        log.Info($"  complexity: {F(c.Overall)} (harmonic {F(c.Harmonic)}, rhythmic {F(c.Rhythmic)}, " +
                 $"structural {F(c.Structural)}, lyrical {F(c.Lyrical)})");
    if (manifest.Confidence is { } conf)
        log.Info($"  confidence: {F(conf.Overall)} (" +
                 string.Join(", ", conf.Components.Select(kv => $"{kv.Key} {F(kv.Value.Score)}")) +
                 $"; weakest: {conf.Weakest})");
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
            --model <name>                          Instrument model (default: bs_roformer_sw = BS-Roformer SW:
                                                    drums, bass, guitar, piano, other). htdemucs_ft gives only
                                                    drums/bass/other; htdemucs_6s is the older 6-stem model.
            --drum-model <name|none>                Splits drums into kick/snare/toms/hh/ride/crash
                                                    (default: drumsep = MDX23C DrumSep; none = skip).
            --silence-db <value>                    A stem more than this many dB below the mix (loudest 50 ms)
                                                    gets no track, per chapter and for the song (default: 40).
            --hpss-margin <value>                   HPSS margin for the other_harmonic / other_percussive split
                                                    (default: 1.0 = librosa soft mask; higher = more aggressive).
            --repet-margin-bg <value>               REPET background-mask margin for other_background (default: 2.0).
            --repet-margin-fg <value>               REPET foreground-mask margin for other_foreground (default: 10.0).
                                                    Higher margins = stricter separation but more residual loss.
            --lyrics <file>                         Lyrics file: .lrc (timed, optionally per word) or .txt (untimed).
                                                    Default: <song>.lrc or <song>.txt next to the song, if present.
                                                    Without a file, lyrics are recognized from the vocal stem (Whisper);
                                                    an untimed .txt gets its timing that way.
            --no-auto-lyrics                        Don't use speech recognition for lyrics.
            --lyrics-model <name>                   Whisper model (default: turbo; e.g. large-v3, medium, small).
            --lyrics-language <code>                Language of the lyrics, e.g. en (default: auto-detect).
          blooper lyrics <path> [<file>] [opts]   Add or replace lyrics in an existing analysis (no re-analysis);
                                                  takes the same lyrics options.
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

sealed record LyricsOptions(
    string? FilePath = null,
    bool Auto = true,
    string Model = LyricsTranscriber.DefaultModel,
    string? Language = null);
