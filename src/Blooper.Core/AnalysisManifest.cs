namespace Blooper.Core;

public sealed record AnalysisManifest(
    Song Source,
    DateTimeOffset AnalyzedAt,
    string AnalyzerVersion,
    IReadOnlyList<Chapter> Chapters)
{
    public const string CurrentVersion = "0.5.0";
    public IReadOnlyList<ScaleCandidate> Scales { get; init; } = [];

    /// <summary>Deviation of the song's tuning from A4 = 440 Hz, in cents.</summary>
    public double TuningCents { get; init; }

    /// <summary>Description of the separation models, e.g. "bs_roformer + htdemucs_ft".</summary>
    public string StemModel { get; init; } = "";

    /// <summary>The full-song stems (chapters hold slices of these).</summary>
    public IReadOnlyList<Track> Stems { get; init; } = [];

    /// <summary>The song's lyrics, from a lyrics file and/or speech recognition; null if none.</summary>
    public Lyrics? Lyrics { get; init; }

    /// <summary>Stems left out of <see cref="Stems"/> because they are (near-)silent in the whole song.</summary>
    public IReadOnlyList<string> SilentStems { get; init; } = [];

    public Complexity? Complexity { get; init; }

    public Confidence? Confidence { get; init; }
}
