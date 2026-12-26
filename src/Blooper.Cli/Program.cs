using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
using Blooper.Analyzer.Library;
using Blooper.Analyzer.Pipeline;
using Blooper.Analyzer.Sounds;
using Blooper.Core;
using Blooper.Tools;

EnvironmentRefresh.AddBlooperTools();  // ffmpeg Blooper downloaded itself, if it did
var log = new ConsoleLogger();
var command = args.Length == 0 ? "help" : args[0].ToLowerInvariant();

return command switch
{
    "bootstrap" => await RunBootstrapAsync(log),
    "analyze" => await RunAnalyzeAsync(args, log),
    "lyrics" => await RunLyricsAsync(args, log),
    "library" => await RunLibraryAsync(args, log),
    "refresh" or "retab" => await RunRefreshAsync(args, log),
    "pack" => await RunPackAsync(args, log),
    "reorganize" => RunReorganize(args, log),
    "unpack" => await RunUnpackAsync(args, log),
    "sounds" => await RunSoundsAsync(args, log),
    "riffs" => await RunRiffsAsync(args, log),
    "sections" => await RunSectionsAsync(args, log),
    "grid" => await RunGridAsync(args, log),
    "import" => await RunImportAsync(args, log),
    "reanalyze" => await RunReanalyzeAsync(args, log),
    "help" or "-h" or "--help" => PrintHelp(),
    _ => Unknown(command),
};

// Analyzes one song file into a library folder (<out>\<Artist>\<Title>, with catalog.json) and ends
// with "BUNDLE: <path>" (what the player opens). A song analyzed before (same MD5) is not analyzed again.
static async Task<int> RunImportAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 3 || args[2] != "--out" || args.Length < 4 || !File.Exists(args[1]))
    {
        log.Error("Usage: blooper import <song file> --out <library folder>");
        return 2;
    }
    var source = Path.GetFullPath(args[1]);
    var output = Path.GetFullPath(args[3]);
    Directory.CreateDirectory(output);
    var catalog = Catalog.Load(output);
    var md5 = Catalog.Md5Of(source);
    if (catalog.Entries.FirstOrDefault(e => e.Status == "ok" && e.Md5 == md5) is { } done
        && SongBundle.FindIn(Path.Combine(output, done.OutputFolder)) is { } existing)
    {
        log.Info($"Analyzed before: {done.Artist} - {done.Title}");
        Console.WriteLine($"BUNDLE: {existing}");
        return 0;
    }

    log.Info("Checking required tools…");
    var reports = await new ToolBootstrap(log).EnsureAllAsync();
    PrintReports(reports, log);
    if (reports.Any(r => !r.Ok)) return 1;

    var (artist, title) = await SongInfo.ReadAsync(source, Path.GetFileName(source));
    var outRel = SongLayout.SongFolder(artist, title, Path.GetFileName(source), SongLayout.ArtistFolders(catalog.Entries),
        folder => Directory.Exists(Path.Combine(output, folder)));
    log.Info($"Analyzing {artist} - {title}");
    var watch = Stopwatch.StartNew();
    var entry = await AnalyzeIntoFolderAsync(source, source, md5, output, outRel, artist, title, reuseStems: false, [], log, watch);
    catalog.Upsert(entry);
    catalog.SaveJson();
    catalog.TrySaveWorkbook(out _);
    log.Info($"Done in {watch.Elapsed:mm\\:ss}");
    Console.WriteLine($"BUNDLE: {SongBundle.PathIn(Path.Combine(output, outRel), artist, title)}");
    return 0;
}

// Analyzes a song again from its bundle alone: the original song file in it, and its stems (unless
// --separate-again). In a song folder (with analysis.json and stems) the folder is redone in place,
// with its library catalog; elsewhere the bundle is replaced.
static async Task<int> RunReanalyzeAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2 || !File.Exists(args[1]) || !args[1].EndsWith(SongBundle.Extension, StringComparison.OrdinalIgnoreCase))
    {
        log.Error("Usage: blooper reanalyze <song.bloop> [--separate-again]");
        return 2;
    }
    var bundle = Path.GetFullPath(args[1]);
    var separate = args.Contains("--separate-again");
    BundleInfo info;
    using (var zip = System.IO.Compression.ZipFile.OpenRead(bundle)) info = SongBundle.ReadInfo(zip);
    if (info.SourceEntry is null)
    {
        log.Error("This bundle has no song file in it (made before they were added); pack it again with `blooper pack <out> --library <dir>`, or analyze the song file.");
        return 1;
    }

    log.Info("Checking required tools…");
    var reports = await new ToolBootstrap(log).EnsureAllAsync();
    PrintReports(reports, log);
    if (reports.Any(r => !r.Ok)) return 1;

    var temp = Path.Combine(Path.GetTempPath(), "blooper-reanalyze-" + Guid.NewGuid().ToString("N"));
    try
    {
        var source = SongBundle.ExtractSource(bundle, Path.Combine(temp, "source"))!;
        var folder = Path.GetDirectoryName(bundle)!;
        var inPlace = File.Exists(Path.Combine(folder, SongExporter.AnalysisFile)) && Directory.Exists(Path.Combine(folder, SongExporter.StemsFolder));
        var songDir = inPlace ? folder : Path.Combine(temp, "song");
        if (!inPlace) await SongBundle.UnpackAsync(bundle, songDir, log);
        // Opus stems are for playing along: a loose bundle's song is separated again from its original
        // (a song folder keeps the stems the analysis exported, lossless)
        if (!inPlace && !separate && info.Stems.Any(s => s.Lossy))
        {
            log.Info("The bundle's stems are compressed (Opus): separating the song again from its original file.");
            separate = true;
        }
        var watch = Stopwatch.StartNew();
        var entry = await AnalyzeIntoFolderAsync(source, info.SourceFile ?? Path.GetFileName(source), info.SourceMd5 ?? Catalog.Md5Of(source),
            Path.GetDirectoryName(songDir)!, Path.GetFileName(songDir), info.Artist, info.Title, reuseStems: !separate, [], log, watch);
        var result = SongBundle.PathIn(songDir, info.Artist, info.Title);
        if (!inPlace) File.Copy(result, bundle, overwrite: true);
        else
            // the library catalog above the song folder, if any
            for (var dir = Path.GetDirectoryName(folder); dir is not null; dir = Path.GetDirectoryName(dir))
                if (File.Exists(Path.Combine(dir, "catalog.json")))
                {
                    var catalog = Catalog.Load(dir);
                    if (catalog.Entries.FirstOrDefault(e => Path.GetFullPath(Path.Combine(dir, e.OutputFolder)).Equals(folder, StringComparison.OrdinalIgnoreCase)) is { } old)
                    {
                        catalog.Upsert(entry with { FileName = old.FileName, OutputFolder = old.OutputFolder });
                        catalog.SaveJson();
                        catalog.TrySaveWorkbook(out _);
                    }
                    break;
                }
        log.Info($"Done in {watch.Elapsed:mm\\:ss}");
        Console.WriteLine($"BUNDLE: {(inPlace ? result : bundle)}");
        return 0;
    }
    finally
    {
        try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch (IOException) { }
    }
}

