namespace Blooper.Analyzer.Pipeline;

/// <param name="Features">Combined vector for novelty-based boundary detection.</param>
/// <param name="Harmony">
/// The measure's chroma alone (z-scored across the song). Used to recognize repeated
/// sections by their chord progression, which survives changes in instrumentation.
/// Empty when not available.
/// </param>
public sealed record MeasureFingerprint(int MeasureIndex, double[] Features)
{
    public double[] Harmony { get; init; } = [];
}
