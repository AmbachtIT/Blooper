using System.Collections.Concurrent;
using System.IO;
using MeltySynth;
using NAudio.Wave;

namespace Blooper.Player.Audio;

/// <summary>A sound in the SoundFont: GM bank and program (bank 128: a drum kit).</summary>
public sealed record SoundPreset(string Name, int Bank, int Program)
{
    public bool IsDrumKit => Bank >= 128;

    /// <summary>A drum kit, also one in GM2's rhythm bank (120), where a font may list its kits a second time.</summary>
    private bool HasDrums => IsDrumKit || Bank == 120;

    // General MIDI families, 8 programs each
    private static readonly string[] Families =
    [
        "Piano", "Chromatic percussion", "Organ", "Guitar", "Bass", "Strings", "Ensemble", "Brass",
        "Reed", "Pipe", "Synth lead", "Synth pad", "Synth effects", "Ethnic", "Percussive", "Sound effects",
    ];

    public IReadOnlyList<string> Tags { get; } = Blooper.Core.Sounds.SoundTags.For(Name, Program, Bank is >= 128 or 120);

    public string Family => HasDrums ? "Drum kits" : Families[Math.Clamp(Program / 8, 0, 15)];
}

/// <summary>
/// Plays the MIDI keyboard through a SoundFont (MeltySynth), on its own WASAPI output with a short
/// buffer: the song's output buffers 100 ms, too late for playing. Notes can be shifted (In C).
/// </summary>
/// <remarks>
/// MeltySynth is not thread-safe: the MIDI thread and the UI only queue messages, which the audio
/// thread applies before each block it renders.
/// </remarks>
public sealed class KeyboardSynth : ISampleProvider, IDisposable
{
    public const int OutputLatencyMs = 20;
    private const float MakeUpGain = 10;
    private const int Melodic = 0, Drums = 9;  // MIDI channels (drum kits play on channel 10)
    private const int ChordChannel = 1;        // the chords played back (ChordPlayer), in the keyboard's melodic sound
    private readonly HashSet<int> _chordKeys = [];

    private readonly Synthesizer _synth;
    private readonly ConcurrentQueue<(int Channel, int Command, int Data1, int Data2)> _queue = new();
    private readonly HashSet<int> _riffKeys = [];
    private readonly Dictionary<int, (int Channel, int Key)> _sounding = [];  // played key -> what it sounds as
    private float[] _left = [], _right = [];
    private WasapiOut? _output;
    private volatile int _transpose;
    private volatile int _channel = Melodic;

    public string FontPath { get; }
    public string FontName { get; }
    public IReadOnlyList<SoundPreset> Presets { get; }
    public SoundPreset? Preset { get; private set; }
    public WaveFormat WaveFormat { get; }

    public KeyboardSynth(string fontPath, int sampleRate = 48000)
    {
        FontPath = fontPath;
        var font = new SoundFont(fontPath);
        FontName = string.IsNullOrWhiteSpace(font.Info.BankName) ? Path.GetFileNameWithoutExtension(fontPath) : font.Info.BankName.Trim();
        Presets = font.Presets
            .Select(p => new SoundPreset(p.Name.Trim(), p.BankNumber, p.PatchNumber))
            .OrderBy(p => p.IsDrumKit).ThenBy(p => p.Program).ThenBy(p => p.Bank)
            .ToList();
        _synth = new Synthesizer(font, new SynthesizerSettings(sampleRate) { BlockSize = 64, MaximumPolyphony = 64 });
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
    }

    /// <summary>Semitones every played note is shifted by (In C: playing C sounds the song's key).</summary>
    public int Transpose
    {
        get => _transpose;
        set => _transpose = value;  // held notes keep their pitch: their note-offs use what they sounded as
    }

    public float Volume { get; set; } = 0.8f;

    /// <summary>Starts sounding on a device (null: Windows' default), or moves to it.</summary>
    public void Start(string? deviceId)
    {
        _output?.Dispose();
        _output = null;
        _output = SoundOutput.Open(this, deviceId, OutputLatencyMs);
        _output.Play();
    }

    public void Select(SoundPreset preset)
    {
        Preset = preset;
        var channel = preset.IsDrumKit ? Drums : Melodic;
        _channel = channel;
        _queue.Enqueue((channel, 0xB0, 0, preset.IsDrumKit ? 0 : preset.Bank));  // bank select (MSB)
        _queue.Enqueue((channel, 0xC0, preset.Program, 0));
        if (preset.IsDrumKit) return;
        _queue.Enqueue((ChordChannel, 0xB0, 0, preset.Bank));  // the chords sound like the keyboard (never as a drum kit)
        _queue.Enqueue((ChordChannel, 0xC0, preset.Program, 0));
    }

    /// <summary>A chord note played back (the key as it sounds: not transposed), on a channel of its own; velocity 0 ends it.</summary>
    public void ChordNote(int key, int velocity) => _queue.Enqueue((-6, velocity > 0 ? 0x90 : 0x80, key, velocity));

    /// <summary>Ends every chord note played back.</summary>
    public void ChordNotesOff() => _queue.Enqueue((-7, 0, 0, 0));

    /// <summary>A key from the MIDI thread: velocity 0 is a key going up.</summary>
    public void Note(int key, int velocity) => _queue.Enqueue((-1, velocity > 0 ? 0x90 : 0x80, key, velocity));

    /// <summary>Controllers (sustain pedal, modulation) and pitch bend from the keyboard.</summary>
    public void Control(int command, int data1, int data2) => _queue.Enqueue((-2, command, data1, data2));

