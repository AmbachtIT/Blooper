namespace Blooper.Core;

public sealed record AnalysisManifest(
    Song Source,
    DateTimeOffset AnalyzedAt,
    string AnalyzerVersion,
    IReadOnlyList<Chapter> Chapters)
{
    public const string CurrentVersion = "0.10.0";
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

    /// <summary>No musical pulse was found; measures, tempo and meter are placeholders (60 BPM, 4/4).</summary>
    public bool FreeTime { get; init; }

    /// <summary>Analyzer version whose chord recognition made the chords (later than
    /// <see cref="AnalyzerVersion"/> when only the chords were redone).</summary>
    public string? ChordsVersion { get; init; }

    /// <summary>When the chords were last edited by hand (in the player's edit mode); null if never.
    /// Analyzing the song again keeps edited chords instead of recognizing them anew.</summary>
    public DateTimeOffset? ChordsEdited { get; init; }

    /// <summary>Semitones (-6..+6) the player shows the song moved by, as chosen there (0: its own key); null if never chosen.
    /// Everything in the analysis stays in the song's own key.</summary>
    public int? Transpose { get; init; }

    /// <summary>The sung melody, where it could be detected with confidence; null without vocals.</summary>
    public Melody? Melody { get; init; }

    /// <summary>The notes of the instrument stems (bass, guitar, piano, other), transcribed; empty when not done.</summary>
    public IReadOnlyList<StemNotes> InstrumentNotes { get; init; } = [];

    /// <summary>Gain applied to every exported stem file to avoid clipping (0 = none; null = not exported).</summary>
    public double? StemExportGainDb { get; init; }

    /// <summary>Audible stems left out of an export because they play too little (see SongExporter).</summary>
    public IReadOnlyList<string> NotExportedStems { get; init; } = [];

    public Complexity? Complexity { get; init; }

    public Confidence? Confidence { get; init; }

    /// <summary>The SoundFont the chapters' sound suggestions come from (its bank name), or null.</summary>
    public string? SoundFont { get; init; }
}
