namespace Blooper.Core;

public sealed record Chapter(
    int Index,
    TimeSpan Start,
    TimeSpan End,
    double Bpm,
    IReadOnlyList<Measure> Measures,
    IReadOnlyList<Track> Tracks)
{
    public IReadOnlyList<ScaleCandidate> Scales { get; init; } = [];
}