    public void AllNotesOff() => _queue.Enqueue((-3, 0, 0, 0));

    /// <summary>Plays keys as they are (no transposing) for a moment: to hear a sound without a keyboard.</summary>
    public async Task AuditionAsync(IReadOnlyList<int> keys, int milliseconds = 1400)
    {
        foreach (var key in keys) _queue.Enqueue((-4, 0x90, key, 90));
        await Task.Delay(milliseconds);
        foreach (var key in keys) _queue.Enqueue((-4, 0x80, key, 0));
    }

    // notes at a set time (a riff played back): queued by the UI, ordered and applied on the audio thread
    private readonly ConcurrentQueue<(double Seconds, int Generation, int Key, int Velocity)> _timedIn = new();
    private readonly List<(long Frame, int Generation, int Key, int Velocity)> _timed = [];
    private long _frame;
    private int _generation;

    /// <summary>
    /// Plays notes (start and length in seconds from now, MIDI key as it sounds, no transposing) in
    /// time, to the frame; replaces what an earlier call was still playing.
    /// </summary>
    public void PlayNotes(IEnumerable<(double Start, double Length, int Key, int Velocity)> notes)
    {
        var generation = Interlocked.Increment(ref _generation);
        _queue.Enqueue((-5, 0, 0, 0));  // silence the earlier notes
        foreach (var (start, length, key, velocity) in notes)
        {
            _timedIn.Enqueue((0.03 + start, generation, key, velocity));
            _timedIn.Enqueue((0.03 + start + Math.Max(length, 0.03) * 0.95, generation, key, 0));
        }
    }

    /// <summary>Stops what <see cref="PlayNotes"/> is playing.</summary>
    public void StopNotes()
    {
        Interlocked.Increment(ref _generation);
        _queue.Enqueue((-5, 0, 0, 0));
    }

    public int Read(float[] buffer, int offset, int count)
    {
        while (_queue.TryDequeue(out var m)) Apply(m);
        var frames = count / 2;
        if (_left.Length < frames) { _left = new float[frames]; _right = new float[frames]; }
        var generation = Volatile.Read(ref _generation);
        while (_timedIn.TryDequeue(out var t))
            if (t.Generation == generation) _timed.Add((_frame + (long)(t.Seconds * WaveFormat.SampleRate), t.Generation, t.Key, t.Velocity));
        _timed.RemoveAll(t => t.Generation != generation);
        _timed.Sort((a, b) => a.Frame != b.Frame ? a.Frame.CompareTo(b.Frame) : a.Velocity.CompareTo(b.Velocity));  // offs first
        for (var done = 0; done < frames;)
        {
            var chunk = Math.Min(64, frames - done);
            while (_timed.Count > 0 && _timed[0].Frame < _frame + done + chunk)
            {
                var t = _timed[0];
                _timed.RemoveAt(0);
                if (t.Velocity > 0) _synth.NoteOn(_channel, t.Key, t.Velocity); else _synth.NoteOff(_channel, t.Key);
                _riffKeys.Add(t.Key);
            }
            _synth.Render(_left.AsSpan(done, chunk), _right.AsSpan(done, chunk));
            done += chunk;
        }
        _frame += frames;
        // MeltySynth plays a GM font about 20 dB below a mastered song: make that up, and round off
        // peaks (tanh) instead of clipping when many keys and the pedal pile up
        var gain = Volume * MakeUpGain;
        for (var i = 0; i < frames; i++)
        {
            buffer[offset + 2 * i] = MathF.Tanh(_left[i] * gain);
            buffer[offset + 2 * i + 1] = MathF.Tanh(_right[i] * gain);
        }
        return count;
    }

    private void Apply((int Channel, int Command, int Data1, int Data2) m)
    {
        switch (m.Channel)
        {
            case -1 when m.Command == 0x90:
            {
                if (_sounding.Remove(m.Data1, out var old)) _synth.NoteOff(old.Channel, old.Key);
                var channel = _channel;
                var key = channel == Drums ? m.Data1 : Math.Clamp(m.Data1 + _transpose, 0, 127);
                _sounding[m.Data1] = (channel, key);
                _synth.NoteOn(channel, key, m.Data2);
                break;
            }
            case -1:
                if (_sounding.Remove(m.Data1, out var playing)) _synth.NoteOff(playing.Channel, playing.Key);
                break;
            case -2:
                _synth.ProcessMidiMessage(_channel, m.Command, m.Data1, m.Data2);
                break;
            case -4 when m.Command == 0x90:
                _synth.NoteOn(_channel, m.Data1, m.Data2);
                break;
            case -4:
                _synth.NoteOff(_channel, m.Data1);
                break;
            case -3:
                _synth.NoteOffAll(immediate: false);
                _sounding.Clear();
                break;
            case -6 when m.Command == 0x90:
                _synth.NoteOn(ChordChannel, m.Data1, m.Data2);
                _chordKeys.Add(m.Data1);
                break;
            case -6:
                _synth.NoteOff(ChordChannel, m.Data1);
                _chordKeys.Remove(m.Data1);
                break;
            case -7:
                foreach (var key in _chordKeys) _synth.NoteOff(ChordChannel, key);
                _chordKeys.Clear();
                break;
            case -5:  // the notes PlayNotes started
                foreach (var key in _riffKeys) _synth.NoteOff(_channel, key);
                _riffKeys.Clear();
                break;
            default:
                _synth.ProcessMidiMessage(m.Channel, m.Command, m.Data1, m.Data2);
                break;
        }
    }

    public void Dispose()
    {
        _output?.Stop();
        _output?.Dispose();
    }
}