// Shows (or with --write stores) SoundFont suggestions per section and stem for an analyzed song folder.
static async Task<int> RunSoundsAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2 || !File.Exists(Path.Combine(args[1], SongExporter.AnalysisFile)))
    {
        log.Error("Usage: blooper sounds <song folder> [--font <file.sf2>] [--write]");
        return 2;
    }
    var dir = Path.GetFullPath(args[1]);
    var font = ToolBootstrap.DefaultSoundFont;
    var write = false;
    for (var i = 2; i < args.Length; i++)
    {
        if (args[i] == "--font" && i + 1 < args.Length) font = Path.GetFullPath(args[++i]);
        else if (args[i] == "--write") write = true;
    }
    if (!File.Exists(font)) { log.Error($"No SoundFont at {font}: run blooper bootstrap."); return 1; }
    var analysis = Path.Combine(dir, SongExporter.AnalysisFile);
    var manifest = await MatchSoundsAsync(await ManifestWriter.ReadAsync(analysis), dir, font, log);
    foreach (var chapter in manifest.Chapters)
    {
        log.Info($"{chapter.DisplayName} {chapter.Start:m\\:ss}-{chapter.End:m\\:ss}");
        foreach (var stem in chapter.Sounds.GroupBy(s => s.Stem))
            log.Info($"  {stem.Key,-7} " + string.Join(", ", stem.Select(s => $"{s.Preset} {s.Score:F2}")));
    }
    if (write) await new ManifestWriter(log).WriteAsync(manifest, analysis);
    return 0;
}

// An analyzed song to analyze again: done (ok) before the cutoff.
static bool IsToRedo(CatalogEntry entry, DateTimeOffset cutoff) => entry.Status == "ok" && entry.ProcessedAt < cutoff;

// Analyzes a song into its folder of the library output (<out>\<outRel>) and returns its catalog entry.
// reuseStems: take the stems already exported there instead of separating again (the rest is redone).
// The folder is only rewritten once the analysis succeeded. Section names given in the player carry
// over to the new sections that start at the same time.
static async Task<CatalogEntry> AnalyzeIntoFolderAsync(string source, string rel, string md5, string output, string outRel,
    string artist, string title, bool reuseStems, IReadOnlyList<string> extra, IConsoleLogger log, Stopwatch watch)
{
    var outDir = Path.Combine(output, outRel);
    var work = Path.Combine(output, ".work", md5);
    var analysisPath = Path.Combine(outDir, SongExporter.AnalysisFile);
    var earlier = File.Exists(analysisPath) ? await ManifestWriter.ReadAsync(analysisPath) : null;
    try
    {
        if (reuseStems && earlier is not null)
        {
            var decoded = await new Decoder(log).DecodeAsync(source, work);
            if (!await StemRestorer.RestoreAsync(outDir, earlier, decoded.Decoded,
                    StemSeparator.CacheDir(Path.Combine(work, "stems-full")), log))
                log.Info("  no exported stems to reuse; separating again");
        }
        var code = await RunAnalyzeAsync(
            ["analyze", source, "--work-dir", work, "--no-other-splits", "--skip-tool-check", .. extra], log);
        if (code != 0) throw new InvalidOperationException($"analysis exited with {code}");
        var manifest = await ManifestWriter.ReadAsync(Path.Combine(work, "manifest.json"));
        // Damaged files (e.g. zeroed blocks) decode to a fraction of their length, with
        // decoder errors. Short without errors is a wrong header, not damage.
        var decodedSeconds = manifest.Source.Duration.TotalSeconds;
        if (decodedSeconds < 5)
            throw new InvalidOperationException($"source file too short: decoded {decodedSeconds:F0} s");
        if (await SongInfo.ContainerSecondsAsync(source) is { } claimed && decodedSeconds < 0.5 * claimed
            && await SongInfo.DecodeErrorsAsync(source) is { } decodeError)
            throw new InvalidOperationException(
                $"source file damaged: decoded {decodedSeconds:F0} s of {claimed:F0} s ({decodeError})");
        manifest = SectionNamer.Name(CarryEditedChords(CarrySectionNames(manifest, earlier, log), earlier, log), title)
            with { Transpose = earlier?.Transpose };
        var stems = await new SongExporter(log).ExportAsync(manifest, outDir, artist, title);
        await AddSoundsAsync(outDir, log);
        await SongBundle.EnsureInFolderAsync(outDir, artist, title, rel, md5, source, force: true);
        log.Info($"  packed {Path.GetFileName(SongBundle.PathIn(outDir, artist, title))}");
        return new CatalogEntry
        {
            FileName = rel,
            Md5 = md5,
            Status = "ok",
            Artist = artist,
            Title = title,
            LengthSeconds = manifest.Source.Duration.TotalSeconds,
            Key = ChordSheet.KeyName(manifest),
            Time = ChordSheet.TimeSignature(manifest),
            StemCount = stems.Count,
            Stems = stems,
            Quality = manifest.Confidence?.Overall,
            QualityWeakest = manifest.Confidence?.Weakest ?? "",
            Complexity = manifest.Complexity?.Overall,
            OutputFolder = outRel,
            ProcessedAt = DateTimeOffset.UtcNow,
            ProcessingSeconds = watch.Elapsed.TotalSeconds,
        };
    }
    finally
    {
        try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
        catch (IOException ex) { log.Warn($"  could not delete work folder {work}: {ex.Message}"); }
    }
}

// Chords edited by hand in the player stay as they were, at their times, cut to the new sections.
static AnalysisManifest CarryEditedChords(AnalysisManifest manifest, AnalysisManifest? earlier, IConsoleLogger log)
{
    if (earlier?.ChordsEdited is null) return manifest;
    var chords = earlier.Chapters.SelectMany(c => c.Chords).OrderBy(s => s.Start).ToList();
    log.Info($"  chords edited by hand ({earlier.ChordsEdited:yyyy-MM-dd}): kept, not recognized again");
    return manifest with
    {
        ChordsEdited = earlier.ChordsEdited,
        ChordsVersion = earlier.ChordsVersion,
        Chapters = manifest.Chapters.Select(c => c with { Chords = ChordDetector.Clip(chords, c.Start, c.End) }).ToList(),
    };
}

// Section names given in the player go to the new section starting within a second of the named one.
static AnalysisManifest CarrySectionNames(AnalysisManifest manifest, AnalysisManifest? earlier, IConsoleLogger log)
{
    var named = earlier?.Chapters.Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList() ?? [];
    if (named.Count == 0) return manifest;
    var kept = 0;
    var chapters = manifest.Chapters.Select(c =>
    {
        var match = named.FirstOrDefault(o => Math.Abs((o.Start - c.Start).TotalSeconds) < 1.0);
        if (match is null) return c;
        kept++;
        return c with { Name = match.Name };
    }).ToList();
    log.Info($"  section names kept: {kept} of {named.Count}" + (kept < named.Count ? " (the others' sections moved)" : ""));
    return manifest with { Chapters = chapters };
}

// Adds SoundFont suggestions to an exported song folder's analysis.json; a failure only costs the suggestions.
static async Task AddSoundsAsync(string songDir, IConsoleLogger log)
{
    if (!File.Exists(ToolBootstrap.DefaultSoundFont)) return;
    var analysis = Path.Combine(songDir, SongExporter.AnalysisFile);
    try
    {
        var manifest = await MatchSoundsAsync(await ManifestWriter.ReadAsync(analysis), songDir, ToolBootstrap.DefaultSoundFont, log);
        await new ManifestWriter(log).WriteAsync(manifest, analysis);
    }
    catch (Exception e) when (e is not OperationCanceledException)
    {
        log.Warn($"  no sound suggestions: {e.Message}");
    }
}

