using MeltySynth;

namespace Blooper.Analyzer.Sounds;

/// <summary>A SoundFont preset as General MIDI sees it; bank 128 is a drum kit.</summary>
public sealed record FontPreset(string Name, int Bank, int Program)
{
    public string Id => $"{Bank}:{Program}";
    /// <summary>Bank 128 (GS), or a kit a font keeps in another bank ("Jazz Kit" in bank 120 or 127).</summary>
    public bool IsDrumKit => Bank >= 120 || Name.EndsWith(" Kit", StringComparison.OrdinalIgnoreCase) || Name.Contains("Drum", StringComparison.OrdinalIgnoreCase);

    /// <summary>GM programs 120-127: sound effects (seashore, helicopter...), not instruments to play a part.</summary>
    public bool IsSoundEffect => !IsDrumKit && Program >= 120;

    /// <summary>GM programs 32-39: basses.</summary>
    public bool IsBass => !IsDrumKit && Program is >= 32 and <= 39;
}

/// <summary>Renders SoundFont presets offline (MeltySynth): a reference phrase per preset, to hear what it sounds like.</summary>
public static class PresetRenderer
{
    public const int SampleRate = 48000;

    /// <summary>Recipe version of <see cref="ReferenceNotes"/>: cached embeddings of another version are stale.</summary>
    public const int ReferenceVersion = 1;

    public static IReadOnlyList<FontPreset> Presets(SoundFont font)
        => font.Presets.Select(p => new FontPreset(p.Name.Trim(), p.BankNumber, p.PatchNumber))
            .OrderBy(p => p.Bank).ThenBy(p => p.Program).ToList();

    public static string BankName(SoundFont font, string path)
        => string.IsNullOrWhiteSpace(font.Info.BankName) ? Path.GetFileNameWithoutExtension(path) : font.Info.BankName.Trim();

    /// <summary>
    /// A short phrase that shows how a preset sounds as a part: two held chords (C, Am) and a
    /// melody line, around middle C; a bass plays single notes two octaves lower. 8 s with the tail.
    /// </summary>
    public static IReadOnlyList<(double Start, double Length, int Key)> ReferenceNotes(FontPreset preset)
    {
        if (preset.IsBass)
            return [(0, 0.9, 36), (1, 0.9, 36), (2, 0.9, 45), (3, 0.9, 45), (4, 0.45, 41), (4.5, 0.45, 43), (5, 0.45, 45), (5.5, 0.45, 48), (6, 1.0, 36)];
        var notes = new List<(double, double, int)>();
        foreach (var key in new[] { 60, 64, 67 }) notes.Add((0, 1.9, key));
        foreach (var key in new[] { 57, 60, 64 }) notes.Add((2, 1.9, key));
        int[] melody = [72, 74, 76, 79, 76, 74, 72];
        for (var i = 0; i < melody.Length; i++) notes.Add((4 + i * 0.4, 0.38, melody[i]));
        return notes;
    }

    /// <summary>Renders notes with a preset into a 16-bit stereo WAV.</summary>
    public static void Render(SoundFont font, FontPreset preset, IReadOnlyList<(double Start, double Length, int Key)> notes, double seconds, string wavPath)
    {
        var synth = new Synthesizer(font, new SynthesizerSettings(SampleRate) { BlockSize = 64, MaximumPolyphony = 64 });
        var channel = preset.IsDrumKit ? 9 : 0;
        synth.ProcessMidiMessage(channel, 0xB0, 0, preset.IsDrumKit ? 0 : preset.Bank);
        synth.ProcessMidiMessage(channel, 0xC0, preset.Program, 0);

        var events = notes.SelectMany(n => new[] { (Time: n.Start, On: true, n.Key), (Time: n.Start + n.Length, On: false, n.Key) })
            .OrderBy(e => e.Time).ThenBy(e => e.On).ToList();
        var total = (int)(seconds * SampleRate);
        var left = new float[total];
        var right = new float[total];
        var done = 0;
        foreach (var e in events.Append((Time: seconds, On: false, Key: -1)))
        {
            var until = Math.Min(total, (int)(e.Time * SampleRate));
            if (until > done)
            {
                synth.Render(left.AsSpan(done, until - done), right.AsSpan(done, until - done));
                done = until;
            }
            if (e.Key < 0) break;
            if (e.On) synth.NoteOn(channel, e.Key, 100); else synth.NoteOff(channel, e.Key);
        }
        WriteWav(wavPath, left, right);
    }

    private static void WriteWav(string path, float[] left, float[] right)
    {
        var peak = Math.Max(left.Max(MathF.Abs), right.Max(MathF.Abs));
        var scale = peak > 0 ? 0.9f / peak * 32767 : 0;
        using var w = new BinaryWriter(File.Create(path));
        var bytes = left.Length * 4;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(SampleRate); w.Write(SampleRate * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        for (var i = 0; i < left.Length; i++)
        {
            w.Write((short)Math.Clamp(left[i] * scale, -32768, 32767));
            w.Write((short)Math.Clamp(right[i] * scale, -32768, 32767));
        }
    }
}
