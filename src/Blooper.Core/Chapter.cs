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

    /// <summary>
    /// The name the analyzer gave the section ("Intro", "Verse 1", "Chorus 2", "Bridge"; see SectionNamer),
    /// from its lyrics, its place in the song and its repeats; null if none. A <see cref="Name"/> wins over it.
    /// </summary>
    public string? AutoName { get; init; }

    /// <summary>The name to show: <see cref="Name"/> if set, else <see cref="AutoName"/>, else <see cref="Label"/>.</summary>
    [JsonIgnore]
    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name.Trim()
        : !string.IsNullOrWhiteSpace(AutoName) ? AutoName : Label;

    public IReadOnlyList<ChordSpan> Chords { get; init; } = [];

    /// <summary>The timed lyric lines that start in this chapter (empty for untimed lyrics).</summary>
    public IReadOnlyList<LyricLine> Lyrics { get; init; } = [];

    /// <summary>Harmonic and rhythmic complexity of this chapter (structure and lyrics are song-level).</summary>
    public Complexity? Complexity { get; init; }

    /// <summary>Stems left out of <see cref="Tracks"/> because they are (near-)silent in this chapter.</summary>
    public IReadOnlyList<string> SilentStems { get; init; } = [];

    /// <summary>Per stem, the SoundFont presets that sound most like it here, best first (see <see cref="AnalysisManifest.SoundFont"/>).</summary>
    public IReadOnlyList<SoundSuggestion> Sounds { get; init; } = [];

    /// <summary>Riffs: single-note lines that repeat through this chapter, per stem (see RiffFinder).</summary>
    public IReadOnlyList<Riff> Riffs { get; init; } = [];
}

/// <summary>
/// A riff: a single-note line an instrument stem repeats through a chapter, as the notes most of
/// its repeats agree on (so a transcription slip in one repeat does not count).
/// </summary>
/// <param name="Stem">bass, guitar, piano or other.</param>
/// <param name="Bars">Length of the pattern in bars.</param>
/// <param name="FirstBar">Index (in the chapter's measures) of the bar the first repeat starts in.</param>
/// <param name="Notes">The pattern, in beats from its start.</param>
/// <param name="Repeats">How many times it was heard.</param>
/// <param name="Agreement">0..1: how much the repeats agree with the pattern (note F1, averaged).</param>
public sealed record Riff(string Stem, int Bars, int FirstBar, IReadOnlyList<RiffNote> Notes, int Repeats, double Agreement);

/// <param name="Beat">Start, in beats from the pattern's start (in 16ths).</param>
/// <param name="Beats">Length in beats.</param>
/// <param name="Midi">MIDI note number, relative to the song's tuning.</param>
public sealed record RiffNote(double Beat, double Beats, int Midi);
