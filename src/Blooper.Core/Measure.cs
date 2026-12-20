namespace Blooper.Core;

public sealed record Measure(
    int Index,
    TimeSpan Start,
    TimeSpan End,
    double Bpm)
{
    /// <summary>Beat onsets inside this measure; the first is the downbeat (== Start).</summary>
    public IReadOnlyList<TimeSpan> Beats { get; init; } = [];

    /// <summary>
    /// The beats before the song's first whole bar (an upbeat, anacrusis): fewer beats than a bar,
    /// and not a change of meter. Only ever the first measure of the first chapter; its Index is -1.
    /// </summary>
    public bool Pickup { get; init; }
}
