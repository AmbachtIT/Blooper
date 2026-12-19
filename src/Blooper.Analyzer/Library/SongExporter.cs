using System.Globalization;
using Blooper.Analyzer.Pipeline;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Library;

/// <summary>
/// Writes one analyzed song to its output folder: analysis.json, the stems worth keeping
/// (16-bit WAV), lyrics.txt, tabs.txt and tabs.pdf, and karaoke.mp3 (every stem but the vocals).
/// </summary>
public sealed class SongExporter
{
    /// <summary>A stem is exported when it is active (within 30 dB of the mix's loudest
    /// 50 ms) for at least this many seconds...</summary>
    public const double MinActiveSeconds = 6;

    /// <summary>...and for at least this share of the song.</summary>
    public const double MinActiveShare = 0.03;

    public const string AnalysisFile = "analysis.json";
    public const string LyricsFile = "lyrics.txt";
    public const string TabsFile = "tabs.txt";
    public const string TabsPdfFile = "tabs.pdf";
    public const string TabsInCPdfFile = "tabs-in-c.pdf";
    public const string TabsRomanPdfFile = "tabs-roman.pdf";
    public const string KaraokeFile = "karaoke.mp3";

    /// <summary>Peak level of karaoke.mp3 at most (dBFS), leaving room for MP3 overshoot.</summary>
    public const double KaraokePeakDb = -1;
    public const string StemsFolder = "stems";

    private readonly IConsoleLogger _log;

    public SongExporter(IConsoleLogger log) => _log = log;

    public static bool IsWorthExporting(Track stem, TimeSpan songDuration)
        => stem.ActiveSeconds is { } active
           && active >= Math.Max(MinActiveSeconds, MinActiveShare * songDuration.TotalSeconds);

    public async Task<IReadOnlyList<string>> ExportAsync(
        AnalysisManifest manifest, string outputDir, string artist, string title, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDir);
        var stemsDir = Path.Combine(outputDir, StemsFolder);
        if (Directory.Exists(stemsDir)) Directory.Delete(stemsDir, recursive: true);
        Directory.CreateDirectory(stemsDir);

        var keep = manifest.Stems.Where(s => IsWorthExporting(s, manifest.Source.Duration)).ToList();

        // One gain for all stems, so they still add up to (a quieter copy of) the mix.
        var peak = keep.Select(s => WavLevel.PeakSample(s.Wave.Path)).DefaultIfEmpty(0).Max();
        var gainDb = peak > 0.999 ? 20 * Math.Log10(0.999 / peak) : 0;

        var exported = new Dictionary<string, WaveFile>();
        foreach (var stem in keep)
        {
            var target = Path.Combine(stemsDir, stem.Stem + ".wav");
            List<string> args = ["-v", "error", "-y", "-i", stem.Wave.Path];
            if (gainDb < 0) args.AddRange(["-af", string.Create(CultureInfo.InvariantCulture, $"volume={gainDb:F2}dB")]);
            args.AddRange(["-c:a", "pcm_s16le", target]);
            var result = await ProcessRunner.RunAsync("ffmpeg", args, ct: ct);
            if (!result.Succeeded)
                throw new InvalidOperationException($"ffmpeg failed exporting {stem.Stem}: {result.Stderr}");
            exported[stem.Stem] = stem.Wave with { Path = $"{StemsFolder}/{stem.Stem}.wav" };
        }
        _log.Info($"  exported {exported.Count} stems ({string.Join(", ", exported.Keys)})" +
                  (gainDb < 0 ? string.Create(CultureInfo.InvariantCulture, $", gain {gainDb:F1} dB to avoid clipping") : ""));

        var portable = Portable(manifest, exported, gainDb);
        await new ManifestWriter(_log).WriteAsync(portable, Path.Combine(outputDir, AnalysisFile), ct);
        await File.WriteAllTextAsync(Path.Combine(outputDir, LyricsFile), ChordSheet.LyricsText(manifest.Lyrics), ct);
        WriteTabs(manifest, outputDir, artist, title);

