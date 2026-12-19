using System.Text.RegularExpressions;
using NAudio;
using NAudio.Midi;

namespace Blooper.Player.Midi;

/// <summary>
/// A MIDI keyboard: its input (notes, reported on the MIDI thread) and, when the same device has
/// an output port, the transpose messages sent to it. Through the Windows MIDI Service a device
/// can be open in several programs (a synth and this player); the old MIDI stack allowed one.
/// </summary>
public sealed partial class MidiConnection : IDisposable
{
    private readonly MidiIn _in;
    private readonly MidiOut? _out;

    public string Name { get; }
    public bool CanTranspose => _out is not null;

    /// <summary>A key went down (note, velocity) or up (velocity 0); raised on the MIDI thread.</summary>
    public event Action<int, int>? Note;

    public static IReadOnlyList<string> InputNames()
        => Enumerable.Range(0, MidiIn.NumberOfDevices).Select(i => MidiIn.DeviceInfo(i).ProductName).ToList();

    public MidiConnection(string name)
    {
        var index = InputNames().ToList().IndexOf(name);
        if (index < 0) throw new InvalidOperationException($"MIDI device {name} is not connected");
        Name = name;
        _in = new MidiIn(index);
        _in.MessageReceived += OnMessage;
        _in.Start();

        // the output port of the same device: same name, or the same name less MIDIIN/MIDIOUT
        var key = Normalize(name);
        for (var i = 0; i < MidiOut.NumberOfDevices; i++)
            if (Normalize(MidiOut.DeviceInfo(i).ProductName) == key)
            {
                try { _out = new MidiOut(i); } catch (MmException) { }  // in use elsewhere: no transposing
                break;
            }
    }

    private static string Normalize(string name) => PortWord().Replace(name, "").Trim().ToLowerInvariant();

    [GeneratedRegex(@"\bMIDI(IN|OUT)\d*\b", RegexOptions.IgnoreCase)]
    private static partial Regex PortWord();

    private void OnMessage(object? sender, MidiInMessageEventArgs e)
    {
        switch (e.MidiEvent)
        {
            case NoteOnEvent on:
                Note?.Invoke(on.NoteNumber, on.Velocity);  // velocity 0 is a key going up
                break;
            case NoteEvent off when off.CommandCode == MidiCommandCode.NoteOff:
                Note?.Invoke(off.NoteNumber, 0);
                break;
        }
    }

    /// <summary>
    /// Shifts what the keyboard sounds by whole semitones (0 resets it), with the two standard
    /// messages: Universal SysEx Master Coarse Tuning (F0 7F 7F 04 04 00 mm F7) and Channel Coarse
    /// Tuning (RPN 0,2) on all 16 channels. A keyboard with its own sounds or a synth follows
    /// them; a controller without a sound engine ignores them. The notes it sends do not change.
    /// </summary>
    public void Transpose(int semitones)
    {
        if (_out is null) return;
        var value = Math.Clamp(64 + semitones, 0, 127);
        try
        {
            _out.SendBuffer([0xF0, 0x7F, 0x7F, 0x04, 0x04, 0x00, (byte)value, 0xF7]);
            for (var channel = 1; channel <= 16; channel++)
            {
                void Cc(int controller, int v) => _out.Send(MidiMessage.ChangeControl(controller, v, channel).RawData);
                Cc(101, 0); Cc(100, 2);    // RPN 0,2: channel coarse tuning
                Cc(6, value); Cc(38, 0);   // data entry: semitones around 64
                Cc(101, 127); Cc(100, 127);  // RPN null, so later data entry changes nothing
            }
        }
        catch (MmException) { }  // the device went away; the input reports nothing either
    }

    public void Dispose()
    {
        try { _in.Stop(); } catch (MmException) { }
        _in.Dispose();
        if (_out is not null)
        {
            Transpose(0);
            _out.Dispose();
        }
    }
}
