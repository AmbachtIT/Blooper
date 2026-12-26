using NAudio;
using NAudio.Midi;

namespace Blooper.Player.Midi;

/// <summary>
/// A MIDI output the keyboard's notes are sent to, next to or instead of the player's own sound: a hardware synth,
/// or a virtual port (Windows MIDI Services loopback, loopMIDI) that a software synth (KORG M1)
/// listens to. Notes are shifted by <see cref="Transpose"/> (the Transpose selector's shift undone,
/// so playing in the shown key sounds in the song's key); a held note's note-off goes to the key it
/// sounded as, even when the shift changed meanwhile. Sends on channel 1.
/// </summary>
public sealed class MidiOutput : IDisposable
{
    private readonly MidiOut _out;
    private readonly object _lock = new();
    private readonly Dictionary<int, int> _sounding = [];  // played key -> key sent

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
    }

    /// <summary>A key from the keyboard (MIDI thread): velocity 0 is a key going up.</summary>
    public void Note(int key, int velocity)
    {
        lock (_lock)
        {
            if (_sounding.Remove(key, out var old)) Send(0x80, old, 0);
            if (velocity <= 0) return;
            var sent = Math.Clamp(key + Transpose, 0, 127);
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
        lock (_lock) Send(Probe & 0xFF, Probe >> 8 & 0x7F, Probe >> 16 & 0x7F);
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
    {
        try { _out.Send(command | (data1 & 0x7F) << 8 | (data2 & 0x7F) << 16); }
        catch (MmException) { }  // the port went away: the keyboard just stops sounding
    }

    public void Dispose()
    {
        AllNotesOff();
        _out.Dispose();
    }
}
