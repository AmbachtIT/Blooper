namespace Blooper.Core;

public sealed record AnalysisManifest(
    Song Source,
    DateTimeOffset AnalyzedAt,
    string AnalyzerVersion,
    IReadOnlyList<Chapter> Chapters);
