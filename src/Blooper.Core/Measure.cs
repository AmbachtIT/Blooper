namespace Blooper.Core;

public sealed record Measure(
    int Index,
    TimeSpan Start,
    TimeSpan End,
    double Bpm);