static Task<AnalysisManifest> MatchSoundsAsync(AnalysisManifest manifest, string songDir, string font, IConsoleLogger log)
{
    var stems = Directory.EnumerateFiles(Path.Combine(songDir, SongExporter.StemsFolder), "*.wav")
        .ToDictionary(p => Path.GetFileNameWithoutExtension(p), p => p, StringComparer.OrdinalIgnoreCase);
    return new SoundMatcher(log).MatchAsync(manifest, stems, font);
}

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
    string? workDir = null;
    var otherSplits = true;
    var melody = true;
    var checkTools = true;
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
        else if (args[i] == "--work-dir" && i + 1 < args.Length)
        {
            workDir = Path.GetFullPath(args[++i]);
        }
        else if (args[i] == "--no-other-splits")
        {
            otherSplits = false;
        }
        else if (args[i] == "--no-melody")
        {
            melody = false;
        }
        else if (args[i] == "--skip-tool-check")
        {
            checkTools = false;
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

    if (checkTools)
    {
        log.Info("Checking required tools…");
        var bootstrap = new ToolBootstrap(log);
        var reports = await bootstrap.EnsureAllAsync();
        PrintReports(reports, log);
        if (reports.Any(r => !r.Ok))
        {
            log.Error("One or more required tools are missing. Aborting.");
            return 1;
        }
    }

    var stemModel = StemSeparator.Describe(vocalModel, instrumentModel);
    log.Info($"Analyzing: {path} (stems: {stemModel})");
    var sidecar = workDir ?? Decoder.GetDefaultSidecarDir(path);

    var decoded = await new Decoder(log).DecodeAsync(path, sidecar);
    log.Info($"  {(decoded.FromCache ? "cached" : "decoded")}: {decoded.Decoded.Path}");
    log.Info($"  duration: {decoded.Decoded.Duration:c}, {decoded.Decoded.SampleRate} Hz, {decoded.Decoded.ChannelCount} ch");

    var grid = await new MeasureDetector(log).DetectAsync(decoded.Decoded, sidecar);

    var stems = await new StemSeparator(log).SeparateAsync(
        decoded.Decoded, Path.Combine(sidecar, "stems-full"), vocalModel, instrumentModel, drumModel);
    log.Info($"  {(stems.FromCache ? "cached" : "separated")} ({stems.Model}): {string.Join(", ", stems.Stems.Keys.Order())}");

    var features = await new FeatureExtractor(log).ExtractAsync(
        decoded.Decoded, stems, MeasureDetector.GridBeatsJsonPath(sidecar, grid), Path.Combine(sidecar, "features.json"));
    var tuningCents = features.TuningSemitones * 100;

    var songScales = ScaleDetector.Analyze(features);
    log.Info($"  song scale: {FormatScales(songScales)} (tuning {tuningCents:+0;-0} cents)");

    var chordAnalysis = ChordDetector.Analyze(features, strongBeats: ChordDetector.StrongBeats(features, grid.Measures));
    var chords = chordAnalysis.Spans;
    log.Info($"  chords: {chords.Count(c => c.Label != ChordDetector.NoChord)} chord spans");
    chords = await new ChordQualityRefiner(log).RefineAsync(chords,
        stems.Stems.Where(kv => !kv.Key.Equals("vocals", StringComparison.OrdinalIgnoreCase) && !StemSet.IsDrumPart(kv.Key))
            .Select(kv => kv.Value.Path).ToList(),
        sidecar);
    chords = ChordDetector.AddBassNotes(chords, features);
    chords = await new VoicingDetector(log).AddInversionsAsync(chords,
        stems.Stems.ToDictionary(kv => kv.Key, kv => kv.Value.Path, StringComparer.OrdinalIgnoreCase), sidecar);

    var fingerprints = MeasureFingerprinter.Fingerprint(features, grid.Measures);
    var segmenter = new ChapterSegmenter(log);
    // chapters are found on whole bars; a pickup (upbeat) before the first bar opens the first chapter
    var chapters = grid.WithPickup(segmenter.Segment(grid.Measures, fingerprints));
    log.Info($"  chapters: {chapters.Count}" + (grid.Pickup is { } up ? $" (a pickup of {up.Beats.Count} beat{(up.Beats.Count > 1 ? "s" : "")} before the first bar)" : ""));

    var annotated = chapters.Select(ch => ch with
    {
        Scales = ScaleDetector.Analyze(features, ch.Measures.SelectMany(m => MeasureFingerprinter.BeatIndices(features, m))),
        Chords = ChordDetector.Clip(chords, ch.Start, ch.End),
    }).ToList();
    foreach (var ch in annotated)
        log.Info($"    [{ch.Index}] {ch.Label} {ch.Start:mm\\:ss\\.f}-{ch.End:mm\\:ss\\.f} {ch.Measures.Count,3} measures " +
                 $"@ {ch.Bpm:F1} BPM, {FormatScales(ch.Scales.Take(1).ToList())}; {FormatChords(ch)}");

    var sliced = await new ChapterStemSlicer(log).SliceAsync(
        decoded.Decoded, stems, annotated, sidecar, hpssMargin, repetMarginBg, repetMarginFg, silenceDb, otherSplits);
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
        FreeTime = grid.FreeTime,
        ChordsVersion = AnalysisManifest.CurrentVersion,
        StemModel = stems.Model,
    };
    var lyrics = await ResolveLyricsAsync(
        lyricsOptions with { FilePath = lyricsOptions.FilePath ?? LyricsReader.FindNextTo(path) },
        stems.Vocals, sidecar, log);
    var vocalsAudible = songStems.Any(t => t.Stem == "vocals");
    if (melody && vocalsAudible && stems.Vocals is { } vocalWave)
        manifest = manifest with
        {
            Melody = await new MelodyDetector(log).DetectAsync(vocalWave.Path, tuningCents, Path.Combine(sidecar, "melody.json")),
        };
    var audible = songStems.Select(t => t.Stem).ToHashSet();
    var instrumentWaves = NoteTranscriber.Stems.Where(s => audible.Contains(s) && stems.Stems.ContainsKey(s))
        .ToDictionary(s => s, s => stems.Stems[s].Path);
    if (melody && instrumentWaves.Count > 0)
    {
        try
        {
            var notes = await new NoteTranscriber(log).TranscribeAsync(instrumentWaves, tuningCents, Path.Combine(sidecar, "notes.json"));
            manifest = manifest with { InstrumentNotes = notes, Chapters = RiffFinder.Find(manifest.Chapters, notes) };
            LogRiffs(manifest, log);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.Warn($"  instrument notes not transcribed: {e.Message}");
        }
    }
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

// Builds the measure grid from raw beat_this output ({"beats", "downbeats", "duration"} JSON files, as
// beats.py writes them), to compare beat-grid repairs without analyzing songs again. Writes
// <name>.grid.json (beat times and per bar its start, end and beat count) into the output folder.
static async Task<int> RunGridAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 4 || args[2] != "--out")
    {
        log.Error("Usage: blooper grid <beats.json | folder of them> --out <folder>");
        return 2;
    }
    var inputs = Directory.Exists(args[1])
        ? Directory.GetFiles(args[1], "*.json").Where(f => !f.EndsWith(".grid.json", StringComparison.OrdinalIgnoreCase)).ToArray()
        : [args[1]];
    Directory.CreateDirectory(args[3]);
    var failed = 0;
    foreach (var input in inputs)
    {
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(input));
        var root = doc.RootElement;
        var beats = root.GetProperty("beats").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var downbeats = root.GetProperty("downbeats").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var duration = root.TryGetProperty("duration", out var d) ? d.GetDouble() : beats.LastOrDefault() + 1;
        var strengths = root.TryGetProperty("beat_strengths", out var s) ? s.EnumerateArray().Select(e => e.GetDouble()).ToArray() : null;
        object result;
        try
        {
            if (beats.Length < MeasureDetector.MinBeatsForGrid || downbeats.Length < 2) throw new InvalidOperationException("free time");
            var grid = MeasureDetector.BuildGrid(beats, downbeats, duration, strengths);
            result = new
            {
                beatsPerMeasure = grid.BeatsPerMeasure,
                bpm = grid.Bpm,
                beats = grid.BeatTimes.Select(t => t.TotalSeconds),
                bars = grid.Measures.Select(m => new { start = m.Start.TotalSeconds, end = m.End.TotalSeconds, count = m.Beats.Count }),
                pickup = grid.Pickup is { } p ? new { start = p.Start.TotalSeconds, end = p.End.TotalSeconds, count = p.Beats.Count } : null,
            };
        }
        catch (InvalidOperationException ex)
        {
            result = new { error = ex.Message };
            failed++;
        }
        await File.WriteAllTextAsync(Path.Combine(args[3], Path.GetFileNameWithoutExtension(input) + ".grid.json"), JsonSerializer.Serialize(result));
    }
    log.Info($"Built {inputs.Length - failed} grids ({failed} without a pulse) into {args[3]}");
    return 0;
}

