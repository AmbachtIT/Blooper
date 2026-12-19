using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blooper.Analyzer.Pipeline;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Library;

/// <summary>A stem in a bundle: its name, its file in the bundle and the MD5 of its 16-bit PCM samples.</summary>
public sealed record BundleStem(string Name, string File, string PcmMd5);

/// <summary>bundle.json: what the bundle holds and for which song.</summary>
public sealed record BundleInfo(
    string Format, int Version, string Artist, string Title, string? SourceFile, string? SourceMd5,
    string? AnalyzerVersion, string? ChordsVersion, DateTimeOffset CreatedAt, IReadOnlyList<BundleStem> Stems);

/// <summary>
/// A song bundle (.bloop): one file with everything needed to rebuild a song's output folder.
/// It is a ZIP archive with
/// <list type="bullet">
/// <item>bundle.json: format and version, artist, title, source file and MD5, analyzer and chord versions, and per stem the MD5 of its samples;</item>
/// <item>analysis.json: the analysis as written to the song folder (stem paths stems/&lt;name&gt;.wav);</item>
/// <item>stems/&lt;name&gt;.flac: the exported stems, losslessly compressed (the 16-bit samples come back bit for bit).</item>
/// </list>
/// The other files are derived: lyrics.txt and the chord sheets (tabs.txt, tabs.pdf, tabs-in-c.pdf,
/// tabs-roman.pdf) from the analysis, karaoke.mp3 from the stems, so <see cref="UnpackAsync"/> rebuilds
/// them. The karaoke mix is then made from the exported stems; the one written by the analysis also
/// had stems too quiet to export, so the two can differ very slightly.
/// </summary>
public static partial class SongBundle
{
    public const string Extension = ".bloop";
    public const string FormatName = "blooper-song-bundle";
    public const int FormatVersion = 1;
    public const string InfoEntry = "bundle.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [GeneratedRegex(@"^[A-Za-z0-9_\-]+$")]
    private static partial Regex StemName();

