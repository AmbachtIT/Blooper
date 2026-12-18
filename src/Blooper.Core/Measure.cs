namespace Blooper.Core;

public sealed record Measure(
    int Index,
    TimeSpan Start,
    TimeSpan End,
    double Bpm)
{
    /// <summary>Beat onsets inside this measure; the first is the downbeat (== Start).</summary>
    public IReadOnlyList<TimeSpan> Beats { get; init; } = [];
}
