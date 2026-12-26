using System.Globalization;

namespace Blooper.Core.Sounds;

/// <summary>
/// A sound of a hardware instrument, chosen over MIDI by a bank select (controllers 0 and 32) and a program change.
/// </summary>
/// <param name="Section">The group it is under on the instrument ("E.Piano", "GM2").</param>
/// <param name="Program">As sent, 0-127 (the manuals count from 1).</param>
public sealed record InstrumentTone(string Section, string Name, int Msb, int Lsb, int Program)
{
    /// <summary>A General MIDI 2 rhythm bank: every key is another drum, so notes are not transposed.</summary>
    public bool IsDrumKit => Msb == 120;

    public IReadOnlyList<string> Tags { get; } = SoundTags.For(Name, Program, Msb == 120);
}

/// <summary>An instrument (or a standard many follow) whose sounds the player can choose over MIDI.</summary>
/// <param name="PortName">Part of the name of its MIDI port, to open the sound browser on it.</param>
/// <param name="Channel">The MIDI channel (0-15) that plays the instrument's own sounds.</param>
public sealed record InstrumentPreset(string Name, string PortName, int Channel, IReadOnlyList<InstrumentTone> Tones)
{
    /// <summary>
    /// The FP-60X plays what comes in on channel 4 with the tone chosen on the piano, the other channels with GM2 sounds
    /// (Roland support, "How to play the selected sound via MIDI").
    /// </summary>
    public static readonly InstrumentPreset RolandFp60X = new("Roland FP-60X", "FP-60X", Channel: 3, Read("roland-fp-60x.tsv"));

    /// <summary>Any other synth or keyboard that follows General MIDI: its 128 melodic sounds, on channel 1 (the drums are on channel 10 there).</summary>
    public static readonly InstrumentPreset GeneralMidi = new("General MIDI", "Microsoft GS Wavetable", Channel: 0, Read("general-midi.tsv"));

    public static readonly IReadOnlyList<InstrumentPreset> All = [RolandFp60X, GeneralMidi];

    public InstrumentTone? Find(int msb, int lsb, int program)
        => Tones.FirstOrDefault(t => t.Msb == msb && t.Lsb == lsb && t.Program == program);

    private static List<InstrumentTone> Read(string resource)
    {
        using var reader = new StreamReader(typeof(InstrumentPreset).Assembly.GetManifestResourceStream(resource)!);
        var tones = new List<InstrumentTone>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split('\t');
            int Number(int i) => int.Parse(f[i], CultureInfo.InvariantCulture);
            tones.Add(new InstrumentTone(f[0], f[1], Number(2), Number(3), Number(4) - 1));
        }
        return tones;
    }
}
