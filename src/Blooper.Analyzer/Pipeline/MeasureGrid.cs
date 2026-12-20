using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

public sealed record MeasureGrid(
    double Bpm,
    int BeatsPerMeasure,
    IReadOnlyList<TimeSpan> BeatTimes,
    IReadOnlyList<Measure> Measures)
{
    /// <summary>
    /// The beats before the first whole bar, as a short measure (<see cref="Measure.Pickup"/>), or null
    /// when the song starts on a bar. Not in <see cref="Measures"/>: chapters are found on whole bars and
    /// the pickup is put in front of the first one afterwards (<see cref="WithPickup"/>).
    /// </summary>
    public Measure? Pickup { get; init; }

    /// <summary>The chapters with the pickup, if any, as the first measure of the first chapter (which then starts there).</summary>
    public IReadOnlyList<Chapter> WithPickup(IReadOnlyList<Chapter> chapters)
    {
        if (Pickup is null || chapters.Count == 0) return chapters;
        var first = chapters[0];
        return [first with { Start = Pickup.Start, Measures = [Pickup, .. first.Measures] }, .. chapters.Skip(1)];
    }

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

    /// <summary>Beats removed because the tracker ran at double time there.</summary>
    public int FoldedBeats { get; init; }

    /// <summary>Beats moved by half a beat because the tracker followed the off-beat there.</summary>
    public int RealignedBeats { get; init; }

    /// <summary>Downbeats from the tracker that are not where bars start (the bar positions overruled them).</summary>
    public int OffPhaseDownbeats { get; init; }

    /// <summary>Bar starts where the tracker had no downbeat (a bar of the meter continued there).</summary>
    public int AddedDownbeats { get; init; }

    /// <summary>True when 1- or 2-beat bars were folded into 4/4 by assumption.</summary>
    public bool AssumedFourFour { get; init; }

    /// <summary>
    /// No musical pulse was found (speech, free-time music): the grid is a fixed 60 BPM
    /// placeholder so the rest of the analysis can run, not a measurement.
    /// </summary>
    public bool FreeTime { get; init; }
}