// riffs <song folder>: transcribe its stems (or use the notes in its analysis) and print the riffs; writes nothing
// Shows (or with --write stores) the section names SectionNamer gives a song folder's or a bundle's sections.
static async Task<int> RunSectionsAsync(string[] args, IConsoleLogger log)
{
    var path = args.Length >= 2 ? Path.GetFullPath(args[1]) : "";
    var isBundle = File.Exists(path) && path.EndsWith(SongBundle.Extension, StringComparison.OrdinalIgnoreCase);
    var analysis = Path.Combine(path, SongExporter.AnalysisFile);
    if (!isBundle && !File.Exists(analysis))
    {
        log.Error("Usage: blooper sections <song folder|file.bloop> [--write]");
        return 2;
    }
    var write = args.Contains("--write");
    AnalysisManifest manifest;
    string? title;
    if (isBundle)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        title = SongBundle.ReadInfo(zip).Title;
        manifest = await SongBundle.ReadAnalysisAsync(zip);
    }
    else
    {
        manifest = await ManifestWriter.ReadAsync(analysis);
        title = null;
        if (SongBundle.FindIn(path) is { } bundle)
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(bundle);
            title = SongBundle.ReadInfo(zip).Title;
        }
    }
    manifest = SectionNamer.Name(manifest, title);
    foreach (var c in manifest.Chapters)
    {
        var words = string.Join(" / ", c.Lyrics.Select(l => l.Text));
        log.Info($"{c.Start:m\\:ss}-{c.End:m\\:ss} {c.Label,-2} {c.AutoName,-14}{(c.Name is { } n ? $" (yours: {n})" : "")} " +
                 (words.Length > 70 ? words[..70] + "…" : words));
    }
    if (!write) return 0;
    if (isBundle) await SongBundle.SaveAnalysisAsync(path, manifest, path);
    else await new ManifestWriter(log).WriteAsync(manifest, analysis);
    return 0;
}

static async Task<int> RunRiffsAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2 || !File.Exists(Path.Combine(args[1], SongExporter.AnalysisFile)))
    {
        log.Error("Usage: blooper riffs <song folder> [--save <analysis.json>]");
        return 2;
    }
    var dir = args[1];
    var manifest = await ManifestWriter.ReadAsync(Path.Combine(dir, SongExporter.AnalysisFile));
    var notes = manifest.InstrumentNotes;
    if (notes.Count == 0)
    {
        var waves = NoteTranscriber.Stems.Where(s => manifest.Stems.Any(t => t.Stem == s))
            .Select(s => (s, Path.Combine(dir, SongExporter.StemsFolder, s + ".wav"))).Where(x => File.Exists(x.Item2))
            .ToDictionary(x => x.s, x => x.Item2);
        var json = Path.Combine(Path.GetTempPath(), $"blooper-notes-{Guid.NewGuid():N}.json");
        try { notes = await new NoteTranscriber(log).TranscribeAsync(waves, manifest.TuningCents, json); }
        finally { if (File.Exists(json)) File.Delete(json); }
    }
    var names = new[] { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
    var chapters = RiffFinder.Find(manifest.Chapters, notes);
    // --save <file>: write the analysis with the notes and riffs there (to look at them in the player)
    if (Array.IndexOf(args, "--save") is var at and > 0 && at + 1 < args.Length)
        await new ManifestWriter(log).WriteAsync(manifest with { InstrumentNotes = notes, Chapters = chapters }, args[at + 1]);
    foreach (var chapter in chapters)
        foreach (var r in chapter.Riffs)
            log.Info($"{chapter.Start:mm\\:ss} {chapter.DisplayName,-3} {r.Stem,-6} {r.Bars} bar(s) x{r.Repeats} agree {r.Agreement:P0}: " +
                string.Join(" ", r.Notes.Select(n => $"{names[n.Midi % 12]}{n.Midi / 12 - 1}@{n.Beat:0.##}")));
    return 0;
}

static void LogRiffs(AnalysisManifest manifest, IConsoleLogger log)
{
    var riffs = manifest.Chapters.SelectMany(c => c.Riffs.Select(r => $"{c.DisplayName}: {r.Stem} ({r.Bars} bar{(r.Bars > 1 ? "s" : "")}, x{r.Repeats}, {r.Agreement:P0})")).ToList();
    log.Info(riffs.Count == 0 ? "  riffs: none" : "  riffs: " + string.Join("; ", riffs));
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
        var windows = WavLevel.WindowDb(wave.Path);
        var level = windows.DefaultIfEmpty(-200).Max() - mixDb;
        if (level < -silenceDb) silent.Add(name);
        else tracks.Add(new Track(name, wave)
        {
            LevelDb = Math.Round(level, 1),
            ActiveSeconds = Math.Round(WavLevel.ActiveSeconds(windows, mixDb, ChapterStemSlicer.ActiveBelowMixDb), 2),
        });
    }
    return (tracks, silent);
}

