using Blooper.Core;

namespace Blooper.Analyzer.Library;

public enum ChordVerdict { Correct, Wrong, NoChordExpected }

/// <summary>
/// Chords played on a MIDI keyboard: which chord a set of held notes is, and whether it is the
/// chord the song has there. Labels use the analysis' vocabulary ("C", "Em", "G7", "Dsus4",
/// "D/F#"), plus "dim", "aug" and "5" (root and fifth) for what a player may press.
/// </summary>
public static class PlayedChords
{
    private static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    // larger shapes first: with a 4-note chord held, C7 beats C
    private static readonly (string Suffix, int[] Intervals)[] Shapes =
    [
        ("maj7", [0, 4, 7, 11]), ("7", [0, 4, 7, 10]), ("m7", [0, 3, 7, 10]),
        ("", [0, 4, 7]), ("m", [0, 3, 7]), ("sus4", [0, 5, 7]), ("sus2", [0, 2, 7]),
        ("dim", [0, 3, 6]), ("aug", [0, 4, 8]),
        ("7", [0, 4, 10]), ("m7", [0, 3, 10]),  // 7th chords without their fifth, as often played
        ("5", [0, 7]),
    ];

    /// <summary>
    /// The chord the held MIDI notes make, or null for no chord (fewer than two pitch classes, or
    /// a cluster no shape fits). The root is the bass note when the shape allows it (Csus2 vs
    /// Gsus4, inversions); a bass note other than the root makes a slash chord ("C/E").
    /// </summary>
    public static string? Recognize(IEnumerable<int> notes)
    {
        var held = notes.Distinct().OrderBy(n => n).ToList();
        if (held.Count < 2) return null;
        var bass = held[0] % 12;
        var classes = held.Select(n => n % 12).ToHashSet();
        if (classes.Count < 2) return null;

        (int Root, string Suffix, int Size)? best = null;
        foreach (var root in classes.OrderBy(r => r == bass ? 0 : 1))
            foreach (var (suffix, intervals) in Shapes)
            {
                var shape = intervals.Select(i => (root + i) % 12).ToHashSet();
                if (!shape.IsSubsetOf(classes)) continue;
                // at most one note beyond the shape (an added 9th or 6th), and a power chord only exactly
                var extra = classes.Count - shape.Count;
                if (extra > 1 || (suffix == "5" && extra > 0)) continue;
                var exact = extra == 0;
                if (best is null || Score(shape.Count, exact, root == bass) > Score(best.Value.Size, best.Value.Size == classes.Count, best.Value.Root == bass))
                    best = (root, suffix, shape.Count);
            }
        if (best is not var (r, s, _)) return null;
        return ChordLabel.WithLowestNote(Names[r] + s, bass);  // played: C¹ for E lowest, C/D for a D under C
    }

    private static int Score(int size, bool exact, bool bassIsRoot) => (exact ? 100 : 0) + size * 10 + (bassIsRoot ? 1 : 0);

    /// <summary>
    /// Whether the played chord is the expected one: same root and the same kind of triad (major,
    /// minor, diminished, augmented); 7ths and the bass note do not count, so D or D7 is right for
    /// D¹ or D/E. A sus chord or a power chord is right for either major or minor on its root.
    /// </summary>
    public static ChordVerdict Judge(string played, string? expected)
    {
        if (expected is null || Parse(expected) is not var (eRoot, eKind)) return ChordVerdict.NoChordExpected;
        if (Parse(played) is not var (pRoot, pKind) || pRoot != eRoot) return ChordVerdict.Wrong;
        if (pKind == eKind) return ChordVerdict.Correct;
        bool Loose(Kind k) => k is Kind.Sus or Kind.Power;
        bool MajorOrMinor(Kind k) => k is Kind.Major or Kind.Minor;
        return (Loose(pKind) && (MajorOrMinor(eKind) || Loose(eKind))) || (Loose(eKind) && MajorOrMinor(pKind))
            ? ChordVerdict.Correct : ChordVerdict.Wrong;
    }

    private enum Kind { Major, Minor, Diminished, Augmented, Sus, Power }

    private static (int Root, Kind Kind)? Parse(string label)
    {
        label = ChordLabel.Parse(label).Chord;
        if (label.Length == 0 || label[0] is < 'A' or > 'G') return null;  // "N" and the like
        var n = label.Length > 1 && label[1] is '#' or 'b' ? 2 : 1;
        var root = Array.IndexOf(Names, label[..1]);
        if (n == 2) root = (root + (label[1] == '#' ? 1 : 11)) % 12;
        var suffix = label[n..];
        var kind = suffix switch
        {
            "m" or "m7" or "min" or "m6" or "m9" => Kind.Minor,
            "dim" or "dim7" or "m7b5" => Kind.Diminished,
            "aug" => Kind.Augmented,
            "sus2" or "sus4" or "sus" => Kind.Sus,
            "5" => Kind.Power,
            _ => Kind.Major,
        };
        return (root, kind);
    }
}
