namespace Blooper.Core;

/// <summary>
/// The parts of a chord label. A slash names the note the bass plays when it is not the root
/// (the bass player, from the bass stem): D/F#, C/D. An inversion is how the chord instrument
/// voices the chord, a superscript number for the chord tone that is its lowest note: D¹ = the
/// 3rd (first inversion), D² = the 5th, C7³ = the 7th. Both can be there: D²/F#. "N" is no chord.
/// </summary>
public readonly record struct ChordLabel(string Chord, int Inversion, string? Bass)
{
    public const string NoChord = "N";

    /// <summary>Superscript 1, 2, 3 (Latin-1, so every font has them).</summary>
    public static readonly char[] InversionMarks = ['\u00B9', '\u00B2', '\u00B3'];

    public static readonly string[] NoteNames = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    // Chord tones above the root, lowest first, per chord suffix: the n-th is in the bass in the n-th inversion.
    private static readonly Dictionary<string, int[]> Tones = new()
    {
        [""] = [4, 7], ["m"] = [3, 7], ["7"] = [4, 7, 10], ["maj7"] = [4, 7, 11], ["m7"] = [3, 7, 10],
        ["sus4"] = [5, 7], ["sus2"] = [2, 7], ["dim"] = [3, 6], ["aug"] = [4, 8], ["5"] = [7],
    };

    public static ChordLabel Parse(string label)
    {
        var slash = label.IndexOf('/');
        var chord = slash > 0 ? label[..slash] : label;
        var bass = slash > 0 ? label[(slash + 1)..] : null;
        var mark = chord.Length > 0 ? Array.IndexOf(InversionMarks, chord[^1]) : -1;
        return mark >= 0 ? new ChordLabel(chord[..^1], mark + 1, bass) : new ChordLabel(chord, 0, bass);
    }

    public override string ToString()
        => Chord + (Inversion > 0 ? InversionMarks[Inversion - 1].ToString() : "") + (Bass is null ? "" : "/" + Bass);

    /// <summary>The chord's root pitch class (0 = C) and its suffix ("m7"), or null for "N" or a label it cannot read.</summary>
    public static (int Root, string Suffix)? RootOf(string chord)
    {
        if (chord.Length == 0 || chord[0] is < 'A' or > 'G') return null;
        var n = chord.Length > 1 && chord[1] is '#' or 'b' ? 2 : 1;
        var root = Array.IndexOf(NoteNames, chord[..1]);
        if (n == 2) root = (root + (chord[1] == '#' ? 1 : 11)) % 12;
        return (root, chord[n..]);
    }

    /// <summary>The chord tone intervals above the root (lowest first), or null for a suffix without a table.</summary>
    public static IReadOnlyList<int>? TonesOf(string suffix) => Tones.TryGetValue(suffix, out var t) ? t : null;

    /// <summary>The inversion a lowest note makes (1 = the 3rd, 2 = the 5th, 3 = the 7th), or 0 (the root, or not a chord tone).</summary>
    public static int InversionFor(string chord, int lowest)
    {
        if (RootOf(chord) is not var (root, suffix) || TonesOf(suffix) is not { } tones) return 0;
        var at = tones.ToList().IndexOf(((lowest - root) % 12 + 12) % 12) + 1;
        return at <= 3 ? at : 0;
    }

    /// <summary>The label with the bass player's note (a pitch class) when it is not the root: "D/F#".</summary>
    public static string WithBass(string label, int bass)
    {
        var parsed = Parse(label);
        return RootOf(parsed.Chord) is var (root, _) && root != bass ? (parsed with { Bass = NoteNames[bass] }).ToString() : label;
    }

    /// <summary>The label with the chord instrument's lowest note: an inversion for a chord tone ("D¹").</summary>
    public static string WithInversion(string label, int lowest)
    {
        var parsed = Parse(label);
        var inversion = InversionFor(parsed.Chord, lowest);
        return inversion > 0 ? (parsed with { Inversion = inversion }).ToString() : label;
    }

    /// <summary>
    /// A chord played on a keyboard with <paramref name="lowest"/> as its lowest note: that note is the
    /// voicing, so a chord tone makes an inversion ("C¹"); a note outside the chord is a bass note ("C/D").
    /// </summary>
    public static string WithLowestNote(string chord, int lowest)
    {
        if (RootOf(chord) is not var (root, _) || root == lowest) return chord;
        return InversionFor(chord, lowest) > 0 ? WithInversion(chord, lowest) : WithBass(chord, lowest);
    }
}
