namespace Blooper.Core;

/// <summary>
/// The sung melody: notes from the vocal stem where two independent pitch trackers agree.
/// Parts where they disagree (harmonies, backing vocals, speech, bleed) have no notes.
/// </summary>
/// <param name="Notes">In time order.</param>
/// <param name="VoicedSeconds">Time the vocal stem is audible.</param>
/// <param name="ConfidentSeconds">Time covered by notes.</param>
/// <param name="Trackers">Which pitch trackers were used.</param>
public sealed record Melody(
    IReadOnlyList<MelodyNote> Notes,
    double VoicedSeconds,
    double ConfidentSeconds,
    string Trackers)
{
    /// <summary>Where a pitched voice is heard (either tracker): what the notes should cover.</summary>
    public IReadOnlyList<TimeRange> Sung { get; init; } = [];
}

public sealed record TimeRange(TimeSpan Start, TimeSpan End);

/// <param name="Midi">MIDI note number (60 = C4), relative to the song's tuning.</param>
/// <param name="Confidence">0..1: share of the note's frames where the trackers agree, times their certainty.</param>
public sealed record MelodyNote(TimeSpan Start, TimeSpan End, int Midi, double Confidence)
{
    /// <summary>How far the sung pitch is from the note (median, in cents): near ±50 it could be either neighbor.</summary>
    public double Cents { get; init; }
}

/// <summary>The notes an instrument stem plays (transcribed; several at once), for one stem.</summary>
/// <param name="Stem">bass, guitar, piano or other.</param>
/// <param name="Notes">In time order.</param>
/// <param name="Transcriber">Which model transcribed them.</param>
public sealed record StemNotes(string Stem, IReadOnlyList<PlayedNote> Notes, string Transcriber);

/// <param name="Midi">MIDI note number (60 = C4), relative to the song's tuning.</param>
/// <param name="Velocity">0..1: how loud the transcriber heard it.</param>
public sealed record PlayedNote(TimeSpan Start, TimeSpan End, int Midi, double Velocity);
