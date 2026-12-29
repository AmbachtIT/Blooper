using Blooper.Player.Song;
using NAudio.Wave;

namespace Blooper.Player.Audio;

public enum LoopMode { Off, Song, Section, Bar }

/// <summary>
/// Plays a loaded song: the mixer behind a WaveOut device, with play/pause/stop, seeking, the
/// loop modes and section jumps on the next bar line. Times are in seconds of the song.
/// </summary>
public sealed class PlaybackEngine : IDisposable
{
    // WASAPI shared mode, event driven: steady at this latency. The WaveOut fallback needs more
    // (three ~33 ms MME buffers stuttered: short bits repeating).
    private const int WasapiLatencyMs = 100;
    private const int WaveOutLatencyMs = 300;
    private int _latencyMs = WasapiLatencyMs;
    private readonly LoadedSong _song;
    private readonly BarTimeline _timeline;
    private readonly StemMixer _mixer;
    private readonly TimeStretcher _stretcher;
    private readonly SongVolume _volume;
    private IWavePlayer? _output;
    private string? _deviceId;
    private LoopMode _loop = LoopMode.Off;

    /// <param name="deviceId">The sound output (null: Windows' default), opened at the first Play.</param>
    public PlaybackEngine(LoadedSong song, BarTimeline timeline, string? deviceId = null)
    {
        _deviceId = deviceId;
        _song = song;
        _timeline = timeline;
        _mixer = new StemMixer(song.Stems, song.SampleRate);
        _mixer.Jumped += () => _pendingLoopUpdate = true;
        _stretcher = new TimeStretcher(_mixer);
        _volume = new SongVolume(_stretcher);
    }

    /// <summary>Playback speed (1 = as recorded), pitch unchanged.</summary>
    public double Speed
    {
        get => _stretcher.Speed;
        set => _stretcher.Speed = value;
    }

    /// <summary>The song's volume, 0 to 1 (as recorded); the keyboard's sound has its own.</summary>
    public double Volume { set => _volume.Level = value; }

    private volatile bool _pendingLoopUpdate;

    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;

    public double Duration => _mixer.Frames / (double)_song.SampleRate;

    /// <summary>
    /// What is heard now, in song time: the mixer's position less, while playing, what the stretcher
    /// and the output still hold (the output's latency counts at the playback speed).
    /// </summary>
    public double Position
    {
        get
        {
            var behind = IsPlaying ? _stretcher.BufferedFrames + _song.SampleRate * _latencyMs / 1000.0 * _stretcher.Speed : 0;
            return Math.Max(0, (_mixer.Position - behind) / _song.SampleRate);
        }
    }

    public LoopMode Loop
    {
        get => _loop;
        set { _loop = value; UpdateLoop(Position); }
    }

    /// <summary>The loop region in seconds, or null.</summary>
    public (double Start, double End)? LoopRegion { get; private set; }

    public void SetGain(string stem, float gain) => _mixer.SetGain(stem, gain);

    public void Play()
    {
        _output ??= OpenOutput();
        if (_mixer.Ended) Seek(0);
        _output.Play();
    }

    public void Pause() => _output?.Pause();

    /// <summary>Moves to another sound output (null: Windows' default), playing on from the same place.</summary>
    public void SetDevice(string? deviceId)
    {
        _deviceId = deviceId;
        if (_output is null) return;
        var (playing, at) = (IsPlaying, Position);
        _output.Dispose();
        _output = null;
        Seek(at);  // what the old output still held is played again
        if (playing) Play();
    }

    private IWavePlayer OpenOutput()
    {
        try
        {
            var wasapi = SoundOutput.Open(_volume, _deviceId, WasapiLatencyMs);
            _latencyMs = WasapiLatencyMs;
            return wasapi;
        }
        catch (Exception)
        {
            var waveOut = new WaveOutEvent { DesiredLatency = WaveOutLatencyMs, NumberOfBuffers = 3 };
            waveOut.Init(_volume);
            _latencyMs = WaveOutLatencyMs;
            return waveOut;
        }
    }

    public void Stop()
    {
        _output?.Stop();
        Seek(0);
    }

    public void Seek(double seconds)
    {
        var playing = IsPlaying;
        // drop the buffered audio of the old position (also when paused: it would play on resume)
        if (_output is not null && _output.PlaybackState != PlaybackState.Stopped) _output.Stop();
        _mixer.Seek((long)(seconds * _song.SampleRate));
        _stretcher.Reset();
        UpdateLoop(seconds);
        if (playing) _output!.Play();
    }

    /// <summary>
    /// Plays from a section: right away when stopped or paused; while playing, from the next bar
    /// line, so the music keeps its pulse.
    /// </summary>
    public void PlaySection(int section) => PlayFrom(_timeline.Sections[section].Start.TotalSeconds);

    /// <summary>Plays from a time (a section's start, the intro, the outro), as <see cref="PlaySection"/> does.</summary>
    public void PlayFrom(double start)
    {
        if (!IsPlaying)
        {
            Seek(start);
            Play();
            return;
        }
        var bar = _timeline.BarAt(Position);
        // in the intro or outro there is no bar line to wait for
        var at = bar >= 0 && _timeline.PartAt(Position) == TimelinePart.Bars ? _timeline.Bars[bar].End : Position;
        _mixer.ScheduleJump((long)(at * _song.SampleRate), (long)(start * _song.SampleRate));
    }

    /// <summary>Called by the UI each frame: playback ended, or a jump needs a new loop region.</summary>
    public void Tick(Action ended)
    {
        if (_pendingLoopUpdate)
        {
            _pendingLoopUpdate = false;
            UpdateLoop(_mixer.Position / (double)_song.SampleRate);
        }
        if (_mixer.Ended && IsPlaying)
        {
            Stop();
            ended();
        }
    }

    private void UpdateLoop(double at)
    {
        (double, double)? region = null;
        switch (_loop)
        {
            case LoopMode.Song:
                region = (0, Duration);
                break;
            // in the intro or outro (no beat, no bars) a section or bar loop repeats the intro or outro
            case LoopMode.Section or LoopMode.Bar when _timeline.PartAt(at) is var part and not TimelinePart.Bars:
                region = _timeline.Span(part);
                break;
            case LoopMode.Section when _timeline.SectionAt(at) is var s and >= 0:
                region = (_timeline.Sections[s].Start.TotalSeconds, _timeline.Sections[s].End.TotalSeconds);
                break;
            case LoopMode.Bar when _timeline.BarAt(at) is var b and >= 0:
                region = (_timeline.Bars[b].Start, _timeline.Bars[b].End);
                break;
        }
        LoopRegion = region;
        if (region is var (start, end))
            _mixer.SetLoop((long)(start * _song.SampleRate), (long)(end * _song.SampleRate));
        else
            _mixer.SetLoop(-1, -1);
    }

    public void Dispose()
    {
        _output?.Dispose();
        _mixer.Dispose();
    }
}
