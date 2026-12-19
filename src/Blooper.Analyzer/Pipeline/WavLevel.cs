using System.Runtime.InteropServices;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Loudness of a WAV file (16-bit PCM or 32-bit float), measured in short windows, so a
/// single hit counts as much as a sustained part.
/// </summary>
public static class WavLevel
{
    public const double WindowSeconds = 0.05;

    /// <summary>The loudest <see cref="WindowSeconds"/> window's RMS, in dBFS (all channels).</summary>
    public static double PeakWindowDb(string path) => WindowDb(path).DefaultIfEmpty(-200).Max();

    /// <summary>Seconds during which the file is within <paramref name="belowDb"/> of <paramref name="referenceDb"/>.</summary>
    public static double ActiveSeconds(IReadOnlyList<double> windowsDb, double referenceDb, double belowDb)
        => windowsDb.Count(w => w >= referenceDb - belowDb) * WindowSeconds;

    /// <summary>RMS of each consecutive <see cref="WindowSeconds"/> window, in dBFS (all channels).</summary>
    public static IReadOnlyList<double> WindowDb(string path)
    {
        var result = new List<double>();
        double sum = 0;
        var count = 0;
        var windowSamples = 0;
        Scan(path, (rate, channels) => windowSamples = Math.Max(1, (int)(rate * WindowSeconds)) * channels, block =>
        {
            foreach (var x in block)
            {
                sum += (double)x * x;
                if (++count == windowSamples)
                {
                    result.Add(10 * Math.Log10(sum / count + 1e-20));
                    sum = 0;
                    count = 0;
                }
            }
        });
        if (count > 0) result.Add(10 * Math.Log10(sum / count + 1e-20));
        return result;
    }

    /// <summary>Largest absolute sample value (1.0 = full scale; float files can exceed it).</summary>
    public static double PeakSample(string path)
    {
        double peak = 0;
        Scan(path, (_, _) => { }, block =>
        {
            foreach (var x in block) peak = Math.Max(peak, Math.Abs(x));
        });
        return peak;
    }

    private static void Scan(string path, Action<int, int> onFormat, Action<ReadOnlySpan<float>> onBlock)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (new string(reader.ReadChars(4)) != "RIFF") throw new InvalidDataException($"{path}: not a RIFF file.");
        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE") throw new InvalidDataException($"{path}: not a WAVE file.");

        int format = 0, channels = 0, rate = 0, bits = 0;
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadUInt32();
            var next = reader.BaseStream.Position + size + (size & 1);
            if (id == "fmt ")
            {
                format = reader.ReadUInt16();
                channels = reader.ReadUInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadUInt16();
                bits = reader.ReadUInt16();
                if (format == 0xFFFE && size >= 40) // WAVE_FORMAT_EXTENSIBLE: the sub-format GUID starts with the format code.
                {
                    reader.ReadBytes(8);
                    format = reader.ReadUInt16();
                }
            }
            else if (id == "data")
            {
                if ((format, bits) is not ((3, 32) or (1, 16)))
                    throw new NotSupportedException($"{path}: WAV format {format}/{bits}-bit is not supported.");
                onFormat(rate, channels);
                // ffmpeg may leave the size open (0 or 0xFFFFFFFF) when writing to a pipe.
                var end = size is 0 or uint.MaxValue
                    ? reader.BaseStream.Length
                    : Math.Min(reader.BaseStream.Length, reader.BaseStream.Position + size);
                ReadData(reader, end, format, bits / 8, onBlock);
                return;
            }
            reader.BaseStream.Position = next;
        }
        throw new InvalidDataException($"{path}: no data chunk.");
    }

    private static void ReadData(BinaryReader reader, long end, int format, int bytesPerSample, Action<ReadOnlySpan<float>> onBlock)
    {
        var buffer = new byte[1 << 20];
        var floats = new float[buffer.Length / bytesPerSample];
        var remaining = end - reader.BaseStream.Position;
        while (remaining >= bytesPerSample)
        {
            var want = (int)Math.Min(buffer.Length, remaining);
            want -= want % bytesPerSample;
            var read = reader.Read(buffer, 0, want);
            if (read <= 0) break;
            remaining -= read;
            var n = read / bytesPerSample;
            if (format == 3)
            {
                onBlock(MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, n * 4)));
            }
            else
            {
                var shorts = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, n * 2));
                for (var i = 0; i < n; i++) floats[i] = shorts[i] / 32768f;
                onBlock(floats.AsSpan(0, n));
            }
        }
    }
}
