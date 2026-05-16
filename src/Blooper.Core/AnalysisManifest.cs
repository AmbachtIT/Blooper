namespace Blooper.Core;

public sealed record AnalysisManifest(
    Song Source,
    DateTimeOffset AnalyzedAt,
    string AnalyzerVersion,
    IReadOnlyList<Chapter> Chapters)
{
    public const string CurrentVersion = "0.1.0";
    public IReadOnlyList<ScaleCandidate> Scales { get; init; } = [];
}
