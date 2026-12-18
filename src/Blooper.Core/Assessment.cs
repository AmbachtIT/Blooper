namespace Blooper.Core;

/// <summary>
/// How hard a song (or chapter) is to play, per dimension, each 0 (simple) to 1 (complex).
/// These are heuristic scores built from the measured values in <see cref="Metrics"/>;
/// the mapping anchors are documented in SongAssessor.
/// </summary>
public sealed record Complexity(
    double Overall,
    double Harmonic,
    double Rhythmic,
    double? Structural,
    double? Lyrical)
{
    /// <summary>The measurements behind the scores, e.g. "distinct_chords", "chord_changes_per_bar".</summary>
    public IReadOnlyDictionary<string, double> Metrics { get; init; } = new Dictionary<string, double>();
}

/// <summary>
/// How much the analysis can be trusted, per component, each 0 (unreliable) to 1.
/// There is no ground truth to measure accuracy against, so these are confidence
/// estimates: model probabilities where the models provide them, otherwise
/// internal-consistency checks. <see cref="ConfidenceScore.Basis"/> says which.
/// </summary>
public sealed record Confidence(double Overall, IReadOnlyDictionary<string, ConfidenceScore> Components)
{
    /// <summary>Name of the least trustworthy component.</summary>
    public string Weakest { get; init; } = "";
}

public sealed record ConfidenceScore(double Score, string Basis)
{
    public IReadOnlyDictionary<string, double> Metrics { get; init; } = new Dictionary<string, double>();
}