static AnalysisManifest WithLyrics(AnalysisManifest manifest, Lyrics? lyrics)
{
    var chapters = manifest.Chapters.Select((ch, i) => ch with
    {
        Lyrics = LyricsReader.ForChapter(lyrics, ch, isFirst: i == 0, isLast: i == manifest.Chapters.Count - 1),
    }).ToList();
    return SectionNamer.Name(manifest with
    {
        Lyrics = lyrics,
        Chapters = chapters,
        Complexity = manifest.Complexity is { } c ? SongAssessor.WithLyrics(c, lyrics) : null,
        Confidence = manifest.Confidence is { } f ? SongAssessor.WithLyrics(f, lyrics) : null,
    });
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

static async Task<int> RunLibraryAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2)
    {
        log.Error("Usage: blooper library <queue-file> --library <dir> --out <dir> [--max <n>] (see `blooper help`)");
        return 2;
    }
    var queuePath = args[1];
    string? library = null, output = null;
    var max = int.MaxValue;
    var minFreeBytes = 100e9;
    DateTimeOffset? redoBefore = null; // --redo-before <time>: analyze again songs done before then
    var redoSeparation = false;        // --redo-separation: separate the stems again too, instead of reusing them
    var extra = new List<string>();
    for (var i = 2; i < args.Length; i++)
    {
        if (args[i] == "--library" && i + 1 < args.Length) library = Path.GetFullPath(args[++i]);
        else if (args[i] == "--out" && i + 1 < args.Length) output = Path.GetFullPath(args[++i]);
        else if (args[i] == "--max" && i + 1 < args.Length && int.TryParse(args[++i], out var m)) max = m;
        else if (args[i] == "--redo-before" && i + 1 < args.Length)
        {
            if (!DateTimeOffset.TryParse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t))
            {
                log.Error($"--redo-before: not a time: {args[i]}");
                return 2;
            }
            redoBefore = t;
        }
        else if (args[i] == "--redo-separation") redoSeparation = true;
        else if (args[i] == "--min-free-gb" && i + 1 < args.Length && double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out var gb)) minFreeBytes = gb * 1e9;
        else extra.Add(args[i]); // passed on to analyze
    }
    if (library is null || output is null || !File.Exists(queuePath) || !Directory.Exists(library))
    {
        log.Error("Need an existing queue file, --library <dir> and --out <dir>.");
        return 2;
    }
    if (output.StartsWith(library + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || output.Equals(library, StringComparison.OrdinalIgnoreCase))
    {
        log.Error("--out must be outside the library folder.");
        return 2;
    }

    log.Info("Checking required tools…");
    var reports = await new ToolBootstrap(log).EnsureAllAsync();
    PrintReports(reports, log);
    if (reports.Any(r => !r.Ok)) return 1;

    // The queue is re-read before every song, so it can be regenerated while this runs
    // (e.g. when songs are added to the library).
    static List<string> ReadQueue(string path) => File.ReadAllLines(path)
        .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))
        .Select(l => l.Split('\t')[0].Trim().Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    var catalog = Catalog.Load(output);
    var stopFile = Path.Combine(output, "STOP");
    var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var done = 0;
    var queue = ReadQueue(queuePath);
    while (done < max)
    {
        if (File.Exists(stopFile))
        {
            log.Info($"STOP file found ({stopFile}); stopping.");
            break;
        }
        // Leave room on the disk: stems take about 100 MB per minute of music.
        var free = new DriveInfo(Path.GetPathRoot(output)!).AvailableFreeSpace;
        if (free < minFreeBytes)
        {
            log.Warn($"Only {free / 1e9:F0} GB free on {Path.GetPathRoot(output)} (minimum {minFreeBytes / 1e9:F0} GB); stopping.");
            break;
        }
        queue = ReadQueue(queuePath);
        string? next = null;
        foreach (var candidate in queue)
        {
            if (attempted.Contains(candidate)) continue;
            // Done before (ok, or failed: retry failures with a new run after removing them from catalog.json),
            // unless it is to be redone.
            if (catalog.Find(candidate) is { } before && !(redoBefore is { } cutoff && IsToRedo(before, cutoff))) continue;
            var file = new FileInfo(Path.Combine(library, candidate));
            if (!file.Exists) continue;
            // still being copied?
            if (DateTime.UtcNow - file.LastWriteTimeUtc < TimeSpan.FromMinutes(2)) continue;
            next = candidate;
            break;
        }
        if (next is null) break;
        attempted.Add(next);

        var n = queue.IndexOf(next);
        var rel = next;
        var previous = catalog.Find(next); // set when this is a redo
        var source = Path.Combine(library, rel);
        var outRel = ""; // <Artist>\<Title>, once the tags are read
        var md5 = Catalog.Md5Of(source);

        log.Info("");
        log.Info($"===== [{n + 1}/{queue.Count}] {rel}" + (previous is null ? "" : " (again)"));
        var watch = Stopwatch.StartNew();
        var work = Path.Combine(output, ".work", md5);
        try
        {
            var (artist, title) = await SongInfo.ReadAsync(source, rel);
            // A redo keeps its folder (and the section names given in the player).
            outRel = previous is { OutputFolder.Length: > 0 }
                ? previous.OutputFolder
                : SongLayout.SongFolder(artist, title, rel, SongLayout.ArtistFolders(catalog.Entries),
                    folder => Directory.Exists(Path.Combine(output, folder))
                              || catalog.Entries.Any(e => e.OutputFolder.Equals(folder, StringComparison.OrdinalIgnoreCase)));
            var outDir = Path.Combine(output, outRel);
            if (catalog.Entries.FirstOrDefault(e => e.Status == "ok" && e.Md5 == md5
                    && !e.FileName.Equals(rel, StringComparison.OrdinalIgnoreCase)
                    && !(redoBefore is { } cutoff && IsToRedo(e, cutoff))) is { } twin
                && Directory.Exists(Path.Combine(output, twin.OutputFolder)))
            {
                log.Info($"  same content as {twin.FileName}; copying its results.");
                CopyDirectory(Path.Combine(output, twin.OutputFolder), outDir);
                await SongBundle.EnsureInFolderAsync(outDir, artist, title, rel, md5, source, force: true);
                catalog.Upsert(twin with
                {
                    FileName = rel, Artist = artist, Title = title, OutputFolder = outRel,
                    ProcessedAt = DateTimeOffset.UtcNow, ProcessingSeconds = watch.Elapsed.TotalSeconds,
                });
            }
            else
            {
                catalog.Upsert(await AnalyzeIntoFolderAsync(source, rel, md5, output, outRel, artist, title,
                    reuseStems: previous is not null && !redoSeparation, extra, log, watch));
            }
            done++;
            log.Info($"  done in {watch.Elapsed:mm\\:ss}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException && previous is { Status: "ok" })
        {
            // A failed redo keeps the earlier results (the folder is only rewritten once the analysis succeeded).
            log.Error($"  failed again, keeping the earlier analysis: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error($"  failed: {ex.Message}");
            catalog.Upsert(new CatalogEntry
            {
                FileName = rel, Md5 = md5, Status = "failed", Error = ex.Message, OutputFolder = outRel,
                ProcessedAt = DateTimeOffset.UtcNow, ProcessingSeconds = watch.Elapsed.TotalSeconds,
            });
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (IOException ex) { log.Warn($"  could not delete work folder {work}: {ex.Message}"); }
        }

        catalog.SaveJson();
        if (!catalog.TrySaveWorkbook(out var error))
            log.Warn($"  could not write {Catalog.WorkbookFile} ({error}); will retry after the next song.");
    }

    var ok = catalog.Entries.Count(e => e.Status == "ok");
    log.Info($"Library: {ok} analyzed, {catalog.Entries.Count - ok} failed, {queue.Count} in queue.");
    return 0;
}

// Regenerates the derived outputs of every analyzed song from its analysis.json and stems:
// tabs.txt, tabs.pdf, the Key column, and karaoke.mp3 when missing (or always with --karaoke).
static async Task<int> RunRefreshAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2 || !Directory.Exists(args[1]))
    {
        log.Error("Usage: blooper refresh <library output folder> [--library <dir>] [--reanalyze [--before <time>]] [--karaoke] [--chords] [--melody] [--notes] [--sounds] [--names] [--bundle] [--only <text>]");
        return 2;
    }
    var output = Path.GetFullPath(args[1]);
    string? library = null; // --library <dir>: re-read artist and title from the song files too
    var forceKaraoke = false;
    var redoChords = false; // --chords: redo chord recognition from the exported stems
    var addMelody = false;  // --melody: detect the melody from the exported vocal stem where missing
    var addNotes = false;   // --notes: transcribe the instrument stems' notes where missing
    string? only = null;    // --only <text>: just the songs whose file name contains it
    var bundles = false;    // --bundle: also write <Artist> - <Title>.bloop where missing (always where it is out of date)
    var addSounds = false;  // --sounds: suggest SoundFont presets per section and stem where missing
    var renameAll = false;  // --names: name the sections again for every song (else only where they have no names)
    var reanalyze = false;  // --reanalyze: analyze again from the exported stems (needs --library for the song files)
    DateTimeOffset? before = null; // --before <time>: only songs analyzed before then
    for (var i = 2; i < args.Length; i++)
    {
        if (args[i] == "--reanalyze") { reanalyze = true; continue; }
        if (args[i] == "--before" && i + 1 < args.Length)
        {
            if (!DateTimeOffset.TryParse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t))
            {
                log.Error($"--before: not a time: {args[i]}");
                return 2;
            }
            before = t;
            continue;
        }
        if (args[i] == "--library" && i + 1 < args.Length) library = Path.GetFullPath(args[++i]);
        else if (args[i] == "--karaoke") forceKaraoke = true;
        else if (args[i] == "--chords") redoChords = true;
        else if (args[i] == "--melody") addMelody = true;
        else if (args[i] == "--notes") addNotes = true;
        else if (args[i] == "--only" && i + 1 < args.Length) only = args[++i];
        else if (args[i] == "--bundle") bundles = true;
        else if (args[i] == "--sounds") addSounds = true;
        else if (args[i] == "--names") renameAll = true;
    }
    if (reanalyze && library is null)
    {
        log.Error("--reanalyze needs --library <dir>: the song files are decoded again.");
        return 2;
    }
    var exporter = new SongExporter(log);
    var bundleCount = 0;
    var reanalyzed = 0;
    var karaokeCount = 0;
    var catalog = Catalog.Load(output);
    var count = 0;
    var chordCount = 0;
    var melodyCount = 0;
    var notesCount = 0;
    var soundCount = 0;
    var namedCount = 0;
    var catalogChanged = false;
    var stopFile = Path.Combine(output, "STOP");
    foreach (var listed in catalog.Entries.Where(e => e.Status == "ok"
                 && (only is null || e.FileName.Contains(only, StringComparison.OrdinalIgnoreCase))
                 && (before is null || e.ProcessedAt < before)).ToList())
    {
        var entry = listed;
        var dir = Path.Combine(output, entry.OutputFolder);
        if (reanalyze)
        {
            if (File.Exists(stopFile)) { log.Info($"STOP file found ({stopFile}); stopping."); break; }
            var source = Path.Combine(library!, entry.FileName);
            if (!File.Exists(source)) { log.Warn($"  not found, not analyzed again: {source}"); continue; }
            log.Info($"===== again: {entry.FileName}");
            var watch = Stopwatch.StartNew();
            try
            {
                var (a, t) = await SongInfo.ReadAsync(source, entry.FileName);
                entry = await AnalyzeIntoFolderAsync(source, entry.FileName, Catalog.Md5Of(source), output, entry.OutputFolder,
                    a, t, reuseStems: true, [], log, watch);
                catalog.Upsert(entry);
                // saved per song: a long run can be stopped (STOP file) without losing what was done
                catalog.SaveJson();
                reanalyzed++;
                log.Info($"  done in {watch.Elapsed:mm\\:ss}");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.Error($"  failed, keeping the earlier analysis: {e.Message}");
            }
        }
        var analysis = Path.Combine(dir, SongExporter.AnalysisFile);
        if (!File.Exists(analysis)) continue;
        var manifest = await ManifestWriter.ReadAsync(analysis);
        var (artist, title) = library is not null && File.Exists(Path.Combine(library, entry.FileName))
            ? await SongInfo.ReadAsync(Path.Combine(library, entry.FileName), entry.FileName)
            : (entry.Artist, entry.Title);
        // chords edited by hand are not recognized again
        if (redoChords && manifest.ChordsVersion != AnalysisManifest.CurrentVersion && manifest.ChordsEdited is null)
        {
            try
            {
                manifest = await RedoChordsAsync(manifest, dir, log);
                await new ManifestWriter(log).WriteAsync(manifest, analysis);
                chordCount++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.Warn($"  chords not redone for {entry.FileName}: {e.Message}");
            }
        }
        var vocals = Path.Combine(dir, SongExporter.StemsFolder, "vocals.wav");
        if (addMelody && manifest.Melody is null && File.Exists(vocals))
        {
            try
            {
                var json = Path.Combine(Path.GetTempPath(), $"blooper-melody-{Guid.NewGuid():N}.json");
                try { manifest = manifest with { Melody = await new MelodyDetector(log).DetectAsync(vocals, manifest.TuningCents, json) }; }
                finally { if (File.Exists(json)) File.Delete(json); }
                await new ManifestWriter(log).WriteAsync(manifest, analysis);
                melodyCount++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.Warn($"  melody not detected for {entry.FileName}: {e.Message}");
            }
        }
        if (addNotes && manifest.InstrumentNotes.Count == 0)
        {
            var waves = NoteTranscriber.Stems
                .Where(s => manifest.Stems.Any(t => t.Stem == s))
                .Select(s => (s, Path.Combine(dir, SongExporter.StemsFolder, s + ".wav"))).Where(x => File.Exists(x.Item2))
                .ToDictionary(x => x.s, x => x.Item2);
            if (waves.Count > 0)
            {
                try
                {
                    var json = Path.Combine(Path.GetTempPath(), $"blooper-notes-{Guid.NewGuid():N}.json");
                    try { manifest = manifest with { InstrumentNotes = await new NoteTranscriber(log).TranscribeAsync(waves, manifest.TuningCents, json) }; }
                    finally { if (File.Exists(json)) File.Delete(json); }
                    manifest = manifest with { Chapters = RiffFinder.Find(manifest.Chapters, manifest.InstrumentNotes) };
                    LogRiffs(manifest, log);
                    await new ManifestWriter(log).WriteAsync(manifest, analysis);
                    notesCount++;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.Warn($"  notes not transcribed for {entry.FileName}: {e.Message}");
                }
            }
        }
        if (addSounds && manifest.SoundFont is null && File.Exists(ToolBootstrap.DefaultSoundFont))
        {
            try
            {
                manifest = await MatchSoundsAsync(manifest, dir, ToolBootstrap.DefaultSoundFont, log);
                await new ManifestWriter(log).WriteAsync(manifest, analysis);
                soundCount++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.Warn($"  sounds not matched for {entry.FileName}: {e.Message}");
            }
        }
        if (renameAll || manifest.Chapters.All(c => c.AutoName is null))
        {
            var named = SectionNamer.Name(manifest, title);
            if (!named.Chapters.Select(c => c.AutoName).SequenceEqual(manifest.Chapters.Select(c => c.AutoName)))
            {
                manifest = named;
                await new ManifestWriter(log).WriteAsync(manifest, analysis);
                namedCount++;
            }
        }
        SongExporter.WriteTabs(manifest, dir, artist, title);
        var karaoke = Path.Combine(dir, SongExporter.KaraokeFile);
        if (forceKaraoke || !File.Exists(karaoke))
        {
            // From the exported stems (relative to analysis.json), undoing their export gain.
            var stems = SongExporter.KaraokeStems(manifest.Stems).Select(p => Path.Combine(dir, p)).Where(File.Exists).ToList();
            if (await exporter.WriteKaraokeAsync(stems, -(manifest.StemExportGainDb ?? 0), karaoke, artist, title)) karaokeCount++;
        }
        var updated = entry with { Key = ChordSheet.KeyName(manifest), Artist = artist, Title = title };
        // the bundle holds analysis.json, artist and title: renew it when one of those changed
        var renamed = updated.Artist != entry.Artist || updated.Title != entry.Title;
        if ((bundles || SongBundle.FindIn(dir) is not null)
            && await SongBundle.EnsureInFolderAsync(dir, artist, title, entry.FileName, entry.Md5,
                library is null ? null : Path.Combine(library, entry.FileName), force: renamed))
            bundleCount++;
        if (updated != entry) { catalog.Upsert(updated); catalogChanged = true; }
        count++;
        if (count % 25 == 0) log.Info($"  {count} songs refreshed");
    }
    // Only when something changed: a refresh of some songs may run beside a library run.
    if (catalogChanged)
    {
        catalog.SaveJson();
        if (!catalog.TrySaveWorkbook(out var error)) log.Warn($"could not write {Catalog.WorkbookFile}: {error}");
    }
    if (reanalyze && !catalog.TrySaveWorkbook(out var workbookError)) log.Warn($"could not write {Catalog.WorkbookFile}: {workbookError}");
    log.Info($"Refreshed {count} songs ({reanalyzed} analyzed again; tabs.txt, tabs.pdf; {karaokeCount} karaoke.mp3 written; chords redone for {chordCount}; melody added to {melodyCount}; notes transcribed for {notesCount}; sounds matched for {soundCount}; sections named in {namedCount}; {bundleCount} bundles packed).");
    return 0;
}

