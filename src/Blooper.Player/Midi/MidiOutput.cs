using NAudio;
using NAudio.Midi;
using Blooper.Core.Sounds;

namespace Blooper.Player.Midi;

/// <summary>
/// A MIDI output the keyboard's notes are sent to, next to or instead of the player's own sound: a hardware synth,
/// or a virtual port (Windows MIDI Services loopback, loopMIDI) that a software synth (KORG M1)
/// listens to. Notes are shifted by <see cref="Transpose"/> (the Transpose selector's shift undone,
/// so playing in the shown key sounds in the song's key); a held note's note-off goes to the key it
/// sounded as, even when the shift changed meanwhile. Sends on channel 1, or on the channel of the
/// instrument whose sound was chosen (<see cref="Select"/>).
/// </summary>
public sealed class MidiOutput : IDisposable
{
    private readonly MidiOut? _out;
    private readonly Action<int> _send;
    private readonly object _lock = new();
    private readonly Dictionary<int, int> _sounding = [];  // played key -> key sent
    private int _channel;
    private bool _localOff;
    private bool _drums;  // every key is another drum: not transposed

    public string Name { get; }

    /// <summary>Semitones every played note is shifted by.</summary>
    public int Transpose { get; set; }

    public static IReadOnlyList<string> Names()
        => Enumerable.Range(0, MidiOut.NumberOfDevices).Select(i => MidiOut.DeviceInfo(i).ProductName).ToList();

    public MidiOutput(string name)
    {
        var index = Names().ToList().IndexOf(name);
        if (index < 0) throw new InvalidOperationException($"MIDI output {name} is not connected");
        Name = name;
        _out = new MidiOut(index);
        _send = _out.Send;
    }

    /// <summary>An output that hands its messages (status, data 1 and data 2, lowest byte first) to a function, to check them.</summary>
    internal MidiOutput(string name, Action<int> send)
    {
        Name = name;
        _send = send;
    }

    /// <summary>Chooses an instrument's sound (bank select, then program change); what is played goes to its channel from now on.</summary>
    public void Select(InstrumentPreset instrument, InstrumentTone tone)
    {
        lock (_lock)
        {
            AllNotesOff();
            _channel = instrument.Channel;
            _drums = tone.IsDrumKit;
            Send(0xB0, 0, tone.Msb);
            Send(0xB0, 32, tone.Lsb);
            Send(0xC0, tone.Program, 0);
        }
    }

    /// <summary>Back to channel 1, with whatever sound the other side has there.</summary>
    public void LeaveSound()
    {
        lock (_lock)
        {
            if (_channel == 0 && !_drums) return;
            AllNotesOff();
            _channel = 0;
            _drums = false;
        }
    }

    /// <summary>
    /// Local Control, standard MIDI (controller 122): off, a keyboard no longer sounds its own keys, only what it is
    /// sent, so a key passed back to it sounds once. Sent on every channel, as the keyboard's own is not known.
    /// Some keyboards ignore it (Roland FP-60X). What it was cannot be asked; on is how MIDI instruments start,
    /// and closing the output puts it back on.
    /// </summary>
    public void SetLocalControl(bool on)
    {
        lock (_lock)
        {
            if (on != _localOff) return;
            AllNotesOff();  // before the keys change sides
            _localOff = !on;
            for (var channel = 0; channel < 16; channel++) SendRaw(0xB0 | channel | 122 << 8 | (on ? 127 : 0) << 16);
        }
    }

    /// <summary>A key from the keyboard (MIDI thread): velocity 0 is a key going up.</summary>
    public void Note(int key, int velocity)
    {
        lock (_lock)
        {
            if (_sounding.Remove(key, out var old)) Send(0x80, old, 0);
            if (velocity <= 0) return;
            var sent = Math.Clamp(key + (_drums ? 0 : Transpose), 0, 127);
            _sounding[key] = sent;
            Send(0x90, sent, velocity);
        }
    }

    /// <summary>
    /// The loop check's message (<see cref="MidiConnection.HearsItself"/>): controller 119 on channel 16,
    /// which MIDI leaves undefined, so a synth ignores it.
    /// </summary>
    internal const int Probe = 0xBF | 119 << 8 | 85 << 16;

    internal void SendProbe()
    {
        lock (_lock) SendRaw(Probe);
    }

    /// <summary>Controllers (sustain pedal, modulation) and pitch bend, passed on as they are.</summary>
    public void Control(int command, int data1, int data2)
    {
        lock (_lock) Send(command, data1, data2);
    }

    public void AllNotesOff()
    {
        lock (_lock)
        {
            foreach (var sent in _sounding.Values) Send(0x80, sent, 0);
            _sounding.Clear();
            Send(0xB0, 64, 0);   // sustain pedal up
            Send(0xB0, 123, 0);  // all notes off
        }
    }

    private void Send(int command, int data1, int data2)
        => SendRaw(command | _channel | (data1 & 0x7F) << 8 | (data2 & 0x7F) << 16);

    private void SendRaw(int message)
    {
        try { _send(message); }
        catch (MmException) { }  // the port went away: the keyboard just stops sounding
    }

    public void Dispose()
    {
        AllNotesOff();
        SetLocalControl(true);
        _out?.Dispose();
    }
}