    /// <summary>Packs a song folder (analysis.json and stems/*.wav) into <paramref name="bundlePath"/>.</summary>
    public static async Task<BundleInfo> PackAsync(string songDir, string bundlePath, string artist, string title,
        string? sourceFile, string? sourceMd5, CancellationToken ct = default)
    {
        var analysisPath = Path.Combine(songDir, SongExporter.AnalysisFile);
        var manifest = await ManifestWriter.ReadAsync(analysisPath, ct);
        var wavs = Directory.Exists(Path.Combine(songDir, SongExporter.StemsFolder))
            ? Directory.GetFiles(Path.Combine(songDir, SongExporter.StemsFolder), "*.wav").Order(StringComparer.Ordinal).ToList()
            : [];

        var temp = Path.Combine(Path.GetTempPath(), "blooper-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var stems = new List<BundleStem>();
            foreach (var wav in wavs)
            {
                var name = Path.GetFileNameWithoutExtension(wav);
                if (!StemName().IsMatch(name)) throw new InvalidOperationException($"unexpected stem file name: {wav}");
                var flac = Path.Combine(temp, name + ".flac");
                await RunFfmpegAsync(["-v", "error", "-y", "-i", wav, "-c:a", "flac", "-compression_level", "8", flac], ct);
                stems.Add(new BundleStem(name, $"{SongExporter.StemsFolder}/{name}.flac", await PcmMd5Async(wav, ct)));
            }
            var info = new BundleInfo(FormatName, FormatVersion, artist, title, sourceFile, sourceMd5,
                manifest.AnalyzerVersion, manifest.ChordsVersion ?? manifest.AnalyzerVersion, DateTimeOffset.Now, stems);

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(bundlePath))!);
            var partial = bundlePath + ".partial";
            await using (var stream = File.Create(partial))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                await using (var entry = zip.CreateEntry(InfoEntry, CompressionLevel.Optimal).Open())
                    await JsonSerializer.SerializeAsync(entry, info, Json, ct);
                zip.CreateEntryFromFile(analysisPath, SongExporter.AnalysisFile, CompressionLevel.Optimal);
                foreach (var stem in stems)  // FLAC is compressed already
                    zip.CreateEntryFromFile(Path.Combine(temp, stem.Name + ".flac"), stem.File, CompressionLevel.NoCompression);
            }
            File.Move(partial, bundlePath, overwrite: true);
            return info;
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>Reads bundle.json from a bundle.</summary>
    public static BundleInfo ReadInfo(ZipArchive zip)
    {
        var entry = zip.GetEntry(InfoEntry) ?? throw new InvalidDataException($"not a song bundle: no {InfoEntry}");
        using var stream = entry.Open();
        var info = JsonSerializer.Deserialize<BundleInfo>(stream, Json) ?? throw new InvalidDataException($"empty {InfoEntry}");
        Validate(info);
        return info;
    }

    /// <summary>Checks the format and that every stem entry is a plain stems/&lt;name&gt;.flac (no paths out of the folder).</summary>
    internal static void Validate(BundleInfo info)
    {
        if (info.Format != FormatName) throw new InvalidDataException($"not a song bundle (format {info.Format})");
        if (info.Version > FormatVersion)
            throw new InvalidDataException($"bundle format version {info.Version} is newer than this Blooper understands ({FormatVersion})");
        foreach (var stem in info.Stems)
            if (!StemName().IsMatch(stem.Name) || stem.File != $"{SongExporter.StemsFolder}/{stem.Name}.flac")
                throw new InvalidDataException($"unexpected stem entry in bundle: {stem.Name} ({stem.File})");
    }

    /// <summary>
    /// Unpacks a bundle into <paramref name="outputDir"/>: analysis.json and stems/*.wav (checked
    /// against their MD5), then rebuilds lyrics.txt, the chord sheets and karaoke.mp3.
    /// </summary>
    public static async Task<BundleInfo> UnpackAsync(string bundlePath, string outputDir, IConsoleLogger log, CancellationToken ct = default)
    {
        using var zip = ZipFile.OpenRead(bundlePath);
        var info = ReadInfo(zip);
        var analysisEntry = zip.GetEntry(SongExporter.AnalysisFile) ?? throw new InvalidDataException("bundle has no analysis.json");
        Directory.CreateDirectory(outputDir);
        var stemsDir = Path.Combine(outputDir, SongExporter.StemsFolder);
        Directory.CreateDirectory(stemsDir);
        var analysisPath = Path.Combine(outputDir, SongExporter.AnalysisFile);
        analysisEntry.ExtractToFile(analysisPath, overwrite: true);

        foreach (var stem in info.Stems)
        {
            var entry = zip.GetEntry(stem.File) ?? throw new InvalidDataException($"bundle lacks {stem.File}");
            var flac = Path.Combine(stemsDir, stem.Name + ".flac");
            var wav = Path.Combine(stemsDir, stem.Name + ".wav");
            entry.ExtractToFile(flac, overwrite: true);
            try { await RunFfmpegAsync(["-v", "error", "-y", "-i", flac, "-c:a", "pcm_s16le", wav], ct); }
            finally { File.Delete(flac); }
            if (await PcmMd5Async(wav, ct) != stem.PcmMd5)
                throw new InvalidDataException($"stem {stem.Name} does not match its checksum: the bundle is damaged");
        }

        var manifest = await ManifestWriter.ReadAsync(analysisPath, ct);
        await File.WriteAllTextAsync(Path.Combine(outputDir, SongExporter.LyricsFile), ChordSheet.LyricsText(manifest.Lyrics), ct);
        SongExporter.WriteTabs(manifest, outputDir, info.Artist, info.Title);
        var karaokeStems = SongExporter.KaraokeStems(manifest.Stems).Select(p => Path.Combine(outputDir, p)).Where(File.Exists).ToList();
        await new SongExporter(log).WriteKaraokeAsync(karaokeStems, -(manifest.StemExportGainDb ?? 0),
            Path.Combine(outputDir, SongExporter.KaraokeFile), info.Artist, info.Title, ct);
        return info;
    }

    private static async Task RunFfmpegAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync("ffmpeg", args, ct: ct);
        if (!result.Succeeded) throw new InvalidOperationException($"ffmpeg failed: {result.Stderr}");
    }

    /// <summary>MD5 of the decoded 16-bit samples (ffmpeg's md5 muxer), the same for the WAV and its FLAC.</summary>
    private static async Task<string> PcmMd5Async(string path, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync("ffmpeg", ["-v", "error", "-i", path, "-map", "0:a", "-c:a", "pcm_s16le", "-f", "md5", "-"], ct: ct);
        var line = result.Stdout.Trim();
        if (!result.Succeeded || !line.StartsWith("MD5=", StringComparison.Ordinal))
            throw new InvalidOperationException($"ffmpeg could not checksum {path}: {result.Stderr}");
        return line[4..].ToLower(CultureInfo.InvariantCulture);
    }
}