// Redoes chord recognition for an analyzed song from its exported stems and beat grid.
// Only the chords change: key, chapters, confidence and complexity stay as they were.
static async Task<AnalysisManifest> RedoChordsAsync(AnalysisManifest manifest, string dir, IConsoleLogger log)
{
    var stems = Directory.EnumerateFiles(Path.Combine(dir, SongExporter.StemsFolder), "*.wav")
        .ToDictionary(p => Path.GetFileNameWithoutExtension(p), p => p, StringComparer.OrdinalIgnoreCase);
    var beats = manifest.Chapters.SelectMany(c => c.Measures).SelectMany(m => m.Beats)
        .Select(b => b.TotalSeconds).Distinct().Order().ToArray();
    if (beats.Length < 2) throw new InvalidOperationException("no beat grid");

    var temp = Path.Combine(Path.GetTempPath(), "blooper-chords-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temp);
    try
    {
        var beatsJson = Path.Combine(temp, "beats.json");
        await File.WriteAllTextAsync(beatsJson, JsonSerializer.Serialize(new { beats, downbeats = Array.Empty<double>() }));
        var features = await new FeatureExtractor(log).ExtractForChordsAsync(stems, beatsJson, Path.Combine(temp, "features.json"));
        var strong = ChordDetector.StrongBeats(features, manifest.Chapters.SelectMany(c => c.Measures));
        var chords = ChordDetector.AddBassNotes(await new ChordQualityRefiner(log).RefineAsync(ChordDetector.Analyze(features, strongBeats: strong).Spans,
            stems.Where(kv => !kv.Key.Equals("vocals", StringComparison.OrdinalIgnoreCase) && !StemSet.IsDrumPart(kv.Key))
                .Select(kv => kv.Value).ToList(),
            temp), features);
        chords = await new VoicingDetector(log).AddInversionsAsync(chords, stems, temp);
        return manifest with
        {
            Chapters = manifest.Chapters.Select(c => c with { Chords = ChordDetector.Clip(chords, c.Start, c.End) }).ToList(),
            ChordsVersion = AnalysisManifest.CurrentVersion,
        };
    }
    finally
    {
        Directory.Delete(temp, recursive: true);
    }
}

static void CopyDirectory(string from, string to)
{
    foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
    Directory.CreateDirectory(to);
    foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
}

static async Task<int> RunPackAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2 || !Directory.Exists(args[1]))
    {
        log.Error("Usage: blooper pack <song folder | library output folder> [--library <dir>] [--out <file or folder>] [--only <text>]");
        return 2;
    }
    var input = Path.GetFullPath(args[1]);
    string? outPath = null;
    string? only = null;
    string? library = null; // --library <dir>: put each song's original file in its bundle
    for (var i = 2; i < args.Length; i++)
    {
        if (args[i] == "--library" && i + 1 < args.Length) library = Path.GetFullPath(args[++i]);
        else if (args[i] == "--out" && i + 1 < args.Length) outPath = Path.GetFullPath(args[++i]);
        else if (args[i] == "--only" && i + 1 < args.Length) only = args[++i];
    }

    async Task Pack(string songDir, string bundle, string artist, string title, string? file, string? md5)
    {
        var info = await SongBundle.PackAsync(songDir, bundle, artist, title, file, md5,
            library is not null && file is not null ? Path.Combine(library, file) : null);
        var before = Directory.EnumerateFiles(songDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        log.Info($"  {bundle}: {info.Stems.Count} stems, {new FileInfo(bundle).Length / 1e6:F0} MB (song folder {before / 1e6:F0} MB)");
    }

    if (File.Exists(Path.Combine(input, SongExporter.AnalysisFile)))
    {
        // one song: artist and title from the library catalog above it, else from the folder name
        CatalogEntry? entry = null;
        for (var dir = Path.GetDirectoryName(input); dir is not null && entry is null; dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, "catalog.json")))
                entry = Catalog.Load(dir).Entries.FirstOrDefault(e =>
                    Path.GetFullPath(Path.Combine(dir, e.OutputFolder)).Equals(input, StringComparison.OrdinalIgnoreCase));
        var (artist, title) = entry is not null ? (entry.Artist, entry.Title) : SongInfo.FromFileName(Path.GetFileName(input) + ".mp3");
        var bundle = outPath is null ? input + SongBundle.Extension
            : Directory.Exists(outPath) ? Path.Combine(outPath, Path.GetFileName(input) + SongBundle.Extension) : outPath;
        await Pack(input, bundle, artist, title, entry?.FileName, entry?.Md5);
        return 0;
    }
    if (!File.Exists(Path.Combine(input, "catalog.json")))
    {
        log.Error("Give a song folder (with analysis.json) or a library output folder (with catalog.json).");
        return 2;
    }
    var count = 0;
    foreach (var e in Catalog.Load(input).Entries.Where(e => e.Status == "ok"
                 && (only is null || e.FileName.Contains(only, StringComparison.OrdinalIgnoreCase))))
    {
        var songDir = Path.Combine(input, e.OutputFolder);
        if (!File.Exists(Path.Combine(songDir, SongExporter.AnalysisFile))) continue;
        try
        {
            if (outPath is null)
            {
                // into each song folder, as the library run does
                if (await SongBundle.EnsureInFolderAsync(songDir, e.Artist, e.Title, e.FileName, e.Md5,
                        library is null ? null : Path.Combine(library, e.FileName))) count++;
                if (count > 0 && count % 25 == 0) log.Info($"  {count} songs packed");
                continue;
            }
            var bundle = Path.Combine(outPath, e.OutputFolder + SongBundle.Extension);
            if (File.Exists(bundle) && File.GetLastWriteTimeUtc(bundle) >= File.GetLastWriteTimeUtc(Path.Combine(songDir, SongExporter.AnalysisFile)))
                continue; // up to date
            await Pack(songDir, bundle, e.Artist, e.Title, e.FileName, e.Md5);
            count++;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { log.Warn($"  not packed: {e.FileName}: {ex.Message}"); }
    }
    log.Info($"Packed {count} songs into {outPath ?? "their song folders"}.");
    return 0;
}

