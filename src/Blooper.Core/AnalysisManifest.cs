namespace Blooper.Core;

public sealed record AnalysisManifest(
    Song Source,
    DateTimeOffset AnalyzedAt,
    string AnalyzerVersion,
    IReadOnlyList<Chapter> Chapters)
{
    public const string CurrentVersion = "0.3.0";
    public IReadOnlyList<ScaleCandidate> Scales { get; init; } = [];

    /// <summary>Deviation of the song's tuning from A4 = 440 Hz, in cents.</summary>
    public double TuningCents { get; init; }

    /// <summary>Description of the separation models, e.g. "bs_roformer + htdemucs_ft".</summary>
    public string StemModel { get; init; } = "";

    /// <summary>The song's lyrics, if a lyrics file was supplied or found next to the song.</summary>
    public Lyrics? Lyrics { get; init; }
}
