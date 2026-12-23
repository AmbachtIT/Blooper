using Blooper.Core;

namespace Blooper.Analyzer.Library;

/// <summary>
/// Hand edits of a song's chords (the player's edit mode). Chords are stored per chapter as spans;
/// an edit paints one label over a stretch of time (splitting the spans it cuts, and crossing chapter
/// boundaries), so a chord change can move to another beat and a chord can get another name.
/// Every edit sets <see cref="AnalysisManifest.ChordsEdited"/>.
/// </summary>
public static class ChordEditor
{
    /// <summary>A chord as heard: consecutive spans of one label, across chapters.</summary>
    public sealed record Run(string Label, TimeSpan Start, TimeSpan End);

    /// <summary>The song's chords as runs, in time order ("N", no chord, included).</summary>
    public static IReadOnlyList<Run> Runs(AnalysisManifest manifest)
    {
        var runs = new List<Run>();
        foreach (var span in manifest.Chapters.SelectMany(c => c.Chords).OrderBy(s => s.Start))
            if (runs.Count > 0 && runs[^1].Label == span.Label && span.Start - runs[^1].End < TimeSpan.FromMilliseconds(5))
                runs[^1] = runs[^1] with { End = span.End };
            else runs.Add(new Run(span.Label, span.Start, span.End));
        return runs;
    }

    /// <summary>The run playing at a time, or null.</summary>
    public static Run? RunAt(AnalysisManifest manifest, TimeSpan time)
        => Runs(manifest).FirstOrDefault(r => r.Start <= time && time < r.End);

    /// <summary>Every beat of the song, in order (pickups included).</summary>
    public static IReadOnlyList<TimeSpan> Beats(AnalysisManifest manifest)
        => manifest.Chapters.SelectMany(c => c.Measures).SelectMany(m => m.Beats).Distinct().Order().ToList();

    /// <summary>The beat nearest to a time (the time itself when the song has no beats).</summary>
    public static TimeSpan Snap(AnalysisManifest manifest, TimeSpan time)
    {
        var beats = Beats(manifest);
        return beats.Count == 0 ? time : beats.MinBy(b => Math.Abs((b - time).Ticks));
    }

    /// <summary>The label over [from, to): the spans there are cut out and one span of the label put in, per chapter.</summary>
    public static AnalysisManifest Paint(AnalysisManifest manifest, TimeSpan from, TimeSpan to, string label)
    {
        if (to <= from) return manifest;
        var chapters = manifest.Chapters.Select(c =>
        {
            var a = from > c.Start ? from : c.Start;
            var b = to < c.End ? to : c.End;
            if (b <= a) return c;
            var spans = new List<ChordSpan>();
            foreach (var s in c.Chords)
            {
                if (s.End <= a || s.Start >= b) { spans.Add(s); continue; }
                if (s.Start < a) spans.Add(s with { End = a });
                if (s.End > b) spans.Add(s with { Start = b });
            }
            spans.Add(new ChordSpan(a, b, label));
            return c with { Chords = spans.OrderBy(s => s.Start).ToList() };
        }).ToList();
        return manifest with { Chapters = chapters, ChordsEdited = DateTimeOffset.Now };
    }

    /// <summary>The chord playing at a time gets another label, over its whole length.</summary>
    public static AnalysisManifest Change(AnalysisManifest manifest, TimeSpan at, string label)
        => RunAt(manifest, at) is { } run && run.Label != label ? Paint(manifest, run.Start, run.End, label) : manifest;

    /// <summary>
    /// Moves the change to the chord that starts at <paramref name="runStart"/> to <paramref name="newStart"/>:
    /// earlier, it takes over the end of the chord before it; later, the chord before it lasts longer.
    /// The move stays inside the two chords (each keeps at least a beat); returns the manifest unchanged when
    /// there is nothing to move.
    /// </summary>
    public static AnalysisManifest MoveChange(AnalysisManifest manifest, TimeSpan runStart, TimeSpan newStart)
    {
        var runs = Runs(manifest);
        var i = runs.ToList().FindIndex(r => Math.Abs((r.Start - runStart).TotalMilliseconds) < 5);
        if (i <= 0) return manifest;
        var (before, run) = (runs[i - 1], runs[i]);
        var target = Clamp(manifest, before, run, newStart);
        if (target == run.Start) return manifest;
        return target < run.Start
            ? Paint(manifest, target, run.Start, run.Label)
            : Paint(manifest, run.Start, target, before.Label);
    }

    /// <summary>Where a change between two chords can go: from a beat after the first's start to a beat before the second's end.</summary>
    public static TimeSpan Clamp(AnalysisManifest manifest, Run before, Run run, TimeSpan time)
    {
        var beats = Beats(manifest);
        var low = beats.FirstOrDefault(b => b > before.Start + TimeSpan.FromMilliseconds(5), before.Start);
        var high = beats.LastOrDefault(b => b < run.End - TimeSpan.FromMilliseconds(5), run.End);
        if (low > run.Start) low = run.Start;
        if (high < run.Start) high = run.Start;
        return time < low ? low : time > high ? high : time;
    }

    /// <summary>
    /// Every chord labelled <paramref name="from"/> gets <paramref name="to"/> instead, in the whole song or only
    /// in the chapters given (indexes). Labels must match exactly ("D/F#" is not "D"). Unchanged when none is there.
    /// </summary>
    public static AnalysisManifest ReplaceAll(AnalysisManifest manifest, string from, string to, IReadOnlySet<int>? chapters = null)
    {
        if (from == to) return manifest;
        var changed = false;
        var result = manifest.Chapters.Select((c, i) =>
        {
            if (chapters is not null && !chapters.Contains(i) || c.Chords.All(s => s.Label != from)) return c;
            changed = true;
            return c with { Chords = c.Chords.Select(s => s.Label == from ? s with { Label = to } : s).ToList() };
        }).ToList();
        return changed ? manifest with { Chapters = result, ChordsEdited = DateTimeOffset.Now } : manifest;
    }

    /// <summary>The song's chords (not "N") with how many times each is played (runs), most played first.</summary>
    public static IReadOnlyList<(string Label, int Count)> Used(AnalysisManifest manifest, IReadOnlySet<int>? chapters = null)
        => Runs(chapters is null ? manifest : manifest with { Chapters = manifest.Chapters.Where((_, i) => chapters.Contains(i)).ToList() })
            .Where(r => r.Label != "N").GroupBy(r => r.Label)
            .Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();

    /// <summary>The chords one could mean instead, by root: every quality the chord vocabulary knows.</summary>
    public static readonly string[] Qualities = ["", "m", "7", "maj7", "m7", "sus2", "sus4", "dim", "aug", "5"];

    /// <summary>The key's own chords (triads on each degree of the major or natural minor scale), by root.</summary>
    public static IReadOnlyList<string> Diatonic(Scale key)
    {
        var tonic = ChordLabel.RootOf(key.Tonic)?.Root ?? 0;
        var minor = key.Mode.Equals("minor", StringComparison.OrdinalIgnoreCase);
        int[] steps = minor ? [0, 2, 3, 5, 7, 8, 10] : [0, 2, 4, 5, 7, 9, 11];
        string[] kinds = minor ? ["m", "dim", "", "m", "m", "", ""] : ["", "m", "m", "", "", "m", "dim"];
        return steps.Select((s, i) => ChordLabel.NoteNames[(tonic + s) % 12] + kinds[i]).ToList();
    }
}
