using Blooper.Core;

namespace Blooper.Player.Song;

/// <summary>
/// One bar of the song: its time span, its section and its beats. Units is its width in bars: its
/// beats over the song's beats per bar (1 for a whole bar, 0.25 for a one-beat pickup in 4/4).
/// </summary>
public sealed record Bar(int Index, double Start, double End, int Section, int Beats, bool FirstOfSection)
{
    public bool Pickup { get; init; }
    public double Units { get; init; } = 1;
}

/// <summary>Where a time falls: before the first bar (an intro without a beat), in the bars, or after the last.</summary>
public enum TimelinePart { Intro, Bars, Outro }

/// <summary>
/// The grid's horizontal axis: a bar is as wide as its beats (a whole bar of the song's meter is
/// <see cref="BarWidth"/>, a pickup of one beat in 4/4 a quarter of it), whatever its tempo, so a
/// section's width is its number of bars and the playhead moves at the same speed per beat. Song time
/// maps to x within the bar it falls in. What comes before the first bar and after the last (sound
/// without a beat: Time's clocks, a fade-out) is an intro and an outro, as wide as their length in
/// bars of the song's usual duration.
/// </summary>
public sealed class BarTimeline
{
    /// <summary>An intro or outro shorter than this many seconds is left out (squeezed onto the first or last bar line).</summary>
    public const double MinEdgeSeconds = 0.5;

    public IReadOnlyList<Bar> Bars { get; }
    public IReadOnlyList<Chapter> Sections { get; }

    /// <summary>Beats in a whole bar (the most common bar length).</summary>
    public int BeatsPerBar { get; }

    /// <summary>Pixels per whole bar.</summary>
    public double BarWidth { get; set; } = 110;

    /// <summary>The song's length in seconds.</summary>
    public double Duration { get; }

    /// <summary>Seconds before the first bar shown as an intro (0 without one).</summary>
    public double IntroSeconds { get; }

    /// <summary>Seconds after the last bar shown as an outro (0 without one).</summary>
    public double OutroSeconds { get; }

    public bool HasIntro => IntroSeconds > 0;
    public bool HasOutro => OutroSeconds > 0;

    // left edge of every bar in bar units (after the intro), and the end of the last one
    private readonly double[] _units;
    private readonly double _introUnits;
    private readonly double _outroUnits;

    public double TotalWidth => (_units[^1] + _outroUnits) * BarWidth;

    public BarTimeline(AnalysisManifest manifest, double duration)
    {
        Sections = manifest.Chapters;
        Duration = duration;
        var counts = manifest.Chapters.SelectMany(c => c.Measures).Where(m => !m.Pickup).Select(m => m.Beats.Count).Where(n => n > 0).ToList();
        BeatsPerBar = counts.Count == 0 ? 4 : counts.GroupBy(n => n).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
        var bars = new List<Bar>();
        foreach (var chapter in manifest.Chapters)
            for (var i = 0; i < chapter.Measures.Count; i++)
            {
                var m = chapter.Measures[i];
                var beats = Math.Max(1, m.Beats.Count);
                bars.Add(new Bar(bars.Count, m.Start.TotalSeconds, m.End.TotalSeconds, chapter.Index, beats, i == 0)
                {
                    Pickup = m.Pickup,
                    Units = beats / (double)BeatsPerBar,
                });
            }
        Bars = bars;

        if (bars.Count > 0)
        {
            // the intro and outro are as wide as their length in bars of the song's usual duration
            var wholeBars = bars.Where(b => !b.Pickup && b.Beats == BeatsPerBar && b.End > b.Start).Select(b => b.End - b.Start).Order().ToList();
            var barSeconds = wholeBars.Count > 0 ? wholeBars[wholeBars.Count / 2] : 2.0;
            if (bars[0].Start >= MinEdgeSeconds) IntroSeconds = bars[0].Start;
            if (duration - bars[^1].End >= MinEdgeSeconds) OutroSeconds = duration - bars[^1].End;
            _introUnits = IntroSeconds / barSeconds;
            _outroUnits = OutroSeconds / barSeconds;
        }
        _units = new double[bars.Count + 1];
        _units[0] = _introUnits;
        for (var i = 0; i < bars.Count; i++) _units[i + 1] = _units[i] + bars[i].Units;
    }

    /// <summary>x of a bar's left edge (of the end of the last bar for i == Bars.Count).</summary>
    public double BarX(int i) => _units[Math.Clamp(i, 0, _units.Length - 1)] * BarWidth;

    /// <summary>A bar's width in pixels.</summary>
    public double BarPixels(int i) => Bars[i].Units * BarWidth;

    /// <summary>The intro's x span (left edge 0) and the outro's; width 0 without one.</summary>
    public (double X, double Width) IntroBox => (0, _introUnits * BarWidth);
    public (double X, double Width) OutroBox => (BarX(Bars.Count), _outroUnits * BarWidth);

    /// <summary>Whether time t is in the intro, the bars or the outro (an intro or outro too short to show counts as bars).</summary>
    public TimelinePart PartAt(double t)
    {
        if (Bars.Count == 0) return TimelinePart.Bars;
        if (HasIntro && t < Bars[0].Start) return TimelinePart.Intro;
        if (HasOutro && t >= Bars[^1].End) return TimelinePart.Outro;
        return TimelinePart.Bars;
    }

    /// <summary>The time span of the intro (0 to the first bar) or the outro (the last bar to the end).</summary>
    public (double Start, double End) Span(TimelinePart part) => part switch
    {
        TimelinePart.Intro => (0, Bars.Count > 0 ? Bars[0].Start : 0),
        TimelinePart.Outro => (Bars.Count > 0 ? Bars[^1].End : 0, Duration),
        _ => (0, Duration),
    };

    /// <summary>The bar at x (the first or last bar outside them), or -1 without bars.</summary>
    public int BarAtX(double x)
    {
        if (Bars.Count == 0) return -1;
        var u = x / BarWidth;
        int lo = 0, hi = Bars.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (_units[mid] <= u) lo = mid; else hi = mid - 1;
        }
        return lo;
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
        switch (PartAt(t))
        {
            case TimelinePart.Intro:
                return Math.Clamp(t / IntroSeconds, 0, 1) * IntroBox.Width;
            case TimelinePart.Outro:
                return OutroBox.X + Math.Clamp((t - Bars[^1].End) / OutroSeconds, 0, 1) * OutroBox.Width;
        }
        var bar = Bars[i];
        var frac = bar.End > bar.Start ? Math.Clamp((t - bar.Start) / (bar.End - bar.Start), 0, 1) : 0;
        return BarX(i) + frac * BarPixels(i);
    }

    public double XToTime(double x)
    {
        var i = BarAtX(x);
        if (i < 0) return 0;
        if (HasIntro && x < BarX(0)) return Math.Clamp(x / IntroBox.Width, 0, 1) * IntroSeconds;
        if (HasOutro && x >= OutroBox.X) return Bars[^1].End + Math.Clamp((x - OutroBox.X) / OutroBox.Width, 0, 1) * OutroSeconds;
        var frac = Math.Clamp((x - BarX(i)) / BarPixels(i), 0, 1);
        return Bars[i].Start + frac * (Bars[i].End - Bars[i].Start);
    }

    /// <summary>Index into <see cref="Sections"/> of the section playing at time t; -1 in the intro and outro.</summary>
    public int SectionAt(double t)
    {
        if (PartAt(t) != TimelinePart.Bars) return -1;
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
        var x = BarX(first.Index);
        return (x, BarX(first.Index + Sections[section].Measures.Count) - x);
    }
}
