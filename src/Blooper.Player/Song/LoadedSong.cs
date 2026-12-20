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
            var wav = Path.Combine(CacheDir, stem.AudioKey + ".wav");
            if (!File.Exists(wav))
            {
                var entry = zip.GetEntry(stem.File) ?? throw new InvalidDataException($"bundle lacks {stem.File}");
                var packed = Path.Combine(CacheDir, $"{stem.AudioKey}-{Guid.NewGuid():N}{Path.GetExtension(stem.File)}");
                entry.ExtractToFile(packed, overwrite: true);
                try { await Task.Run(() => { if (stem.Lossy) DecodeOpus(packed, wav); else Decode(packed, wav); }, ct); }
                finally { File.Delete(packed); }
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

    /// <summary>
    /// An Ogg Opus stem to 16-bit WAV at 48 kHz (Opus's own rate; all stems of a bundle share it),
    /// with Concentus (C#: Windows has no Opus decoder it can be relied on to have). The first
    /// pre-skip samples are the encoder's delay and are dropped, as the Opus spec says.
    /// </summary>
    internal static void DecodeOpus(string opus, string wav)
    {
        var (channels, preSkip) = OpusHead(opus);
        var partial = wav + ".partial";
        using (var input = File.OpenRead(opus))
        using (var writer = new WaveFileWriter(partial, new WaveFormat(48000, 16, channels)))
        {
            var decoder = Concentus.OpusCodecFactory.CreateDecoder(48000, channels);
            var ogg = new Concentus.Oggfile.OpusOggReadStream(decoder, input);
            var skip = preSkip * channels;
            var bytes = new byte[0];
            while (ogg.HasNextPacket)
            {
                var samples = ogg.DecodeNextPacket();
                if (samples is null || samples.Length <= skip) { skip -= samples?.Length ?? 0; continue; }
                var count = samples.Length - skip;
                if (bytes.Length < count * 2) bytes = new byte[count * 2];
                Buffer.BlockCopy(samples, skip * 2, bytes, 0, count * 2);
                writer.Write(bytes, 0, count * 2);
                skip = 0;
            }
        }
        File.Move(partial, wav, overwrite: true);
    }

    /// <summary>Channel count and pre-skip from an Ogg Opus file's OpusHead packet.</summary>
    private static (int Channels, int PreSkip) OpusHead(string opus)
    {
        var head = new byte[512];
        int n;
        using (var f = File.OpenRead(opus)) n = f.Read(head, 0, head.Length);
        var at = head.AsSpan(0, n).IndexOf("OpusHead"u8);
        if (at < 0 || at + 12 > n) throw new InvalidDataException($"not an Ogg Opus file: {opus}");
        return (head[at + 9], head[at + 10] | head[at + 11] << 8);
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
