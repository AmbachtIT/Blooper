using System.Text.Json.Serialization;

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

    /// <summary>
    /// Section label ("A", "B", ...). Chapters that sound alike share a label, so a
    /// repeated chorus gets the same letter each time it comes back.
    /// </summary>
    public string Label { get; init; } = "";

    /// <summary>A name the user gave the section ("Chorus", "Bridge"); null if none.</summary>
    public string? Name { get; init; }

    /// <summary>The name to show: <see cref="Name"/> if set, else <see cref="Label"/>.</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Label : Name.Trim();

    public IReadOnlyList<ChordSpan> Chords { get; init; } = [];

    /// <summary>The timed lyric lines that start in this chapter (empty for untimed lyrics).</summary>
    public IReadOnlyList<LyricLine> Lyrics { get; init; } = [];

    /// <summary>Harmonic and rhythmic complexity of this chapter (structure and lyrics are song-level).</summary>
    public Complexity? Complexity { get; init; }

    /// <summary>Stems left out of <see cref="Tracks"/> because they are (near-)silent in this chapter.</summary>
    public IReadOnlyList<string> SilentStems { get; init; } = [];

    /// <summary>Per stem, the SoundFont presets that sound most like it here, best first (see <see cref="AnalysisManifest.SoundFont"/>).</summary>
    public IReadOnlyList<SoundSuggestion> Sounds { get; init; } = [];
}
