using Blooper.Core;

namespace Blooper.Analyzer.Library;

/// <summary>How the player plays the chords back, to check them by ear.</summary>
public enum ChordStyle
{
    /// <summary>The chord held for as long as it lasts.</summary>
    Block,
    /// <summary>The chord's notes one after another, low to high, over and over.</summary>
    ArpeggioUp,
    /// <summary>High to low.</summary>
    ArpeggioDown,
    /// <summary>Up and back down (the top and bottom notes once each turn).</summary>
    ArpeggioUpDown,
}

/// <summary>A note to play: song time in seconds, MIDI key.</summary>
public readonly record struct ChordNote(double Start, double End, int Key);

/// <summary>
/// The song's chords as notes to play: each chord voiced in root position from C3 up (a slash chord's
/// bass note below it), held (<see cref="ChordStyle.Block"/>) or as an arpeggio on the beat grid
/// (<paramref name="NotesPerBeat"/> notes a beat), moved by whole octaves.
/// </summary>
public sealed record ChordPattern(ChordStyle Style = ChordStyle.Block, int Octave = 0, int NotesPerBeat = 2)
{
    public const int MinOctave = -2, MaxOctave = 2;

    /// <summary>A chord's keys, lowest first: the bass note (slash chords), the root from C3 to B3, its tones above. Empty for "N".</summary>
    public static IReadOnlyList<int> Voicing(string label, int octave = 0)
    {
        var parsed = ChordLabel.Parse(label);
        if (ChordLabel.RootOf(parsed.Chord) is not var (root, suffix)) return [];
        var tones = ChordLabel.TonesOf(suffix) ?? ChordLabel.TonesOf(suffix.StartsWith('m') && !suffix.StartsWith("maj") ? "m" : "")!;
        var low = 48 + root + 12 * octave;
        var keys = new List<int> { low };
        keys.AddRange(tones.Select(t => low + t));
        if (parsed.Bass is { } bass && ChordLabel.RootOf(bass) is var (b, _) && b != root)
            keys.Insert(0, low - 12 + ((b - root) % 12 + 12) % 12);  // the bass note below the chord
        return keys.Where(k => k is >= 0 and <= 127).ToList();
    }

    /// <summary>Every note of the song's chords in this pattern, by start time.</summary>
    public IReadOnlyList<ChordNote> Notes(AnalysisManifest manifest)
    {
        var notes = new List<ChordNote>();
        var beats = ChordEditor.Beats(manifest).Select(b => b.TotalSeconds).ToArray();
        foreach (var run in ChordEditor.Runs(manifest))
        {
            var keys = Voicing(run.Label, Octave);
            if (keys.Count == 0) continue;
            var (start, end) = (run.Start.TotalSeconds, run.End.TotalSeconds);
            if (Style == ChordStyle.Block)
            {
                notes.AddRange(keys.Select(k => new ChordNote(start, end, k)));
                continue;
            }
            var order = Style switch
            {
                ChordStyle.ArpeggioDown => keys.Reverse().ToList(),
                ChordStyle.ArpeggioUpDown when keys.Count > 2 => keys.Concat(keys.Skip(1).Take(keys.Count - 2).Reverse()).ToList(),
                _ => keys.ToList(),
            };
            var steps = Steps(beats, start, end);
            for (var i = 0; i < steps.Count; i++)
                notes.Add(new ChordNote(steps[i], i + 1 < steps.Count ? steps[i + 1] : end, order[i % order.Count]));
        }
        return notes.OrderBy(n => n.Start).ThenBy(n => n.Key).ToList();
    }

    // The arpeggio's note times in [start, end): the beats there, each cut into NotesPerBeat; the chord's
    // start counts as a step when it falls between beats (a change off the grid).
    private List<double> Steps(double[] beats, double start, double end)
    {
        var steps = new List<double> { start };
        var per = Math.Max(1, NotesPerBeat);
        for (var i = 0; i < beats.Length; i++)
        {
            var next = i + 1 < beats.Length ? beats[i + 1] : beats[i] + (i > 0 ? beats[i] - beats[i - 1] : 0.5);
            for (var k = 0; k < per; k++)
            {
                var t = beats[i] + (next - beats[i]) * k / per;
                if (t > start + 0.02 && t < end - 0.02) steps.Add(t);
            }
        }
        return steps;
    }
}
