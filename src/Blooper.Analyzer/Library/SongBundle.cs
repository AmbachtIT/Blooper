using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blooper.Analyzer.Pipeline;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Library;

/// <summary>
/// A stem in a bundle: its name and its file in the bundle. A FLAC stem (format 1) has the MD5 of
/// its 16-bit PCM samples, an Opus stem (format 2) the MD5 of its file and the sample rate the
/// stem had (Opus decodes at 48 kHz).
/// </summary>
public sealed record BundleStem(string Name, string File, string? PcmMd5, string? FileMd5 = null, int? SampleRate = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Lossy => File.EndsWith(SongBundle.OpusExtension, StringComparison.Ordinal);

    /// <summary>A key for this stem's audio: the same in every bundle that holds the same stem.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AudioKey => PcmMd5 ?? FileMd5 ?? throw new InvalidDataException($"stem {Name} has no checksum");
}

/// <summary>bundle.json: what the bundle holds and for which song.</summary>
public sealed record BundleInfo(
    string Format, int Version, string Artist, string Title, string? SourceFile, string? SourceMd5,
    string? AnalyzerVersion, string? ChordsVersion, DateTimeOffset CreatedAt, IReadOnlyList<BundleStem> Stems,
    string? SourceEntry = null);

/// <summary>
/// A song bundle (.bloop): one file with everything needed to rebuild a song's output folder.
/// It is a ZIP archive with
/// <list type="bullet">
/// <item>bundle.json: format and version, artist, title, source file and MD5, analyzer and chord versions, and per stem the MD5 of its samples;</item>
/// <item>analysis.json: the analysis as written to the song folder (stem paths stems/&lt;name&gt;.wav);</item>
/// <item>stems/&lt;name&gt;.opus: the exported stems as Opus (format 2: 128 kbps, the drum parts 64 kbps;
/// about a quarter of FLAC). Format 1 bundles have stems/&lt;name&gt;.flac, lossless; both are read.
/// The stems are for playing along: re-analysis separates again from the original file.</item>
/// <item>source/&lt;file&gt;: optional, the original song file byte for byte (its MD5 is SourceMd5), so the
/// song can be analyzed again from the bundle alone. bundle.json names it (SourceEntry); bundles
/// made before it was added lack it, and readers that do not know it ignore it, so the format
/// version stays 1.</item>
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
    public const int FormatVersion = 2;
    public const string OpusExtension = ".opus";

    /// <summary>Opus bit rate of a stem: the drum parts (kick, snare...) are heard only within the drums.</summary>
    internal static int OpusKbps(string stem) => stem.StartsWith("drums_", StringComparison.Ordinal) ? 64 : 128;
    public const string InfoEntry = "bundle.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    [GeneratedRegex(@"^[A-Za-z0-9_\-]+$")]
    private static partial Regex StemName();

    public const string SourceFolder = "source";

    [GeneratedRegex(@"^source/[A-Za-z0-9 _\-().,&'+]+\.[A-Za-z0-9]{1,5}$")]
    private static partial Regex SourceEntryName();

    /// <summary>The bundle entry for a source file: source/ and its name with unusual characters replaced.</summary>
    internal static string SourceEntryFor(string sourcePath)
    {
        var name = Path.GetFileNameWithoutExtension(sourcePath);
        var clean = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || " _-().,&'+".Contains(c) ? c : '_').ToArray()).Trim();
        var ext = new string(Path.GetExtension(sourcePath).Where(char.IsAsciiLetterOrDigit).Take(5).ToArray());
        return $"{SourceFolder}/{(clean.Length == 0 || clean.StartsWith('.') ? "song" : clean)}.{(ext.Length == 0 ? "audio" : ext)}";
    }

    /// <summary>
    /// Packs a song folder (analysis.json and stems/*.wav) into <paramref name="bundlePath"/>, with
    /// the original song file when <paramref name="sourcePath"/> is given and exists.
    /// </summary>
    public static async Task<BundleInfo> PackAsync(string songDir, string bundlePath, string artist, string title,
        string? sourceFile, string? sourceMd5, string? sourcePath = null, CancellationToken ct = default)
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
                var opus = Path.Combine(temp, name + OpusExtension);
                await RunFfmpegAsync(["-v", "error", "-y", "-i", wav, "-c:a", "libopus", "-b:a", $"{OpusKbps(name)}k", "-vbr", "on",
                    "-application", "audio", "-map_metadata", "-1", opus], ct);
                stems.Add(new BundleStem(name, $"{SongExporter.StemsFolder}/{name}{OpusExtension}", null, Catalog.Md5Of(opus), WavSampleRate(wav)));
            }
            var source = sourcePath is not null && File.Exists(sourcePath) ? sourcePath : null;
            if (source is not null) sourceMd5 ??= Catalog.Md5Of(source);
            var info = new BundleInfo(FormatName, FormatVersion, artist, title, sourceFile, sourceMd5,
                manifest.AnalyzerVersion, manifest.ChordsVersion ?? manifest.AnalyzerVersion, DateTimeOffset.Now, stems,
                source is null ? null : SourceEntryFor(source));

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(bundlePath))!);
            var partial = bundlePath + ".partial";
            await using (var stream = File.Create(partial))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                await using (var entry = zip.CreateEntry(InfoEntry, CompressionLevel.Optimal).Open())
                    await JsonSerializer.SerializeAsync(entry, info, Json, ct);
                zip.CreateEntryFromFile(analysisPath, SongExporter.AnalysisFile, CompressionLevel.Optimal);
                foreach (var stem in stems)  // Opus is compressed already
                    zip.CreateEntryFromFile(Path.Combine(temp, stem.Name + OpusExtension), stem.File, CompressionLevel.NoCompression);
                if (source is not null)  // as it is; only uncompressed audio is worth compressing
                    zip.CreateEntryFromFile(source, info.SourceEntry!,
                        Path.GetExtension(source).ToLowerInvariant() is ".wav" or ".aif" or ".aiff" ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
            }
            File.Move(partial, bundlePath, overwrite: true);
            return info;
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>The bundle inside a song folder: &lt;artist&gt; - &lt;title&gt;.bloop ("Cranberries - Zombie.bloop").</summary>
    public static string PathIn(string songDir, string artist, string title)
        => Path.Combine(Path.GetFullPath(songDir),
            $"{SongLayout.FolderName(artist, "Unknown artist")} - {SongLayout.FolderName(title, "Untitled")}{Extension}");

    /// <summary>The bundle in a song folder, whatever its name, or null.</summary>
    public static string? FindIn(string songDir)
        => Directory.Exists(songDir) ? Directory.GetFiles(songDir, "*" + Extension).FirstOrDefault() : null;

    /// <summary>
    /// Packs a song folder into its own bundle (<see cref="PathIn"/>) unless that is newer than its
    /// analysis.json already (or <paramref name="force"/>). Another .bloop there is renamed when it
    /// is the only one (the folder was moved), else removed (a copy from another folder). True when it packed.
    /// </summary>
    public static async Task<bool> EnsureInFolderAsync(string songDir, string artist, string title,
        string? sourceFile, string? sourceMd5, string? sourcePath = null, bool force = false, CancellationToken ct = default)
    {
        var bundle = PathIn(songDir, artist, title);
        var others = Directory.GetFiles(songDir, "*" + Extension)
            .Where(o => !string.Equals(Path.GetFullPath(o), bundle, StringComparison.OrdinalIgnoreCase)).ToList();
        // only the name is out of date (the folder moved): rename it, the content still holds
        if (!force && others.Count == 1 && !File.Exists(bundle)) File.Move(others[0], bundle);
        else foreach (var other in others) File.Delete(other);
        var analysis = Path.Combine(songDir, SongExporter.AnalysisFile);
        if (!force && File.Exists(bundle) && File.GetLastWriteTimeUtc(bundle) >= File.GetLastWriteTimeUtc(analysis)
            && (sourcePath is null || !File.Exists(sourcePath) || HasSource(bundle)) && IsCurrentFormat(bundle)) return false;
        await PackAsync(songDir, bundle, artist, title, sourceFile, sourceMd5, sourcePath, ct);
        return true;
    }

    /// <summary>
    /// Writes a copy of a bundle to <paramref name="targetPath"/> (which may be the bundle itself)
    /// with <paramref name="manifest"/> as its analysis.json; everything else is copied as it is.
    /// </summary>
    public static async Task SaveAnalysisAsync(string bundlePath, AnalysisManifest manifest, string targetPath, CancellationToken ct = default)
    {
        var partial = targetPath + ".partial";
        try
        {
            using (var source = ZipFile.OpenRead(bundlePath))
            {
                ReadInfo(source);
                await using var stream = File.Create(partial);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                foreach (var entry in source.Entries)
                {
                    if (entry.FullName == SongExporter.AnalysisFile) continue;
                    var copy = zip.CreateEntry(entry.FullName,
                        entry.FullName.StartsWith(SongExporter.StemsFolder + "/", StringComparison.Ordinal) || entry.FullName.StartsWith(SourceFolder + "/", StringComparison.Ordinal)
                            ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    await using var from = entry.Open();
                    await using var to = copy.Open();
                    await from.CopyToAsync(to, ct);
                }
                await using var analysis = zip.CreateEntry(SongExporter.AnalysisFile, CompressionLevel.Optimal).Open();
                await ManifestWriter.SerializeAsync(manifest, analysis, ct);
            }
            File.Move(partial, targetPath, overwrite: true);
        }
        catch
        {
            File.Delete(partial);  // a read-only bundle, a full disk
            throw;
        }
    }

    /// <summary>Reads analysis.json from a bundle.</summary>
    public static async Task<AnalysisManifest> ReadAnalysisAsync(ZipArchive zip, CancellationToken ct = default)
    {
        var entry = zip.GetEntry(SongExporter.AnalysisFile) ?? throw new InvalidDataException("bundle has no analysis.json");
        await using var stream = entry.Open();
        return await ManifestWriter.DeserializeAsync(stream, ct);
    }

    /// <summary>Reads bundle.json from a bundle.</summary>
    /// <summary>Whether the bundle holds its original song file.</summary>
    /// <summary>Whether a bundle is in the current format (an older one, with FLAC stems, is packed again).</summary>
    public static bool IsCurrentFormat(string bundlePath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(bundlePath);
            return ReadInfo(zip).Version >= FormatVersion;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or JsonException) { return false; }
    }

    public static bool HasSource(string bundlePath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(bundlePath);
            var info = ReadInfo(zip);
            return info.SourceEntry is { } e && zip.GetEntry(e) is not null;
        }
        catch (InvalidDataException) { return false; }
    }

    /// <summary>
    /// Writes the bundle's original song file into <paramref name="targetDir"/> and returns its path,
    /// checked against its MD5; null when the bundle has none.
    /// </summary>
    public static string? ExtractSource(string bundlePath, string targetDir)
    {
        using var zip = ZipFile.OpenRead(bundlePath);
        var info = ReadInfo(zip);
        if (info.SourceEntry is not { } name || zip.GetEntry(name) is not { } entry) return null;
        Directory.CreateDirectory(targetDir);
        var path = Path.Combine(targetDir, name[(SourceFolder.Length + 1)..]);
        entry.ExtractToFile(path, overwrite: true);
        if (info.SourceMd5 is { } md5 && !Catalog.Md5Of(path).Equals(md5, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("the bundle's song file does not match its checksum: the bundle is damaged");
        return path;
    }

    public static BundleInfo ReadInfo(ZipArchive zip)
    {
        var entry = zip.GetEntry(InfoEntry) ?? throw new InvalidDataException($"not a song bundle: no {InfoEntry}");
        using var stream = entry.Open();
        var info = JsonSerializer.Deserialize<BundleInfo>(stream, Json) ?? throw new InvalidDataException($"empty {InfoEntry}");
        Validate(info);
        return info;
    }

    /// <summary>Checks the format and that every stem entry is a plain stems/&lt;name&gt;.flac or .opus with its checksum (no paths out of the folder).</summary>
    internal static void Validate(BundleInfo info)
    {
        if (info.Format != FormatName) throw new InvalidDataException($"not a song bundle (format {info.Format})");
        if (info.Version > FormatVersion)
            throw new InvalidDataException($"bundle format version {info.Version} is newer than this Blooper understands ({FormatVersion})");
        foreach (var stem in info.Stems)
            if (!StemName().IsMatch(stem.Name)
                || !(stem.File == $"{SongExporter.StemsFolder}/{stem.Name}.flac" && stem.PcmMd5 is not null
                     || stem.File == $"{SongExporter.StemsFolder}/{stem.Name}{OpusExtension}" && stem.FileMd5 is not null))
                throw new InvalidDataException($"unexpected stem entry in bundle: {stem.Name} ({stem.File})");
        if (info.SourceEntry is { } source && (!SourceEntryName().IsMatch(source) || source.Contains("..")))
            throw new InvalidDataException($"unexpected source entry in bundle: {source}");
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
            var packed = Path.Combine(stemsDir, stem.Name + Path.GetExtension(stem.File));
            var wav = Path.Combine(stemsDir, stem.Name + ".wav");
            entry.ExtractToFile(packed, overwrite: true);
            try
            {
                if (stem.Lossy && Catalog.Md5Of(packed) != stem.FileMd5)
                    throw new InvalidDataException($"stem {stem.Name} does not match its checksum: the bundle is damaged");
                // an Opus stem back at its own sample rate (Opus decodes at 48 kHz)
                string[] rate = stem is { Lossy: true, SampleRate: { } sr } ? ["-ar", sr.ToString(CultureInfo.InvariantCulture)] : [];
                await RunFfmpegAsync(["-v", "error", "-y", "-i", packed, .. rate, "-c:a", "pcm_s16le", wav], ct);
            }
            finally { File.Delete(packed); }
            if (!stem.Lossy && await PcmMd5Async(wav, ct) != stem.PcmMd5)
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

    /// <summary>The sample rate in a WAV file's fmt chunk.</summary>
    internal static int WavSampleRate(string wav)
    {
        using var reader = new BinaryReader(File.OpenRead(wav));
        if (new string(reader.ReadChars(4)) != "RIFF") throw new InvalidDataException($"not a WAV file: {wav}");
        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE") throw new InvalidDataException($"not a WAV file: {wav}");
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadUInt32();
            if (id == "fmt ") { reader.ReadInt16(); reader.ReadInt16(); return reader.ReadInt32(); }
            reader.BaseStream.Seek(size + (size & 1), SeekOrigin.Current);
        }
        throw new InvalidDataException($"WAV file without a fmt chunk: {wav}");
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
