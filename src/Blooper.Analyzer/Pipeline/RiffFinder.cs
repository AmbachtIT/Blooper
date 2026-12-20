using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Finds riffs in the transcribed notes of the instrument stems: per chapter and stem, a line (one
/// note per onset: the top note of a chord, the lowest for bass and guitar) on the chapter's beat grid that repeats every 1, 2 or 4 bars. The riff is what most repeats
/// agree on, so a note the transcription missed or added in one repeat does not count.
/// </summary>
public static class RiffFinder
{
    /// <summary>Notes quieter than this are mostly bleed and ringing.</summary>
    public const double MinVelocity = 0.3;
    /// <summary>How much the repeats must agree with the pattern (note F1, averaged): below this the
    /// patterns found in library songs were untidy (octave slips, stray notes).</summary>
    public const double MinAgreement = 0.7;
    /// <summary>Notes per bar the pattern needs at least: a held pad that repeats is no riff.</summary>
    public const double MinNotesPerBar = 2;
    public const int MinRepeats = 3;
    public const int MinNotes = 3;
    private const int SlotsPerBeat = 4;  // 16ths

    private static readonly int[] Lengths = [1, 2, 4];

    public static Chapter[] Find(IReadOnlyList<Chapter> chapters, IReadOnlyList<StemNotes> stems)
        => chapters.Select(c => c with { Riffs = stems.Select(s => FindIn(c, s)).OfType<Riff>().ToList() }).ToArray();

    internal readonly record struct Event(int Slot, int Midi, double Beats);

    public static Riff? FindIn(Chapter chapter, StemNotes stem)
    {
        var measures = chapter.Measures;
        if (measures.Count < MinRepeats) return null;
        var beatsPerBar = measures.GroupBy(m => m.Beats.Count).MaxBy(g => g.Count())!.Key;
        if (beatsPerBar < 2) return null;
        var notes = stem.Notes.Where(n => n.Start >= chapter.Start && n.Start < chapter.End && n.Velocity >= MinVelocity)
            .OrderBy(n => n.Start).ToList();
        // one note per onset, three ways (the top, the lowest or the loudest note of what starts together:
        // a riff in chords, a riff under a pad, a riff with a pad above it); the line that repeats best wins
        Riff? best = null;
        // on a tie the stem's own way wins: the root for bass and guitar, the top line for the rest
        var picks = stem.Stem is "bass" or "guitar"
            ? new[] { LinePick.Lowest, LinePick.Top, LinePick.Loudest }
            : new[] { LinePick.Top, LinePick.Lowest, LinePick.Loudest };
        foreach (var pick in picks)
        {
            var riff = FindInLine(chapter, stem.Stem, SingleLine(notes, pick), beatsPerBar);
            if (riff is not null && (best is null || riff.Agreement > best.Agreement)) best = riff;
        }
        return best;
    }

    internal enum LinePick { Top, Lowest, Loudest }

    private static Riff? FindInLine(Chapter chapter, string stemName, List<PlayedNote> line, int beatsPerBar)
    {
        var measures = chapter.Measures;
        if (line.Count < MinNotes * MinRepeats) return null;

        // per bar: the notes on its 16th grid (bars of another length are left out)
        var bars = new List<Event>?[measures.Count];
        foreach (var n in line)
        {
            var bar = FindBar(measures, n.Start);
            if (bar < 0 || measures[bar].Beats.Count != beatsPerBar) continue;
            var position = BeatPosition(measures[bar], n.Start);
            var slot = (int)Math.Round(position * SlotsPerBeat);
            if (slot >= beatsPerBar * SlotsPerBeat) continue;  // rounds into the next bar
            var beats = BeatPosition(measures[bar], n.End, extend: true) - position;
            (bars[bar] ??= []).Add(new Event(slot, n.Midi, Math.Max(beats, 0.25)));
        }

        Riff? best = null;
        foreach (var length in Lengths)
        {
            for (var offset = 0; offset < length; offset++)
            {
                var riff = TryLength(stemName, bars, beatsPerBar, length, offset);
                if (riff is not null && (best is null || riff.Agreement > best.Agreement + 0.05)) best = riff;
            }
            if (best is not null && best.Bars == length && best.Agreement >= 0.85) break;  // a shorter pattern is clear enough
        }
        return best;
    }

    private static Riff? TryLength(string stem, List<Event>?[] bars, int beatsPerBar, int length, int offset)
    {
        var slotsPerBar = beatsPerBar * SlotsPerBeat;
        var windows = new List<List<Event>>();
        for (var start = offset; start + length <= bars.Length; start += length)
        {
            var events = new List<Event>();
            for (var b = 0; b < length; b++)
                foreach (var e in bars[start + b] ?? []) events.Add(e with { Slot = e.Slot + b * slotsPerBar });
            windows.Add(events);
        }
        var active = windows.Where(w => w.Count > 0).ToList();  // a bar of rest is no repeat; a sparse bar is
        if (active.Count < MinRepeats || active.Count < windows.Count / 2.0) return null;

        // the pattern: notes (pitch, slot within a 16th) that most repeats have
        var pattern = new List<Event>();
        var need = (int)Math.Ceiling(active.Count * 0.5);
        foreach (var group in active.SelectMany(w => w).GroupBy(e => e.Midi))
        {
            var bySlot = group.OrderBy(e => e.Slot).ToList();
            var used = new bool[bySlot.Count];
            for (var i = 0; i < bySlot.Count; i++)
            {
                if (used[i]) continue;
                var near = Enumerable.Range(i, bySlot.Count - i).Where(j => !used[j] && bySlot[j].Slot - bySlot[i].Slot <= 1).ToList();
                var count = active.Count(w => w.Any(e => e.Midi == group.Key && Math.Abs(e.Slot - bySlot[i].Slot) <= 1));
                foreach (var j in near) used[j] = true;
                if (count < need) continue;
                var slot = near.GroupBy(j => bySlot[j].Slot).MaxBy(g => g.Count())!.Key;
                var beats = near.Select(j => bySlot[j].Beats).Order().ElementAt(near.Count / 2);
                pattern.Add(new Event(slot, group.Key, beats));
            }
        }
        pattern = pattern.OrderBy(e => e.Slot).ToList();
        if (pattern.Count < Math.Max(MinNotes, MinNotesPerBar * length) || pattern.Select(e => e.Midi).Distinct().Count() < 2) return null;

        var agreement = active.Average(w => Agreement(w, pattern));
        if (agreement < MinAgreement) return null;
        var firstBar = offset + windows.IndexOf(active[0]) * length;
        return new Riff(stem, length, firstBar,
            pattern.Select(e => new RiffNote(e.Slot / (double)SlotsPerBeat, Math.Round(e.Beats * SlotsPerBeat) / SlotsPerBeat, e.Midi)).ToList(),
            active.Count, Math.Round(agreement, 2));
    }

    /// <summary>Note F1 of one repeat against the pattern: same pitch, within a 16th.</summary>
    internal static double Agreement(IReadOnlyList<Event> window, IReadOnlyList<Event> pattern)
    {
        var used = new bool[pattern.Count];
        var hits = 0;
        foreach (var e in window)
            for (var i = 0; i < pattern.Count; i++)
                if (!used[i] && pattern[i].Midi == e.Midi && Math.Abs(pattern[i].Slot - e.Slot) <= 1) { used[i] = true; hits++; break; }
        return hits == 0 ? 0 : 2.0 * hits / (window.Count + pattern.Count);
    }

    /// <summary>One note per onset: of the notes starting together (within 40 ms: octaves, power
    /// chords, doubled lines, a pad's chord), the top, the lowest or the loudest.</summary>
    internal static List<PlayedNote> SingleLine(IReadOnlyList<PlayedNote> notes, LinePick pick)
    {
        var line = new List<PlayedNote>();
        for (var i = 0; i < notes.Count;)
        {
            var j = i;
            while (j < notes.Count && (notes[j].Start - notes[i].Start).TotalSeconds < 0.04) j++;
            var group = notes.Skip(i).Take(j - i);
            line.Add(pick switch
            {
                LinePick.Lowest => group.MinBy(n => n.Midi)!,
                LinePick.Top => group.MaxBy(n => n.Midi)!,
                _ => group.MaxBy(n => n.Velocity)!,
            });
            i = j;
        }
        return line;
    }

    private static int FindBar(IReadOnlyList<Measure> measures, TimeSpan t)
    {
        for (var i = 0; i < measures.Count; i++)
            if (t >= measures[i].Start - TimeSpan.FromMilliseconds(60) && t < measures[i].End - TimeSpan.FromMilliseconds(60)) return i;
        return -1;
    }

    /// <summary>Position in beats from the bar's downbeat, interpolated between its beats.</summary>
    private static double BeatPosition(Measure m, TimeSpan t, bool extend = false)
    {
        var beats = m.Beats.Select(b => b.TotalSeconds).Append(m.End.TotalSeconds).ToList();
        var x = t.TotalSeconds;
        if (x <= beats[0]) return (x - beats[0]) / (beats[1] - beats[0]);
        for (var i = 0; i + 1 < beats.Count; i++)
            if (x < beats[i + 1]) return i + (x - beats[i]) / (beats[i + 1] - beats[i]);
        var period = beats[^1] - beats[^2];
        return extend ? beats.Count - 1 + (x - beats[^1]) / period : beats.Count - 1;
    }
}
