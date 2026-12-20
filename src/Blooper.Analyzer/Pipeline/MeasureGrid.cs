using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

public sealed record MeasureGrid(
    double Bpm,
    int BeatsPerMeasure,
    IReadOnlyList<TimeSpan> BeatTimes,
    IReadOnlyList<Measure> Measures)
{
    /// <summary>beat_this's mean probability at the chosen beats (null if unknown).</summary>
    public double? BeatConfidence { get; init; }

    /// <summary>beat_this's mean probability at the chosen downbeats (null if unknown).</summary>
    public double? DownbeatConfidence { get; init; }

    /// <summary>Share of bars (between downbeats) that have the usual beat count.</summary>
    public double BarConsistency { get; init; } = 1.0;

    /// <summary>Beats put back where the tracker skipped them (gaps of 2-4 beat periods).</summary>
    public int FilledBeats { get; init; }

    /// <summary>Beats removed because the tracker counted one beat twice (closer than 0.4 beat periods).</summary>
    public int MergedBeats { get; init; }

    /// <summary>Downbeats dropped because they fell off where bars start around them.</summary>
    public int OffPhaseDownbeats { get; init; }

    /// <summary>Bars split because they held two or more bars' worth of beats.</summary>
    public int SplitBars { get; init; }

    /// <summary>True when 1- or 2-beat bars were folded into 4/4 by assumption.</summary>
    public bool AssumedFourFour { get; init; }

    /// <summary>
    /// No musical pulse was found (speech, free-time music): the grid is a fixed 60 BPM
    /// placeholder so the rest of the analysis can run, not a measurement.
    /// </summary>
    public bool FreeTime { get; init; }
}
