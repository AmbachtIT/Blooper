using System.IO;
using System.IO.Compression;
using Blooper.Analyzer.Library;
using Blooper.Core;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Blooper.Player.Song;

/// <summary>A stem ready to play: a 16-bit WAV in the decode cache, and its waveform peaks.</summary>
public sealed class StemAudio
{
    /// <summary>Frames per peak value.</summary>
    public const int PeakBlock = 256;

    public required string Name { get; init; }
    public required string WavPath { get; init; }
    public required int SampleRate { get; init; }
    public required int Channels { get; init; }
    public required long Frames { get; init; }

    /// <summary>Loudest absolute sample (0..1) of each block of <see cref="PeakBlock"/> frames.</summary>
    public required float[] Peaks { get; init; }

    public bool IsDrumPart => Name.StartsWith("drums_", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A song loaded from a .bloop bundle: its analysis and its stems. The FLAC stems are decoded
/// once (Media Foundation) into %TEMP%\blooper-player, named by their sample checksum, so a
/// song loads fast the second time.
/// </summary>
public sealed class LoadedSong
{
    public required string BundlePath { get; set; }
    public required BundleInfo Info { get; init; }
    public required AnalysisManifest Manifest { get; set; }
    public required IReadOnlyList<StemAudio> Stems { get; init; }

    public int SampleRate => Stems.Count > 0 ? Stems[0].SampleRate : 44100;
    public long Frames => Stems.Count > 0 ? Stems.Max(s => s.Frames) : 0;
    public double Duration => Math.Max(Frames / (double)SampleRate, Manifest.Source.Duration.TotalSeconds);

    public static string CacheDir => Path.Combine(Path.GetTempPath(), "blooper-player");

    public static async Task<LoadedSong> LoadAsync(string bundlePath, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(CacheDir);
        using var zip = ZipFile.OpenRead(bundlePath);
        var info = SongBundle.ReadInfo(zip);
        var manifest = await SongBundle.ReadAnalysisAsync(zip, ct);
        var stems = new List<StemAudio>();
        foreach (var stem in info.Stems)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Loading {stem.Name}…");
            var wav = Path.Combine(CacheDir, stem.PcmMd5 + ".wav");
            if (!File.Exists(wav))
            {
                var entry = zip.GetEntry(stem.File) ?? throw new InvalidDataException($"bundle lacks {stem.File}");
                var flac = Path.Combine(CacheDir, $"{stem.PcmMd5}-{Guid.NewGuid():N}.flac");
                entry.ExtractToFile(flac, overwrite: true);
                try { await Task.Run(() => Decode(flac, wav), ct); }
                finally { File.Delete(flac); }
            }
            stems.Add(await Task.Run(() => Measure(stem.Name, wav), ct));
        }
        return new LoadedSong { BundlePath = bundlePath, Info = info, Manifest = manifest, Stems = stems };
    }

    private static void Decode(string flac, string wav)
    {
        var partial = wav + ".partial";
        using (var reader = new MediaFoundationReader(flac))
            WaveFileWriter.CreateWaveFile(partial, new SampleToWaveProvider16(reader.ToSampleProvider()));
        File.Move(partial, wav, overwrite: true);
    }

    private static StemAudio Measure(string name, string wav)
    {
        using var reader = new WaveFileReader(wav);
        var format = reader.WaveFormat;
        var frames = reader.Length / format.BlockAlign;
        var peaks = new float[(frames + StemAudio.PeakBlock - 1) / StemAudio.PeakBlock];
        var buffer = new byte[StemAudio.PeakBlock * format.BlockAlign];
        for (var i = 0; i < peaks.Length; i++)
        {
            var n = reader.Read(buffer, 0, buffer.Length);
            var max = 0;
            for (var b = 0; b + 1 < n; b += 2) max = Math.Max(max, Math.Abs((int)BitConverter.ToInt16(buffer, b)));
            peaks[i] = max / 32768f;
        }
        return new StemAudio { Name = name, WavPath = wav, SampleRate = format.SampleRate, Channels = format.Channels, Frames = frames, Peaks = peaks };
    }
}
