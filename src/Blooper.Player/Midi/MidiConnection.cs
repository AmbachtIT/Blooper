using NAudio;
using NAudio.Midi;

namespace Blooper.Player.Midi;

/// <summary>
/// A MIDI keyboard's input: keys, controllers (sustain pedal, modulation) and pitch bend, reported
/// on the MIDI thread. Through the Windows MIDI Service a device can be open in several programs
/// (a synth and this player); the old MIDI stack allowed one.
/// </summary>
public sealed class MidiConnection : IDisposable
{
    private readonly MidiIn _in;
    private readonly ManualResetEventSlim _probeHeard = new();

    public string Name { get; }

    /// <summary>A key went down (note, velocity) or up (velocity 0).</summary>
    public event Action<int, int>? Note;

    /// <summary>A controller change (0xB0, controller, value) or pitch bend (0xE0, LSB, MSB).</summary>
    public event Action<int, int, int>? Control;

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
    }

    /// <summary>
    /// Whether what is sent to the output comes back on this input: a loopback port (or a keyboard that
    /// echoes its input), where passing the keys on would never end. Port names don't tell: a real
    /// keyboard's separate in and out usually share one. Waits up to 0.3 s for a harmless message to return.
    /// </summary>
    public bool HearsItself(MidiOutput output)
    {
        _probeHeard.Reset();
        output.SendProbe();
        return _probeHeard.Wait(300);
    }

    private void OnMessage(object? sender, MidiInMessageEventArgs e)
    {
        var raw = e.RawMessage;
        if ((raw & 0xFFFFFF) == MidiOutput.Probe)
        {
            _probeHeard.Set();
            return;  // never passed on
        }
        var data1 = (raw >> 8) & 0x7F;
        var data2 = (raw >> 16) & 0x7F;
        switch (raw & 0xF0)
        {
            case 0x90: Note?.Invoke(data1, data2); break;  // velocity 0 is a key going up
            case 0x80: Note?.Invoke(data1, 0); break;
            case 0xB0: Control?.Invoke(0xB0, data1, data2); break;
            case 0xE0: Control?.Invoke(0xE0, data1, data2); break;
        }
    }

    public void Dispose()
    {
        try { _in.Stop(); } catch (MmException) { }
        _in.Dispose();
    }
}
