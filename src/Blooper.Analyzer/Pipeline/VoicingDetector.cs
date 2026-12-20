using System.Text.Json;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Inversions: how the chord instruments voice a chord. The lowest note of the harmony stems
/// (guitar, piano, other; from E2 up, lower is bass bleed) over a chord, when it is a chord
/// tone other than the root and clearly the lowest, makes the chord an inversion ("D¹": the 3rd
/// is the lowest note). Separate from the bass player's note, which makes a slash chord
/// (<see cref="ChordDetector.AddBassNotes"/>). No reference annotates voicings, so this is
/// checked by ear, not measured.
/// </summary>
public sealed class VoicingDetector
{
    /// <summary>Stems that carry the chords' voicing.</summary>
    public static readonly string[] HarmonyStems = ["guitar", "piano", "other"];

    /// <summary>Nothing below the lowest note may have more than this share of the strongest note.</summary>
    public const double MaxBelow = 0.15;

    /// <summary>The lowest note must have at least this share of the strongest note.</summary>
    public const double MinShare = 0.5;

    /// <summary>
    /// The lowest note must be at least this strong relative to the root in the octave above it.
    /// A weaker note under the root is a string ringing (an open low E under a guitar's A chord in
    /// Help!: E2 at 0.53 of A2), not the voicing.
    /// </summary>
    public const double MinOverRoot = 0.8;

    /// <summary>MIDI note of the voicing spectrum's first value (C2).</summary>
    private const int SpectrumMidi = 36;

    /// <summary>Shorter chords are left alone: their voicing is mostly the previous chord ringing.</summary>
    public const double MinSeconds = 1.0;

    private readonly IConsoleLogger _log;

    public VoicingDetector(IConsoleLogger log) => _log = log;

    public async Task<IReadOnlyList<ChordSpan>> AddInversionsAsync(IReadOnlyList<ChordSpan> chords,
        IReadOnlyDictionary<string, string> stems, string workDir, CancellationToken ct = default)
    {
        var audio = HarmonyStems.Where(stems.ContainsKey).Select(s => stems[s]).ToList();
        if (audio.Count == 0 || chords.Count == 0) return chords;
        Directory.CreateDirectory(workDir);
        var spansJson = Path.Combine(workDir, "voicing-spans.json");
        var outJson = Path.Combine(workDir, "voicing.json");
        await File.WriteAllTextAsync(spansJson,
            JsonSerializer.Serialize(chords.Select(c => new[] { c.Start.TotalSeconds, c.End.TotalSeconds })), ct);
        try
        {
            await PythonEnvironment.RunScriptAsync("voicing.py", [outJson, "--spans", spansJson, "--audio", .. audio],
                _log, streamOutput: false, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.Warn($"  no inversions (voicing not read): {e.Message}");
            return chords;
        }
        var result = Apply(chords, await File.ReadAllTextAsync(outJson, ct));
        var count = result.Zip(chords).Count(p => p.First.Label != p.Second.Label);
        _log.Info($"  inversions: {count} of {chords.Count(c => c.Label != ChordDetector.NoChord)} chords");
        return result;
    }

    internal static IReadOnlyList<ChordSpan> Apply(IReadOnlyList<ChordSpan> chords, string voicingJson)
    {
        using var doc = JsonDocument.Parse(voicingJson);
        var rows = doc.RootElement.EnumerateArray().ToList();
        if (rows.Count != chords.Count) return chords;
        return chords.Select((c, i) =>
        {
            var row = rows[i];
            if (c.Label == ChordDetector.NoChord || (c.End - c.Start).TotalSeconds < MinSeconds
                || row.GetProperty("lowest").ValueKind != JsonValueKind.Number
                || row.GetProperty("share").GetDouble() < MinShare || row.GetProperty("below").GetDouble() > MaxBelow)
                return c;
            var lowestMidi = row.GetProperty("lowest").GetInt32();
            var lowest = lowestMidi % 12;
            var label = ChordLabel.Parse(c.Label);
            if (ChordLabel.RootOf(label.Chord) is not var (root, _)) return c;
            if (row.TryGetProperty("spectrum", out var spectrum))
            {
                var rel = spectrum.EnumerateArray().Select(v => v.GetDouble()).ToArray();
                var rootAbove = Enumerable.Range(lowestMidi + 1, 12).Where(m => m % 12 == root && m - SpectrumMidi < rel.Length)
                    .Select(m => rel[m - SpectrumMidi]).DefaultIfEmpty(0).Max();
                if (rel[lowestMidi - SpectrumMidi] < MinOverRoot * rootAbove) return c;
            }
            // the bass player on the same note: likely its bleed into the harmony stems, and the slash already says it
            if (label.Bass is not null && ChordLabel.RootOf(label.Bass) is var (bass, _) && bass == lowest) return c;
            return c with { Label = ChordLabel.WithInversion(c.Label, lowest) };
        }).ToList();
    }
}