static async Task<int> RunUnpackAsync(string[] args, IConsoleLogger log)
{
    if (args.Length < 2 || !File.Exists(args[1]))
    {
        log.Error("Usage: blooper unpack <file.bloop> [--out <folder>]");
        return 2;
    }
    var bundle = Path.GetFullPath(args[1]);
    var outDir = args.Length > 3 && args[2] == "--out" ? Path.GetFullPath(args[3])
        : Path.Combine(Path.GetDirectoryName(bundle)!, Path.GetFileNameWithoutExtension(bundle));
    var info = await SongBundle.UnpackAsync(bundle, outDir, log);
    log.Info($"Unpacked {info.Artist} - {info.Title} into {outDir}: analysis.json, {info.Stems.Count} stems, " +
             "lyrics.txt, tabs.txt, tabs PDFs, karaoke.mp3.");
    return 0;
}

static int RunReorganize(string[] args, IConsoleLogger log)
{
    if (args.Length < 2 || !File.Exists(Path.Combine(args[1], "catalog.json")))
    {
        log.Error("Usage: blooper reorganize <library output folder> [--dry-run]");
        return 2;
    }
    var output = Path.GetFullPath(args[1]);
    var dryRun = args.Contains("--dry-run");
    var work = Path.Combine(output, ".work");
    if (Directory.Exists(work) && Directory.EnumerateDirectories(work).Any())
    {
        log.Error($"A library run seems to be busy ({work} is not empty): create {Path.Combine(output, "STOP")} and wait for it to stop.");
        return 1;
    }
    // Literal paths (\\?\): Windows otherwise drops trailing spaces, and old folder names can end in one.
    // The catalog may have such a name trimmed: find the folder on disk segment by segment.
    string? OnDisk(string relative)
    {
        var path = @"\\?\" + output.TrimEnd('\\');
        foreach (var segment in relative.Split('\\', '/'))
        {
            var exact = path + "\\" + segment;
            if (Directory.Exists(exact)) { path = exact; continue; }
            var match = Directory.Exists(path) ? Directory.EnumerateDirectories(path)
                .FirstOrDefault(d => Path.GetFileName(d).Trim().Equals(segment.Trim(), StringComparison.OrdinalIgnoreCase)) : null;
            if (match is null) return null;
            path = match;
        }
        return path;
    }
    var catalog = Catalog.Load(output);
    var songs = catalog.Entries
        .Where(e => e.Status == "ok" && e.OutputFolder.Length > 0 && OnDisk(e.OutputFolder) is not null)
        .OrderBy(e => e.ProcessedAt).ThenBy(e => e.FileName, StringComparer.OrdinalIgnoreCase).ToList();

    // one folder per artist, named after its most common spelling; then <artist>\<title> per song
    var artistFolders = songs.GroupBy(e => SongLayout.ArtistKey(e.Artist))
        .ToDictionary(g => g.Key, g => SongLayout.FolderName(SongLayout.PreferredSpelling(g.Select(e => e.Artist)), "Unknown artist"));
    var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var plan = new List<(CatalogEntry Entry, string Old, string New)>();
    foreach (var e in songs)
    {
        var folder = SongLayout.SongFolder(e.Artist, e.Title, e.FileName, artistFolders, assigned.Contains);
        assigned.Add(folder);
        plan.Add((e, e.OutputFolder, folder));
    }
    var moves = plan.Where(m => !m.Old.Equals(m.New, StringComparison.Ordinal)).ToList();
    log.Info($"{songs.Count} songs in {artistFolders.Count} artist folders; {moves.Count} song folders move.");
    foreach (var m in moves.Take(dryRun ? int.MaxValue : 5)) log.Info($"  {m.Old} -> {m.New}");
    if (dryRun) return 0;

    var journal = Path.Combine(output, $"reorganize-{DateTime.Now:yyyyMMdd-HHmmss}.json");
    File.WriteAllText(journal, JsonSerializer.Serialize(moves.Select(m => new { m.Entry.FileName, m.Old, m.New }),
        new JsonSerializerOptions { WriteIndented = true }));
    var staging = Path.Combine(output, ".reorganize");
    Directory.CreateDirectory(staging);
    for (var i = 0; i < moves.Count; i++)
        Directory.Move(OnDisk(moves[i].Old)!, Path.Combine(staging, i.ToString(CultureInfo.InvariantCulture)));
    for (var i = 0; i < moves.Count; i++)
    {
        var (entry, _, folder) = moves[i];
        var target = Path.Combine(output, folder);
        if (Directory.Exists(target) && !Directory.EnumerateFileSystemEntries(target).Any()) Directory.Delete(target);
        for (var n = 2; Directory.Exists(target); n++)  // a leftover folder with files has the name
        {
            folder = $"{moves[i].New} ({n})";
            target = Path.Combine(output, folder);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(Path.Combine(staging, i.ToString(CultureInfo.InvariantCulture)), target);
        catalog.Upsert(entry with { OutputFolder = folder });
    }
    catalog.SaveJson();
    if (!catalog.TrySaveWorkbook(out var error)) log.Warn($"could not write {Catalog.WorkbookFile} ({error}); the next run rewrites it.");

    // bundles carry artist - title in their name: rename those whose folder moved
    foreach (var e in catalog.Entries.Where(e => e.Status == "ok" && e.OutputFolder.Length > 0))
    {
        var dir = Path.Combine(output, e.OutputFolder);
        if (SongBundle.FindIn(dir) is { } bundle && SongBundle.PathIn(dir, e.Artist, e.Title) is var wanted
            && !bundle.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            File.Move(bundle, wanted);
    }

    // remove empty folders, deepest first (not the output root or .work)
    var removed = 0;
    foreach (var dir in Directory.EnumerateDirectories(output, "*", SearchOption.AllDirectories)
                 .OrderByDescending(d => d.Length).ToList())
    {
        if (dir.Equals(work, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(@"\\?\" + dir)) continue;
        var literal = @"\\?\" + dir;
        if (!Directory.EnumerateFileSystemEntries(literal).Any()) { Directory.Delete(literal); removed++; }
    }
    var songDirs = new HashSet<string>(catalog.Entries.Where(e => e.Status == "ok" && e.OutputFolder.Length > 0)
        .Select(e => Path.GetFullPath(Path.Combine(output, e.OutputFolder))), StringComparer.OrdinalIgnoreCase);
    var leftovers = Directory.EnumerateDirectories(output, "*", SearchOption.AllDirectories)
        .Where(d => !d.StartsWith(work, StringComparison.OrdinalIgnoreCase)
                    && !songDirs.Any(s => s.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || s.Equals(d, StringComparison.OrdinalIgnoreCase))
                    && !songDirs.Any(s => d.StartsWith(s + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        .ToList();
    log.Info($"Moved {moves.Count} song folders, removed {removed} empty folders; journal: {journal}");
    foreach (var d in leftovers) log.Warn($"  not a song folder and not empty, left as it is: {Path.GetRelativePath(output, d)}");
    return 0;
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
          blooper library <queue> --library <dir> --out <dir> [--max <n>] [--min-free-gb <n>] [analyze options]
                                                  Analyze the songs listed in <queue> (paths relative to
                                                  --library, one per line, in order) into <out>\<Artist>\<Title>,
                                                  with catalog.json and songs.xlsx; each song folder also gets
                                                  <Artist> - <Title>.bloop (see pack).
                                                  Resumes where it left off; create <out>\STOP to stop.
                                                  Stops when the output drive has less than --min-free-gb
                                                  free (default 100).
          blooper refresh <out> [--library <dir>] [--karaoke]
                                                  Rewrite tabs.txt and tabs.pdf of every analyzed song, and
                                                  karaoke.mp3 where missing (--karaoke: all). --library re-reads
                                                  artist and title. Not while a library run uses <out>.
                                                  --chords, --melody, --notes (instrument notes), --sounds: add
                                                  or redo those where missing or older. Sections get names
                                                  (Intro, Verse 1, Chorus 2, Bridge...) where they have none;
                                                  --names: name them again for every song.
          blooper sections <song folder|file.bloop> [--write]
                                                  Show the section names the analyzer gives (from the lyrics,
                                                  repeats and order); --write stores them.
          blooper pack <song folder> [--library <dir>] [--out <file>]
                                                  Bundle a song folder into one .bloop file (ZIP: bundle.json,
                                                  analysis.json, Opus stems, and with --library the
                                                  original song file); default <folder>.bloop.
          blooper pack <out> [--library <dir>] [--out <dir>] [--only <text>]
                                                  Bundle every analyzed song of a library output folder: into
                                                  each song folder (<Artist> - <Title>.bloop, as `library` does), or with
                                                  --out into a separate tree. Skips up-to-date bundles (with
                                                  --library: unless they lack the song file); bundles in an
                                                  older format are packed again.
          blooper import <song file> --out <dir>  Analyze one song into a library folder (<dir>\<Artist>\<Title>,
                                                  with its .bloop); prints BUNDLE: <path>. The player uses it.
          blooper reanalyze <file.bloop> [--separate-again]
                                                  Analyze a song again from its bundle alone (its song file and
                                                  stems); a bundle in a song folder redoes the folder in place.
          blooper reorganize <out> [--dry-run]    Move every song folder to <Artist>\<Title> (one folder per
                                                  artist, spellings merged), rename bundles, remove empty folders.
                                                  Writes a journal of the moves. Not while a library run is busy.
          blooper unpack <file.bloop> [--out <dir>]
                                                  Restore analysis.json and the WAV stems (checked bit for bit)
                                                  and rebuild lyrics.txt, the tabs and karaoke.mp3.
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
