using System.IO;
using Blooper.Player.Song;
using NAudio.Wave;

namespace Blooper.Player.Audio;

/// <summary>
/// Mixes the stems, all read in step from their cached WAVs, into stereo float. Each stem has a
/// gain the UI sets (0 = muted; a drum part gets -1 to take it out of the full drum stem). Plays a
/// loop region when set, can jump at a set frame (to switch sections on a bar line) and reports
/// when it reached the end without a loop.
/// </summary>
/// <remarks>
/// Read runs on the audio thread; the UI only sets volatile fields and requests, which Read picks
/// up at its next buffer.
/// </remarks>
public sealed class StemMixer : ISampleProvider, IDisposable
{
    private sealed class Input(StemAudio stem)
    {
        public readonly StemAudio Stem = stem;
        public readonly WaveFileReader Reader = new(stem.WavPath);
        public byte[] Buffer = [];
        public volatile float Gain = 1;
    }

    private readonly Input[] _inputs;
    private readonly long _frames;
    private long _position;
    private long _seekTo = -1;
    private long _loopStart = -1, _loopEnd = -1;
    private long _jumpAt = -1, _jumpTo = -1;

    public WaveFormat WaveFormat { get; }

    /// <summary>Set when playback ran past the end without a loop (cleared by a seek).</summary>
    public volatile bool Ended;

    public StemMixer(IReadOnlyList<StemAudio> stems, int sampleRate)
    {
        _inputs = stems.Select(s => new Input(s)).ToArray();
        _frames = stems.Count == 0 ? 0 : stems.Max(s => s.Frames);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
    }

    public long Frames => _frames;

    /// <summary>The frame the mixer reads next (ahead of what is heard by the output latency).</summary>
    public long Position => Interlocked.Read(ref _position);

    public void SetGain(string stem, float gain)
    {
        foreach (var input in _inputs)
            if (input.Stem.Name.Equals(stem, StringComparison.OrdinalIgnoreCase)) input.Gain = gain;
    }

    public void Seek(long frame)
    {
        frame = Math.Clamp(frame, 0, Math.Max(0, _frames - 1));
        Interlocked.Exchange(ref _jumpAt, -1);
        Interlocked.Exchange(ref _position, frame);  // reported right away; the readers move at the next Read
        Interlocked.Exchange(ref _seekTo, frame);
        Ended = false;
    }

    /// <summary>Plays [start, end) over and over; (-1, -1) for no loop.</summary>
    public void SetLoop(long start, long end)
    {
        Interlocked.Exchange(ref _loopStart, start);
        Interlocked.Exchange(ref _loopEnd, end);
    }

    /// <summary>At frame <paramref name="at"/>, continue at <paramref name="to"/>.</summary>
    public void ScheduleJump(long at, long to)
    {
        Interlocked.Exchange(ref _jumpTo, to);
        Interlocked.Exchange(ref _jumpAt, at);
    }

    /// <summary>Raised on the audio thread after a scheduled jump happened.</summary>
    public event Action? Jumped;

    private static readonly string? DebugLog = Environment.GetEnvironmentVariable("BLOOPER_AUDIO_LOG");
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    public int Read(float[] buffer, int offset, int count)
    {
        var before = Position;
        var t0 = _clock.Elapsed.TotalMilliseconds;
        var result = ReadCore(buffer, offset, count);
        if (DebugLog is not null)
            File.AppendAllText(DebugLog, $"{t0:F1} {count} {before}->{Position} {_clock.Elapsed.TotalMilliseconds - t0:F2} T{Environment.CurrentManagedThreadId}\n");
        return result;
    }

    private int ReadCore(float[] buffer, int offset, int count)
    {
        // Not Array.Clear: NAudio passes a byte[] disguised as float[] (WaveBuffer), on which
        // Array.Clear counts bytes and cleared only a quarter, so old audio piled up per buffer.
        for (var i = offset; i < offset + count; i++) buffer[i] = 0;
        var seek = Interlocked.Exchange(ref _seekTo, -1);
        if (seek >= 0) MoveTo(seek);

        var frames = count / 2;
        var done = 0;
        while (done < frames)
        {
            var loopStart = Interlocked.Read(ref _loopStart);
            var loopEnd = Interlocked.Read(ref _loopEnd);
            var jumpAt = Interlocked.Read(ref _jumpAt);
            var looping = loopEnd > loopStart && loopStart >= 0;
            var limit = looping ? Math.Min(loopEnd, _frames) : _frames;
            if (jumpAt >= 0 && jumpAt > _position) limit = Math.Min(limit, jumpAt);

            if (_position >= limit)
            {
                if (jumpAt >= 0 && _position >= jumpAt)
                {
                    Interlocked.Exchange(ref _jumpAt, -1);
                    SetLoop(-1, -1);  // the old region no longer applies; Jumped lets the UI set the new one
                    MoveTo(Interlocked.Read(ref _jumpTo));
                    Jumped?.Invoke();
                    continue;
                }
                if (looping) { MoveTo(loopStart); continue; }
                Ended = true;
                break;  // the rest stays silent
            }
            var n = (int)Math.Min(frames - done, limit - _position);
            Mix(buffer, offset + done * 2, n);
            Interlocked.Add(ref _position, n);
            done += n;
        }
        return count;
    }

    private void MoveTo(long frame)
    {
        Interlocked.Exchange(ref _position, frame);
        foreach (var input in _inputs)
        {
            var target = Math.Min(frame, input.Stem.Frames) * input.Reader.WaveFormat.BlockAlign;
            input.Reader.Position = target;
        }
    }

    private void Mix(float[] buffer, int offset, int frames)
    {
        foreach (var input in _inputs)
        {
            var format = input.Reader.WaveFormat;
            var bytes = frames * format.BlockAlign;
            var gain = input.Gain;
            if (gain == 0)
            {
                input.Reader.Position = Math.Min(input.Reader.Position + bytes, input.Reader.Length);
                continue;
            }
            if (input.Buffer.Length < bytes) input.Buffer = new byte[bytes];
            var read = input.Reader.Read(input.Buffer, 0, bytes);
            var got = read / format.BlockAlign;
            var scale = gain / 32768f;
            if (format.Channels >= 2)
            {
                for (int f = 0, b = 0; f < got; f++, b += format.BlockAlign)
                {
                    buffer[offset + 2 * f] += BitConverter.ToInt16(input.Buffer, b) * scale;
                    buffer[offset + 2 * f + 1] += BitConverter.ToInt16(input.Buffer, b + 2) * scale;
                }
            }
            else
            {
                for (int f = 0, b = 0; f < got; f++, b += 2)
                {
                    var v = BitConverter.ToInt16(input.Buffer, b) * scale;
                    buffer[offset + 2 * f] += v;
                    buffer[offset + 2 * f + 1] += v;
                }
            }
        }
    }

    public void Dispose()
    {
        foreach (var input in _inputs) input.Reader.Dispose();
    }
}
