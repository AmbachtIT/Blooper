using NAudio.Wave;
using SoundTouch;

namespace Blooper.Player.Audio;

/// <summary>
/// Plays the mix slower or faster without changing its pitch (SoundTouch's WSOLA time-stretch, the
/// C# port SoundTouch.Net, LGPL). At speed 1 the audio passes through untouched. Runs on the audio
/// thread; the UI sets <see cref="Speed"/> and calls <see cref="Reset"/> after a seek, both picked
/// up at the next buffer.
/// </summary>
public sealed class TimeStretcher : ISampleProvider
{
    public const double MinSpeed = 0.25, MaxSpeed = 2;
    private const int Chunk = 1024;  // frames fed to SoundTouch at a time

    private readonly ISampleProvider _source;
    private readonly SoundTouchProcessor _touch = new();
    private readonly float[] _in = new float[Chunk * 2];
    private float[] _out = [];
    private double _speed = 1, _applied = 1;
    private volatile bool _reset;
    private long _put, _received;  // frames into and out of SoundTouch since the last reset

    public WaveFormat WaveFormat => _source.WaveFormat;

    public TimeStretcher(ISampleProvider source)
    {
        _source = source;
        _touch.Channels = source.WaveFormat.Channels;
        _touch.SampleRate = source.WaveFormat.SampleRate;
        _touch.Tempo = 1;
    }

    /// <summary>Playback speed (1 = as recorded, 0.5 = half speed), pitch unchanged.</summary>
    public double Speed
    {
        get => Volatile.Read(ref _speed);
        set => Volatile.Write(ref _speed, Math.Clamp(value, MinSpeed, MaxSpeed));
    }

    /// <summary>Drops what is buffered (after a seek: the old position must not play on).</summary>
    public void Reset() => _reset = true;

    /// <summary>Frames of the source read but not heard yet out of this stage (0 at speed 1).</summary>
    public double BufferedFrames
    {
        get
        {
            var buffered = Interlocked.Read(ref _put) - Interlocked.Read(ref _received) * Volatile.Read(ref _applied);
            return Math.Max(0, buffered);
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var speed = Speed;
        if (_reset || (speed == 1) != (_applied == 1))
        {
            // a seek, or switching the stretch on or off: start clean (switching drops ~0.1 s)
            _reset = false;
            _touch.Clear();
            Interlocked.Exchange(ref _put, 0);
            Interlocked.Exchange(ref _received, 0);
        }
        if (speed != _applied)
        {
            _touch.Tempo = speed;  // on the fly: SoundTouch keeps what it has
            Volatile.Write(ref _applied, speed);
        }
        if (speed == 1) return _source.Read(buffer, offset, count);

        var channels = WaveFormat.Channels;
        var frames = count / channels;
        if (_out.Length < count) _out = new float[count];
        var done = 0;
        while (done < frames)
        {
            var got = _touch.ReceiveSamples(_out.AsSpan(done * channels), frames - done);
            done += got;
            Interlocked.Add(ref _received, got);
            if (done >= frames) break;
            _source.Read(_in, 0, Chunk * channels);  // the mixer always fills (silence past the end)
            _touch.PutSamples(_in.AsSpan(0, Chunk * channels), Chunk);
            Interlocked.Add(ref _put, Chunk);
        }
        // copied element by element: NAudio may pass a byte[] posing as float[] (see StemMixer)
        for (var i = 0; i < frames * channels; i++) buffer[offset + i] = _out[i];
        return count;
    }
}
