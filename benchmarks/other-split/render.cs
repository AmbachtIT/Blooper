#:package MeltySynth@2.4.1
// Renders note parts with a SoundFont, one stereo float WAV per part (so each part is its own
// ground truth), for the other-split experiment.
//   dotnet run render.cs -- <font.sf2> <parts.json> <out dir>
// parts.json: { "sampleRate": 44100, "seconds": 30, "parts": [ { "name": "pad", "bank": 0, "program": 89,
//   "pan": 40, "volume": 100, "notes": [ { "t": 0.0, "dur": 1.5, "key": 60, "vel": 90 } ] } ] }
using System.Text.Json;
using MeltySynth;

var font = new SoundFont(args[0]);
using var doc = JsonDocument.Parse(File.ReadAllText(args[1]));
var root = doc.RootElement;
var rate = root.GetProperty("sampleRate").GetInt32();
var seconds = root.GetProperty("seconds").GetDouble();
var tail = 2.0;  // let notes and reverb ring out
var frames = (int)((seconds + tail) * rate);
Directory.CreateDirectory(args[2]);
foreach (var part in root.GetProperty("parts").EnumerateArray())
{
    var synth = new Synthesizer(font, new SynthesizerSettings(rate) { BlockSize = 64, MaximumPolyphony = 128, EnableReverbAndChorus = true });
    var bank = part.GetProperty("bank").GetInt32();
    synth.ProcessMidiMessage(0, 0xB0, 0, bank);
    synth.ProcessMidiMessage(0, 0xC0, part.GetProperty("program").GetInt32(), 0);
    synth.ProcessMidiMessage(0, 0xB0, 10, part.GetProperty("pan").GetInt32());
    synth.ProcessMidiMessage(0, 0xB0, 7, part.GetProperty("volume").GetInt32());
    if (part.TryGetProperty("tune", out var tune))  // cents, by pitch bend (range +-2 semitones)
    {
        var bend = Math.Clamp(8192 + (int)Math.Round(tune.GetDouble() / 200 * 8192), 0, 16383);
        synth.ProcessMidiMessage(0, 0xE0, bend & 0x7F, bend >> 7);
    }
    var events = new List<(int Frame, bool On, int Key, int Vel)>();
    foreach (var n in part.GetProperty("notes").EnumerateArray())
    {
        var t = n.GetProperty("t").GetDouble(); var d = n.GetProperty("dur").GetDouble();
        var key = n.GetProperty("key").GetInt32(); var vel = n.GetProperty("vel").GetInt32();
        events.Add(((int)(t * rate), true, key, vel));
        events.Add(((int)((t + d) * rate), false, key, 0));
    }
    events.Sort((a, b) => a.Frame != b.Frame ? a.Frame.CompareTo(b.Frame) : a.On.CompareTo(b.On)); // offs first
    var left = new float[frames]; var right = new float[frames];
    var e = 0; var block = 64;
    for (var f = 0; f < frames; f += block)
    {
        while (e < events.Count && events[e].Frame < f + block)
        {
            var ev = events[e++];
            if (ev.On) synth.NoteOn(0, ev.Key, ev.Vel); else synth.NoteOff(0, ev.Key);
        }
        var n = Math.Min(block, frames - f);
        synth.Render(left.AsSpan(f, n), right.AsSpan(f, n));
    }
    var path = Path.Combine(args[2], part.GetProperty("name").GetString() + ".wav");
    using var w = new BinaryWriter(File.Create(path));
    var dataBytes = frames * 2 * 4;
    w.Write("RIFF"u8); w.Write(36 + dataBytes); w.Write("WAVE"u8);
    w.Write("fmt "u8); w.Write(16); w.Write((short)3); w.Write((short)2); w.Write(rate); w.Write(rate * 8); w.Write((short)8); w.Write((short)32);
    w.Write("data"u8); w.Write(dataBytes);
    for (var i = 0; i < frames; i++) { w.Write(left[i]); w.Write(right[i]); }
}
