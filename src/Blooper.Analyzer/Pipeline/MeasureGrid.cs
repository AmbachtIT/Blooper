using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

public sealed record MeasureGrid(
    double Bpm,
    int BeatsPerMeasure,
    IReadOnlyList<TimeSpan> BeatTimes,
    IReadOnlyList<Measure> Measures);
