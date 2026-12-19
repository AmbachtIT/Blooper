using Blooper.Core;

namespace Blooper.Player.Song;

/// <summary>One bar of the song: its time span, its section and its beats.</summary>
public sealed record Bar(int Index, double Start, double End, int Section, int Beats, bool FirstOfSection);

/// <summary>
/// The grid's horizontal axis: every bar is equally wide, so a section's width is its number of
/// bars, whatever its tempo. Song time maps to x within the bar it falls in; time before the first
/// bar is at its start and after the last bar at its end.
/// </summary>
public sealed class BarTimeline
{
    public IReadOnlyList<Bar> Bars { get; }
    public IReadOnlyList<Chapter> Sections { get; }

    /// <summary>Pixels per bar.</summary>
    public double BarWidth { get; set; } = 110;

    public double TotalWidth => Bars.Count * BarWidth;

    public BarTimeline(AnalysisManifest manifest)
    {
        Sections = manifest.Chapters;
        var bars = new List<Bar>();
        foreach (var chapter in manifest.Chapters)
            for (var i = 0; i < chapter.Measures.Count; i++)
            {
                var m = chapter.Measures[i];
                bars.Add(new Bar(bars.Count, m.Start.TotalSeconds, m.End.TotalSeconds, chapter.Index,
                    Math.Max(1, m.Beats.Count), i == 0));
            }
        Bars = bars;
    }

    /// <summary>The bar playing at time t (the first or last bar outside them), or -1 without bars.</summary>
    public int BarAt(double t)
    {
        if (Bars.Count == 0) return -1;
        int lo = 0, hi = Bars.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (Bars[mid].Start <= t) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    public double TimeToX(double t)
    {
        var i = BarAt(t);
        if (i < 0) return 0;
        var bar = Bars[i];
        var frac = bar.End > bar.Start ? Math.Clamp((t - bar.Start) / (bar.End - bar.Start), 0, 1) : 0;
        return (i + frac) * BarWidth;
    }

    public double XToTime(double x)
    {
        if (Bars.Count == 0) return 0;
        var i = Math.Clamp((int)Math.Floor(x / BarWidth), 0, Bars.Count - 1);
        var frac = Math.Clamp(x / BarWidth - i, 0, 1);
        return Bars[i].Start + frac * (Bars[i].End - Bars[i].Start);
    }

    /// <summary>Index into <see cref="Sections"/> of the section playing at time t.</summary>
    public int SectionAt(double t)
    {
        var bar = BarAt(t);
        if (bar < 0) return -1;
        for (var s = 0; s < Sections.Count; s++)
            if (Sections[s].Index == Bars[bar].Section) return s;
        return -1;
    }

    /// <summary>x of a section's left edge and its width.</summary>
    public (double X, double Width) SectionBox(int section)
    {
        var first = Bars.FirstOrDefault(b => b.Section == Sections[section].Index);
        if (first is null) return (0, 0);
        return (first.Index * BarWidth, Sections[section].Measures.Count * BarWidth);
    }
}
