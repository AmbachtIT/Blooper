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

    /// <summary>True when 1- or 2-beat bars were folded into 4/4 by assumption.</summary>
    public bool AssumedFourFour { get; init; }

    /// <summary>
    /// No musical pulse was found (speech, free-time music): the grid is a fixed 60 BPM
    /// placeholder so the rest of the analysis can run, not a measurement.
    /// </summary>
    public bool FreeTime { get; init; }
}
