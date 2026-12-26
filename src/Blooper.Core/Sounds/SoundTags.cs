using System.Text.RegularExpressions;

namespace Blooper.Core.Sounds;

/// <summary>
/// The tags sounds are filtered by ("piano", "lead", "vintage"): what kind of instrument a sound is, from its General
/// MIDI program (SoundFonts and synths keep to it for their variations too), and what its name adds.
/// </summary>
public static partial class SoundTags
{
    /// <summary>Every tag, in the order they are shown: instruments, then character.</summary>
    public static readonly IReadOnlyList<string> All =
    [
        "piano", "e-piano", "clav & harpsichord", "organ", "accordion", "guitar", "bass", "strings", "choir", "brass", "woodwind",
        "lead", "pad", "synth", "mallets", "percussion", "drums", "world", "effects",
        "acoustic", "orchestral", "vintage", "bright", "mellow",
    ];

    /// <param name="program">General MIDI program, 0-127 (ignored for a drum kit).</param>
    public static IReadOnlyList<string> For(string name, int program, bool drumKit = false)
    {
        var tags = new HashSet<string>(drumKit ? ["drums"] : OfProgram(program));
        if (drumKit)
        {
            if (Effects().IsMatch(name)) tags.Add("effects");
            if (Orchestral().IsMatch(name)) tags.Add("orchestral");
        }
        else
        {
            if (Pad().IsMatch(name)) tags.UnionWith(["pad", "synth"]);
            if (Lead().IsMatch(name)) tags.UnionWith(["lead", "synth"]);
            if (Synth().IsMatch(name)) tags.Add("synth");
            if (Choir().IsMatch(name)) tags.Add("choir");
        }
        if (Vintage().IsMatch(name)) tags.Add("vintage");
        if (Bright().IsMatch(name)) tags.Add("bright");
        if (Mellow().IsMatch(name)) tags.Add("mellow");
        return All.Where(tags.Contains).ToList();
    }

    private static string[] OfProgram(int program) => program switch
    {
        <= 1 or 3 => ["piano", "acoustic"],
        2 => ["piano"],
        4 or 5 => ["e-piano"],
        6 => ["clav & harpsichord", "acoustic"],
        7 => ["clav & harpsichord"],
        8 or 9 or 11 or 12 or 13 or 14 => ["mallets", "orchestral"],
        10 => ["mallets"],
        15 => ["world", "mallets"],
        <= 20 => ["organ"],
        <= 23 => ["accordion", "acoustic"],
        24 or 25 => ["guitar", "acoustic"],
        <= 31 => ["guitar"],
        32 => ["bass", "acoustic"],
        <= 37 => ["bass"],
        38 or 39 => ["bass", "synth"],
        <= 46 => ["strings", "acoustic", "orchestral"],
        47 => ["percussion", "orchestral"],
        48 or 49 => ["strings", "orchestral"],
        50 or 51 => ["strings", "synth"],
        52 or 53 => ["choir"],
        54 => ["choir", "synth"],
        55 => ["effects", "orchestral"],
        <= 60 => ["brass", "acoustic", "orchestral"],
        61 => ["brass"],
        62 or 63 => ["brass", "synth"],
        <= 67 => ["woodwind", "acoustic"],
        <= 73 => ["woodwind", "acoustic", "orchestral"],
        <= 79 => ["woodwind", "acoustic"],
        87 => ["lead", "bass", "synth"],
        <= 86 => ["lead", "synth"],
        <= 95 => ["pad", "synth"],
        98 => ["mallets", "synth"],
        <= 103 => ["pad", "synth"],
        <= 107 => ["world", "acoustic"],
        108 => ["world", "mallets"],
        109 or 111 => ["world", "woodwind", "acoustic"],
        110 => ["world", "strings", "acoustic"],
        114 => ["world", "mallets", "percussion"],
        <= 119 => ["percussion"],
        _ => ["effects"],
    };

    private const RegexOptions Ignore = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"\bsfx\b|effects?\b", Ignore)] private static partial Regex Effects();
    [GeneratedRegex(@"orchestra", Ignore)] private static partial Regex Orchestral();
    [GeneratedRegex(@"\bpad\b|(?-i:Pad)$", Ignore)] private static partial Regex Pad();
    [GeneratedRegex(@"\blead\b", Ignore)] private static partial Regex Lead();
    [GeneratedRegex(@"synth|\bsyn\b|\bD50\b|\bJP-?8\b|jupiter|\bsaws?\b", Ignore)] private static partial Regex Synth();
    [GeneratedRegex(@"\bchoir|\bvox\b|\bvoices?\b|\baahs?\b|\bscat\b", Ignore)] private static partial Regex Choir();
    [GeneratedRegex(@"\b19[67]\d|\b[678]0'?s|vintage|\btron\b|mellotron|strawbery|wurl|suitcase|dyno|\btine\b|solina|\bD50\b|\bJ[PD]-?8\b|jupiter|\bSA\b|\bTR-?\d|\b[89]08|\b909", Ignore)]
    private static partial Regex Vintage();
    [GeneratedRegex(@"bright|brill", Ignore)] private static partial Regex Bright();
    [GeneratedRegex(@"mellow|\bsoft\b|\bwarm|\bslow\b|ballad", Ignore)] private static partial Regex Mellow();
}
