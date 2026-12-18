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

    public IReadOnlyList<ChordSpan> Chords { get; init; } = [];

    /// <summary>The timed lyric lines that start in this chapter (empty for untimed lyrics).</summary>
    public IReadOnlyList<LyricLine> Lyrics { get; init; } = [];
}
