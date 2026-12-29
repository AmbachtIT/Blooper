using NAudio.Wave;

namespace Blooper.Player.Audio;

/// <summary>
/// The song's volume, the last stage before the output, so a change is heard within the output's
/// latency. It glides to a new volume over about 20 ms: a sudden step would click. Runs on the audio
/// thread; the UI sets <see cref="Level"/>.
/// </summary>
public sealed class SongVolume(ISampleProvider source) : ISampleProvider
{
    private readonly float _step = 1 / (0.02f * source.WaveFormat.SampleRate);
    private volatile float _target = 1;
    private float _gain = -1;  // not started: the first buffer begins at the chosen volume

    public WaveFormat WaveFormat => source.WaveFormat;

    /// <summary>0 (silent) to 1 (as recorded), as the slider shows it. Squared into the gain, since
    /// loudness is not heard linearly: halfway is -12 dB.</summary>
    public double Level
    {
        set { var level = (float)Math.Clamp(value, 0, 1); _target = level * level; }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var read = source.Read(buffer, offset, count);
        var target = _target;
        if (_gain < 0) _gain = target;
        if (_gain == 1 && target == 1) return read;
        var channels = WaveFormat.Channels;
        for (var i = 0; i < read; i += channels)
        {
            if (_gain != target) _gain = _gain < target ? Math.Min(target, _gain + _step) : Math.Max(target, _gain - _step);
            for (var c = 0; c < channels && i + c < read; c++) buffer[offset + i + c] *= _gain;
        }
        return read;
    }
}