        // From the full-resolution stems, all of them (also those too quiet to export).
        var karaoke = await WriteKaraokeAsync(KaraokeStems(manifest.Stems), 0, Path.Combine(outputDir, KaraokeFile), artist, title, ct);
        if (karaoke) _log.Info("  wrote karaoke.mp3 (all stems but the vocals)");
        return exported.Keys.ToList();
    }

    /// <summary>
    /// tabs.txt and tabs.pdf, plus tabs-in-c.pdf (transposed to C major / A minor) unless the song
    /// is in one of those already, and tabs-roman.pdf (chords as Roman numerals) when the key is known.
    /// </summary>
    public static void WriteTabs(AnalysisManifest manifest, string outputDir, string artist, string title)
    {
        var lines = ChordSheet.Lines(manifest, artist, title);
        File.WriteAllLines(Path.Combine(outputDir, TabsFile), lines.Select(l => l.Text));
        TabsPdf.Write(lines, $"{artist} - {title}", Path.Combine(outputDir, TabsPdfFile));

        var whiteKeys = Path.Combine(outputDir, TabsInCPdfFile);
        if (ChordSheet.WhiteKeyLines(manifest, artist, title) is { } moved)
            TabsPdf.Write(moved, moved[0].Text, whiteKeys);
        else if (File.Exists(whiteKeys))
            File.Delete(whiteKeys);

        var romanPdf = Path.Combine(outputDir, TabsRomanPdfFile);
        if (ChordSheet.RomanLines(manifest, artist, title) is { } roman)
            TabsPdf.Write(roman, roman[0].Text, romanPdf);
        else if (File.Exists(romanPdf))
            File.Delete(romanPdf);
    }

    /// <summary>The stems that make up the song without its vocals: drum parts are inside "drums" already.</summary>
    public static IReadOnlyList<string> KaraokeStems(IEnumerable<Track> stems)
        => stems.Where(s => !s.Stem.Equals("vocals", StringComparison.OrdinalIgnoreCase) && !StemSet.IsDrumPart(s.Stem))
                .Select(s => s.Wave.Path).ToList();

    /// <summary>
    /// Sums the stems into a 320 kbps MP3. <paramref name="gainDb"/> undoes a gain the stems
    /// were exported with, so the result is as loud as the original song; it is turned down
    /// only as far as needed to stay below <see cref="KaraokePeakDb"/>. False if there is
    /// nothing to mix (an a cappella song).
    /// </summary>
    public async Task<bool> WriteKaraokeAsync(IReadOnlyList<string> stems, double gainDb, string target,
        string artist, string title, CancellationToken ct = default)
    {
        if (stems.Count == 0) return false;
        var sum = target + ".sum.wav";
        try
        {
            List<string> args = ["-v", "error", "-y"];
            foreach (var stem in stems) args.AddRange(["-i", stem]);
            var mix = stems.Count == 1 ? "[0:a]anull" : $"{string.Concat(stems.Select((_, i) => $"[{i}:a]"))}amix=inputs={stems.Count}:normalize=0:duration=longest";
            args.AddRange(["-filter_complex", mix + string.Create(CultureInfo.InvariantCulture, $",volume={gainDb:F2}dB[out]"),
                           "-map", "[out]", "-c:a", "pcm_f32le", sum]);
            var result = await ProcessRunner.RunAsync("ffmpeg", args, ct: ct);
            if (!result.Succeeded) throw new InvalidOperationException($"ffmpeg failed mixing the karaoke track: {result.Stderr}");

            var peakDb = 20 * Math.Log10(Math.Max(WavLevel.PeakSample(sum), 1e-9));
            var trimDb = Math.Min(0, KaraokePeakDb - peakDb);
            result = await ProcessRunner.RunAsync("ffmpeg",
            [
                "-v", "error", "-y", "-i", sum,
                "-af", string.Create(CultureInfo.InvariantCulture, $"volume={trimDb:F2}dB"),
                "-c:a", "libmp3lame", "-b:a", "320k", "-id3v2_version", "3",
                "-metadata", $"artist={artist}", "-metadata", $"title={title} (karaoke)",
                "-metadata", "comment=Blooper: all stems but the vocals", target,
            ], ct: ct);
            if (!result.Succeeded) throw new InvalidOperationException($"ffmpeg failed encoding karaoke.mp3: {result.Stderr}");
            return true;
        }
        finally
        {
            if (File.Exists(sum)) File.Delete(sum);
        }
    }

    /// <summary>
    /// The manifest with paths that stay valid after the work folder is deleted: stems
    /// point at the exported files (relative to analysis.json), chapter tracks at the same
    /// files (a chapter is the stem between its Start and End), and audible stems that
    /// weren't exported are listed in NotExportedStems.
    /// </summary>
    internal static AnalysisManifest Portable(AnalysisManifest manifest, IReadOnlyDictionary<string, WaveFile> exported, double gainDb)
    {
        var chapters = manifest.Chapters.Select(ch => ch with
        {
            Tracks = ch.Tracks
                .Where(t => exported.ContainsKey(t.Stem))
                .Select(t => t with { Wave = exported[t.Stem] })
                .ToList(),
        }).ToList();

        var lyrics = manifest.Lyrics;
        if (lyrics is not null && lyrics.Origin == LyricsOrigin.Transcribed)
            lyrics = lyrics with { SourcePath = exported.ContainsKey("vocals") ? $"{StemsFolder}/vocals.wav" : "vocals" };

        return manifest with
        {
            Chapters = chapters,
            Stems = manifest.Stems.Where(s => exported.ContainsKey(s.Stem)).Select(s => s with { Wave = exported[s.Stem] }).ToList(),
            NotExportedStems = manifest.Stems.Where(s => !exported.ContainsKey(s.Stem)).Select(s => s.Stem).ToList(),
            Lyrics = lyrics,
            StemExportGainDb = Math.Round(gainDb, 2),
        };
    }
}
