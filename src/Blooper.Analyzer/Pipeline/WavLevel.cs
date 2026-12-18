namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Loudness of a WAV file (16-bit PCM or 32-bit float), measured as the loudest
/// short window, so a single hit counts as much as a sustained part.
/// </summary>
public static class WavLevel
{
    public const double WindowSeconds = 0.05;

    /// <summary>The loudest <see cref="WindowSeconds"/> window's RMS, in dBFS (all channels).</summary>
    public static double PeakWindowDb(string path)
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
                // ffmpeg may leave the size open (0 or 0xFFFFFFFF) when writing to a pipe.
                var end = size is 0 or uint.MaxValue ? reader.BaseStream.Length : Math.Min(reader.BaseStream.Length, reader.BaseStream.Position + size);
                return Measure(reader, end, format, channels, rate, bits, path);
            }
            reader.BaseStream.Position = next;
        }
        throw new InvalidDataException($"{path}: no data chunk.");
    }

    private static double Measure(BinaryReader reader, long end, int format, int channels, int rate, int bits, string path)
    {
        if ((format, bits) is not ((3, 32) or (1, 16)))
            throw new NotSupportedException($"{path}: WAV format {format}/{bits}-bit is not supported.");
        var bytesPerSample = bits / 8;
        var windowSamples = Math.Max(1, (int)(rate * WindowSeconds)) * channels;
        var buffer = new byte[windowSamples * bytesPerSample * 64];
        double best = 0, sum = 0;
        var count = 0;
        var remaining = end - reader.BaseStream.Position;
        while (remaining >= bytesPerSample)
        {
            var read = reader.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (read <= 0) break;
            remaining -= read;
            var n = read / bytesPerSample;
            var floats = format == 3 ? System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, n * 4)) : default;
            var shorts = format == 1 ? System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, n * 2)) : default;
            for (var i = 0; i < n; i++)
            {
                double x = format == 3 ? floats[i] : shorts[i] / 32768.0;
                sum += x * x;
                if (++count == windowSamples)
                {
                    best = Math.Max(best, sum / count);
                    sum = 0;
                    count = 0;
                }
            }
        }
        if (count > 0) best = Math.Max(best, sum / count);
        return 10 * Math.Log10(best + 1e-20);
    }
}
