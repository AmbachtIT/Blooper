using System.Globalization;
using System.Text;
using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Library;

/// <summary>
/// Plain-text lyrics and a chord sheet ("tab") with chords above the lyrics.
/// </summary>
/// <remarks>
/// Each chapter gets a bar grid (one cell per measure, four per row) so instrumental
/// parts are covered too, followed by its lyric lines with each chord change placed
/// above the word being sung when the chord starts.
/// </remarks>
public enum SheetLineKind { Title, Info, Note, Blank, Section, Bars, Melody, Chords, Lyric }

public sealed record SheetLine(SheetLineKind Kind, string Text)
{
    /// <summary>For <see cref="SheetLineKind.Melody"/>: the notes, placed in text columns of the lyric line below.</summary>
    public IReadOnlyList<SheetNote> Notes { get; init; } = [];
}

/// <param name="StartColumn">Where the note starts, in character columns of the lyric line (fractional).</param>
/// <param name="EndColumn">Where it ends.</param>
/// <param name="Name">Spelled for the key: "F#4", "Bb3".</param>
public sealed record SheetNote(double StartColumn, double EndColumn, int Midi, string Name);

public static class ChordSheet
{
    public const int BarsPerRow = 4;

    // A lyric line gets its melody only when the melody is clear there:
    /// <summary>Share of the singing in the line (pitched voice heard) covered by confident notes.</summary>
    public const double MinMelodyCoverage = 0.65;
    /// <summary>A note counts only this sure and this close to its pitch (else it could be a neighbor).</summary>
    public const double MinNoteConfidence = 0.6, MaxNoteCents = 35;
    /// <summary>Average confidence of the line's notes.</summary>
    public const double MinMelodyConfidence = 0.7;
    public const int MinMelodyNotes = 3;
    /// <summary>Share of the whole melody (by time) in the song's key; below it, no melody at all.</summary>
    public const double MinMelodyInKey = 0.8;

    public static string LyricsText(Lyrics? lyrics)
    {
        if (lyrics is null || lyrics.Lines.Count == 0) return "";
        return string.Join(Environment.NewLine, lyrics.Lines.Select(l => l.Text.Trim())) + Environment.NewLine;
    }

    /// <summary>"4/4", "3/4", ... or "free" when no pulse was found.</summary>
    public static string TimeSignature(AnalysisManifest manifest)
        => manifest.FreeTime ? "free" : $"{BeatsPerMeasure(manifest)}/4";

    /// <summary>Beats per measure as the analysis found it (the most common bar length).</summary>
    public static int BeatsPerMeasure(AnalysisManifest manifest)
    {
        var counts = manifest.Chapters.SelectMany(c => c.Measures).Select(m => m.Beats.Count).Where(n => n > 0).ToList();
        return counts.Count == 0 ? 4 : counts.GroupBy(n => n).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
    }

    private static readonly string[] Sharps = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
    private static readonly string[] Flats = ["C", "Db", "D", "Eb", "E", "F", "Gb", "G", "Ab", "A", "Bb", "B"];
    /// <summary>C major / A minor: the usual names of the chromatic chords there (bVII is Bb, #IV is F#).</summary>
    private static readonly string[] WhiteKeys = ["C", "Db", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B"];

    /// <summary>The 12 pitch-class names to write in a key.</summary>
    internal static string[] NamesFor(Scale? key)
    {
        if (UsesFlats(key)) return Flats;
        return PitchClass(key?.Tonic) is { } t && (key!.Mode == "minor" ? (t + 3) % 12 : t) == 0 ? WhiteKeys : Sharps;
    }

    private static int? PitchClass(string? name)
    {
        if (name is null) return null;
        var i = Array.IndexOf(Sharps, name);
        if (i < 0) i = Array.IndexOf(Flats, name);
        return i < 0 ? null : i;
    }

    /// <summary>Root length of a chord label: "C#m" -> 2, "Am" -> 1, "N" -> 0.</summary>
    private static int RootLength(string label)
        => label.Length == 0 || label[0] is < 'A' or > 'G' ? 0 : label.Length > 1 && label[1] is '#' or 'b' ? 2 : 1;

    /// <summary>Keys written with flats: F, Bb, Eb, Ab, Db, Gb major and their relative minors.</summary>
    internal static bool UsesFlats(Scale? key)
    {
        if (key is null) return false;
        var tonic = Array.IndexOf(Sharps, key.Tonic);
        if (tonic < 0) tonic = Array.IndexOf(Flats, key.Tonic);
        if (tonic < 0) return false;
        var major = key.Mode == "minor" ? (tonic + 3) % 12 : tonic;
        return major is 5 or 10 or 3 or 8 or 1 or 6;
    }

    /// <summary>A chord or key name spelled for the key ("A#m" -> "Bbm" in F major).</summary>
    internal static string Spell(string label, bool flats) => Spell(label, flats ? Flats : Sharps);

    internal static string Spell(string label, string[] names) => MapNotes(label, root => names[root]);

    /// <summary>Renames the root and, in a slash chord, the bass note: "F#m" or "D/F#".</summary>
    private static string MapNotes(string label, Func<int, string> name)
    {
        var slash = label.IndexOf('/');
        if (slash > 0) return MapNotes(label[..slash], name) + "/" + MapNotes(label[(slash + 1)..], name);
        var n = RootLength(label);
        return n > 0 && PitchClass(label[..n]) is { } root ? name(root) + label[n..] : label;
    }

    /// <summary>The song's key spelled for itself ("Bb major"), or "" if unknown.</summary>
    public static string KeyName(AnalysisManifest manifest)
        => manifest.Scales.FirstOrDefault()?.Scale is { } s ? $"{Spell(s.Tonic, NamesFor(s))} {s.Mode}" : "";

    /// <summary>
    /// The song moved to C major (or A minor, for a minor key) so it can be played on the white
    /// keys: chords, keys and melody shifted by the same interval, at most 6 semitones either
    /// way. Null when the key is unknown or the song is already in C major / A minor.
    /// </summary>
    public static (AnalysisManifest Manifest, int Semitones)? TransposeToWhiteKeys(AnalysisManifest manifest)
    {
        if (manifest.Scales.FirstOrDefault()?.Scale is not { } key || PitchClass(key.Tonic) is not { } tonic) return null;
        var target = key.Mode == "minor" ? 9 : 0;
        var shift = ((target - tonic) % 12 + 12) % 12;
        if (shift == 0) return null;
        if (shift > 6) shift -= 12;
        return (Transpose(manifest, shift), shift);
    }

    /// <summary>Semitones (-6..+6) that move the song to C major / A minor, 0 if it is there or the key is unknown.</summary>
    public static int WhiteKeyShift(AnalysisManifest manifest)
        => TransposeToWhiteKeys(manifest) is var (_, shift) ? shift : 0;

    /// <summary>
    /// The chords played longest in the song, most first (at most <paramref name="max"/>, no "N"),
    /// as labels (spell them with <see cref="ChordName"/> for the key).
    /// </summary>
    public static IReadOnlyList<string> MostPlayedChords(AnalysisManifest manifest, int max = 10)
        => manifest.Chapters.SelectMany(c => c.Chords)
            .Where(s => s.Label != "N")
            .GroupBy(s => s.Label)
            .Select(g => (Label: g.Key, Seconds: g.Sum(s => (s.End - s.Start).TotalSeconds)))
            .OrderByDescending(g => g.Seconds).ThenBy(g => g.Label, StringComparer.Ordinal)
            .Take(max).Select(g => g.Label).ToList();

    /// <summary>A chord label (or note name) moved by some semitones, in sharps ("D/F#" +2 is "E/G#").</summary>
    public static string Transpose(string label, int semitones)
        => semitones == 0 ? label : MapNotes(label, root => Sharps[((root + semitones) % 12 + 12) % 12]);

    /// <summary>The song moved by some semitones: chords, keys and melody.</summary>
    public static AnalysisManifest Transpose(AnalysisManifest manifest, int semitones)
    {
        string Label(string label) => MapNotes(label, root => Sharps[((root + semitones) % 12 + 12) % 12]);
        IReadOnlyList<ScaleCandidate> Scales(IReadOnlyList<ScaleCandidate> scales)
            => scales.Select(c => c with { Scale = c.Scale with { Tonic = Label(c.Scale.Tonic) } }).ToList();
        return manifest with
        {
            Scales = Scales(manifest.Scales),
            Chapters = manifest.Chapters.Select(c => c with
            {
                Scales = Scales(c.Scales),
                Chords = c.Chords.Select(s => s with { Label = Label(s.Label) }).ToList(),
            }).ToList(),
            Melody = manifest.Melody is { } m ? m with { Notes = m.Notes.Select(x => x with { Midi = x.Midi + semitones }).ToList() } : null,
        };
    }

    /// <summary>The chord sheet in C major / A minor (see <see cref="TransposeToWhiteKeys"/>), or null if there is nothing to transpose.</summary>
    public static IReadOnlyList<SheetLine>? WhiteKeyLines(AnalysisManifest manifest, string artist, string title)
    {
        if (TransposeToWhiteKeys(manifest) is not var (moved, shift)) return null;
        var lines = Lines(moved, artist, $"{title} (in {KeyName(moved)})").ToList();
        var steps = Math.Abs(shift) == 1 ? "1 semitone" : $"{Math.Abs(shift)} semitones";
        lines.Insert(2, new SheetLine(SheetLineKind.Note,
            $"(transposed {(shift > 0 ? "up" : "down")} {steps} from {KeyName(manifest)}, to play on the white keys)"));
        return lines;
    }

    // Scale degrees by semitones above the tonic: in major relative to the major scale, in minor
    // to the natural minor scale (so in A minor, C is III and G is VII, as usually written).
    private static readonly string[] MajorDegrees = ["I", "bII", "II", "bIII", "III", "IV", "#IV", "V", "bVI", "VI", "bVII", "VII"];
    private static readonly string[] MinorDegrees = ["I", "bII", "II", "III", "#III", "IV", "#IV", "V", "VI", "#VI", "VII", "#VII"];

    /// <summary>
    /// A chord as a Roman numeral in the key: upper case major, lower case minor ("Dm" in C major
    /// is "ii", "G7" is "V7"); an inversion gets its figure: 6 / 64 for a triad with its
    /// third / fifth in the bass, 65 / 43 / 42 for a 7th chord with its third / fifth / seventh
    /// ("D/F#" or "D¹" in G major is "V6"); a bass note outside the chord stays ("C/D" in G major is "IV/D").
    /// "N" stays "N"; a label it cannot read stays as it is.
    /// </summary>
    /// <summary>
    /// A chord as shown to a player: spelled for the key ("A#" is "Bb" in F major), or as a Roman
    /// numeral in the key (<paramref name="roman"/>; as the name when the key is unknown).
    /// </summary>
    public static string ChordName(string label, Scale? key, bool roman)
        => roman && key is not null ? Roman(label, key) : Spell(label, NamesFor(key));

    private const string BassNoteHint = "; /X = the bass plays X; \u00B9 \u00B2 \u00B3 = inversion, the chord's lowest note is its 3rd, 5th, 7th";

    internal static string Roman(string label, Scale key)
    {
        if (PitchClass(key.Tonic) is not { } tonic) return label;
        var parsed = ChordLabel.Parse(label);
        var chord = parsed.Chord;
        var n = RootLength(chord);
        if (n == 0 || PitchClass(chord[..n]) is not { } root) return label;
        var suffix = chord[n..];
        var minor = suffix is "m" or "m7";
        var numeral = (key.Mode == "minor" ? MinorDegrees : MajorDegrees)[((root - tonic) % 12 + 12) % 12];
        if (minor) numeral = numeral.ToLowerInvariant();
        var seventh = suffix is "7" or "maj7" or "m7";
        var quality = suffix switch { "" or "m" => "", "m7" => "7", _ => suffix };

        // The figure is for the lowest note: the bass player's when there is one, else the voicing's.
        var tones = ChordLabel.TonesOf(suffix);
        int? lowest = null;
        if (parsed.Bass is not null)
        {
            var bassLength = RootLength(parsed.Bass);
            var bass = bassLength > 0 ? PitchClass(parsed.Bass[..bassLength]) : null;
            var interval = bass is { } b ? ((b - root) % 12 + 12) % 12 : -1;
            if (tones is null || !tones.Contains(interval)) return numeral + quality + "/" + parsed.Bass;
            lowest = interval;
        }
        else if (parsed.Inversion > 0 && tones is not null && parsed.Inversion <= tones.Count) lowest = tones[parsed.Inversion - 1];
        if (lowest is null) return numeral + quality;
        var figure = lowest switch
        {
            3 or 4 => seventh ? "65" : "6",
            7 => seventh ? "43" : "64",
            10 or 11 when seventh => "42",
            _ => null,
        };
        if (figure is null) return numeral + quality;
        // the figure replaces the 7 (V65, not V765); maj7 keeps its name: Imaj7 65
        return numeral + (suffix == "maj7" ? "maj" : quality == "7" ? "" : quality) + figure;
    }

    /// <summary>The chord sheet with Roman numerals for the chords, in the song's key; null when the key is unknown.</summary>
    public static IReadOnlyList<SheetLine>? RomanLines(AnalysisManifest manifest, string artist, string title)
    {
        if (manifest.Scales.FirstOrDefault()?.Scale is not { } key || PitchClass(key.Tonic) is null) return null;
        var roman = manifest with
        {
            Chapters = manifest.Chapters.Select(c => c with
            {
                Chords = c.Chords.Select(s => s with { Label = Roman(s.Label, key) }).ToList(),
            }).ToList(),
        };
        var lines = Lines(roman, artist, $"{title} (Roman numerals)")
            .Select(l => l.Kind == SheetLineKind.Note ? l with { Text = l.Text.Replace(BassNoteHint, "") } : l).ToList();
        var tonicNumeral = key.Mode == "minor" ? "i" : "I";
        lines.Insert(2, new SheetLine(SheetLineKind.Note,
            $"(chords as scale degrees of {KeyName(manifest)} ({tonicNumeral} = {Spell(key.Tonic, NamesFor(key))}): upper case = major, lower case = minor;"
            + " 6 / 64 = third / fifth in the bass, 65 / 43 / 42 for 7th chords; /X = the bass plays X, outside the chord)"));
        return lines;
    }

    public static string Write(AnalysisManifest manifest, string artist, string title)
    {
        var sb = new StringBuilder();
        foreach (var line in Lines(manifest, artist, title)) sb.AppendLine(line.Text);
        return sb.ToString();
    }

    /// <summary>The chord sheet as typed lines: <see cref="Write"/> joins them, <see cref="TabsPdf"/> lays them out.</summary>
    public static IReadOnlyList<SheetLine> Lines(AnalysisManifest manifest, string artist, string title)
    {
        var names = NamesFor(manifest.Scales.FirstOrDefault()?.Scale);
        manifest = manifest with
        {
            Chapters = manifest.Chapters.Select(c => c with
            {
                Chords = c.Chords.Select(s => s with { Label = Spell(s.Label, names) }).ToList(),
            }).ToList(),
        };
        var lines = new List<SheetLine>();
        void Add(SheetLineKind kind, string text) => lines.Add(new SheetLine(kind, text));

        Add(SheetLineKind.Title, $"{artist} - {title}");
        var key = KeyName(manifest) is { Length: > 0 } k ? k : "unknown";
        var bpm = manifest.Chapters.Count == 0 ? 0 : manifest.Chapters.Average(c => c.Bpm);
        var tempo = manifest.FreeTime ? "none (no pulse)" : string.Create(CultureInfo.InvariantCulture, $"~{bpm:F0} BPM");
        Add(SheetLineKind.Info, $"Key: {key}   Time: {TimeSignature(manifest)}   Tempo: {tempo}");
        Add(SheetLineKind.Note, $"(chords detected automatically: major/minor triads; 7ths and sus chords only where the model is very sure{BassNoteHint})");

        var timedLines = manifest.Lyrics?.Lines.Where(l => l.Start is not null).ToList() ?? [];
        var melodyOk = manifest.Melody is { Notes.Count: > 0 } m && InKeyShare(m, manifest.Scales.FirstOrDefault()?.Scale) >= MinMelodyInKey;
        if (melodyOk && timedLines.Any(l => LineMelody(manifest.Melody!, l, NextStart(timedLines, l)) is not null))
            Add(SheetLineKind.Note, "(melody shown only for lines where it was detected with high confidence)");
        foreach (var chapter in manifest.Chapters)
        {
            Add(SheetLineKind.Blank, "");
            var wholeBars = chapter.Measures.Where(m => !m.Pickup).ToList();
            Add(SheetLineKind.Section, string.Create(CultureInfo.InvariantCulture,
                $"[{chapter.DisplayName}] {Time(chapter.Start)}  ({wholeBars.Count} bars, {chapter.Bpm:F0} BPM)"));
            // a pickup (upbeat) gets a row of its own, so the rows of whole bars stay on the phrases
            if (chapter.Measures.FirstOrDefault(m => m.Pickup) is { } pickup)
                Add(SheetLineKind.Bars, "| " + BarCell(manifest.Chords(chapter), pickup).PadRight(8) +
                    $" |  pickup, {pickup.Beats.Count} beat{(pickup.Beats.Count > 1 ? "s" : "")}");
            foreach (var row in wholeBars.Chunk(BarsPerRow))
                Add(SheetLineKind.Bars, "| " + string.Join(" | ", row.Select(m => BarCell(manifest.Chords(chapter), m).PadRight(8))) + " |");

            var first = chapter == manifest.Chapters[0];
            var last = chapter == manifest.Chapters[^1];
            var chapterLines = timedLines.Where(l => l.Start >= chapter.Start && l.Start < chapter.End
                                                     || first && l.Start < chapter.Start
                                                     || last && l.Start >= chapter.End).ToList();
            if (chapterLines.Count > 0) Add(SheetLineKind.Blank, "");
            foreach (var line in chapterLines)
            {
                if (melodyOk && LineMelody(manifest.Melody!, line, NextStart(timedLines, line)) is { } notes)
                {
                    var placed = PlaceNotes(line, notes, names);
                    lines.Add(new SheetLine(SheetLineKind.Melody, NoteNamesLine(placed)) { Notes = placed });
                }
                var chordLine = ChordLine(line, manifest.AllChords());
                if (chordLine.Trim().Length > 0) Add(SheetLineKind.Chords, chordLine.TrimEnd());
                Add(SheetLineKind.Lyric, LineText(line));
            }
        }

        // Untimed lyrics can't be placed under chords: list them at the end.
        if (manifest.Lyrics is { } lyrics && !lyrics.IsTimed && lyrics.Lines.Count > 0)
        {
            Add(SheetLineKind.Blank, "");
            Add(SheetLineKind.Section, "[Lyrics, untimed]");
            foreach (var line in lyrics.Lines) Add(SheetLineKind.Lyric, line.Text.Trim());
        }
        return lines;
    }

    /// <summary>Share of the melody's time on notes of the key (minor: natural and raised 7th).</summary>
    internal static double InKeyShare(Melody melody, Scale? key)
    {
        if (key is null) return 0;
        var tonic = Array.IndexOf(Sharps, key.Tonic);
        if (tonic < 0) tonic = Array.IndexOf(Flats, key.Tonic);
        if (tonic < 0) return 0;
        int[] steps = key.Mode == "minor" ? [0, 2, 3, 5, 7, 8, 10, 11] : [0, 2, 4, 5, 7, 9, 11];
        var inKey = steps.Select(s => (tonic + s) % 12).ToHashSet();
        double total = 0, hit = 0;
        foreach (var n in melody.Notes)
        {
            var d = (n.End - n.Start).TotalSeconds;
            total += d;
            if (inKey.Contains(((n.Midi % 12) + 12) % 12)) hit += d;
        }
        return total > 0 ? hit / total : 0;
    }

    /// <summary>The line's notes, or null if the melody is not clear enough there.</summary>
    /// <remarks>
    /// The line's window runs from a little before its start to the next line (lyric timing
    /// from speech recognition is rough). Coverage is measured against the singing heard in
    /// that window, not against word times.
    /// </remarks>
    internal static IReadOnlyList<MelodyNote>? LineMelody(Melody melody, LyricLine line, TimeSpan? nextStart)
    {
        var (start, end) = Window(line, nextStart);
        var notes = melody.Notes.Where(n => Mid(n.Start, n.End) >= start && Mid(n.Start, n.End) < end
                                            && n.Confidence >= MinNoteConfidence && Math.Abs(n.Cents) <= MaxNoteCents).ToList();
        if (notes.Count < MinMelodyNotes || notes.Average(n => n.Confidence) < MinMelodyConfidence) return null;

        double Overlap(TimeSpan s, TimeSpan e) => Math.Max(0, (Min(e, end) - Max(s, start)).TotalSeconds);
        var sung = melody.Sung.Sum(r => Overlap(r.Start, r.End));
        var covered = notes.Sum(n => Overlap(n.Start, n.End));
        return sung > 0 && covered / sung >= MinMelodyCoverage ? notes : null;
    }

    internal static (TimeSpan Start, TimeSpan End) Window(LyricLine line, TimeSpan? nextStart)
    {
        var start = line.Start!.Value - TimeSpan.FromSeconds(0.3);
        var end = LineEnd(line) + TimeSpan.FromSeconds(1);
        if (nextStart is { } next && next < end) end = Max(next, line.Start!.Value + TimeSpan.FromSeconds(0.5));
        return (start, end);
    }

    private static TimeSpan? NextStart(IReadOnlyList<LyricLine> timed, LyricLine line)
        => timed.Select(l => l.Start!.Value).Where(t => t > line.Start!.Value).DefaultIfEmpty(TimeSpan.MaxValue).Min() is var t && t != TimeSpan.MaxValue ? t : null;

    private static TimeSpan Mid(TimeSpan a, TimeSpan b) => a + (b - a) / 2;

    /// <summary>Notes placed in text columns: word starts are anchors, time is interpolated between them.</summary>
    internal static IReadOnlyList<SheetNote> PlaceNotes(LyricLine line, IReadOnlyList<MelodyNote> notes, string[] names)
    {
        var text = LineText(line);
        var anchors = new List<(double Time, double Column)>();
        if (line.Words.Count > 0)
        {
            var offsets = WordOffsets(line);
            for (var i = 0; i < line.Words.Count; i++) anchors.Add((line.Words[i].Start.TotalSeconds, offsets[i]));
        }
        else anchors.Add((line.Start!.Value.TotalSeconds, 0));
        anchors.Add((Math.Max(LineEnd(line).TotalSeconds, anchors[^1].Time + 0.01), text.Length));
        anchors = anchors.OrderBy(a => a.Time).ToList();

        // columns per second, for notes before the first or after the last word
        var pace = (anchors[^1].Column - anchors[0].Column) / Math.Max(0.5, anchors[^1].Time - anchors[0].Time);
        double Column(TimeSpan t)
        {
            var x = t.TotalSeconds;
            if (x <= anchors[0].Time) return Math.Max(0, anchors[0].Column - (anchors[0].Time - x) * pace);
            if (x >= anchors[^1].Time) return anchors[^1].Column + (x - anchors[^1].Time) * pace;
            for (var i = 1; i < anchors.Count; i++)
                if (x <= anchors[i].Time)
                {
                    var (t0, c0) = anchors[i - 1];
                    var (t1, c1) = anchors[i];
                    return c0 + (c1 - c0) * (x - t0) / Math.Max(1e-6, t1 - t0);
                }
            return anchors[^1].Column;
        }
        return notes.Select(n => new SheetNote(Column(n.Start), Math.Max(Column(n.End), Column(n.Start) + 0.5), n.Midi, NoteName(n.Midi, names))).ToList();
    }

    /// <summary>"F#4", "Bb3" (60 = C4).</summary>
    public static string NoteName(int midi, bool flats) => NoteName(midi, flats ? Flats : Sharps);

    internal static string NoteName(int midi, string[] names)
        => names[((midi % 12) + 12) % 12] + (midi / 12 - 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>Note names at their start columns (pushed right where they would overlap): the text form.</summary>
    internal static string NoteNamesLine(IReadOnlyList<SheetNote> notes)
    {
        var sb = new StringBuilder();
        foreach (var n in notes)
        {
            var column = Math.Max((int)Math.Round(n.StartColumn), sb.Length == 0 ? 0 : sb.Length + 1);
            sb.Append(' ', column - sb.Length).Append(n.Name);
        }
        return sb.ToString();
    }

    private static TimeSpan LineEnd(LyricLine line)
        => line.End ?? (line.Words.Count > 0 ? line.Words[^1].End ?? line.Words[^1].Start + TimeSpan.FromSeconds(1) : line.Start!.Value + TimeSpan.FromSeconds(4));

    /// <summary>Chords in a measure, one per change: "C", "C G", or "-" for no chord.</summary>
    internal static string BarCell(IReadOnlyList<ChordSpan> chords, Measure measure)
    {
        var inBar = chords.Where(c => c.End > measure.Start && c.Start < measure.End)
            // ignore slivers shorter than a quarter of the bar
            .Where(c => (Min(c.End, measure.End) - Max(c.Start, measure.Start)).TotalSeconds
                        >= (measure.End - measure.Start).TotalSeconds / 4 - 1e-6)
            .Select(c => c.Label == ChordDetector.NoChord ? "-" : c.Label).ToList();
        var collapsed = inBar.Where((l, i) => i == 0 || l != inBar[i - 1]).ToList();
        return collapsed.Count == 0 ? "-" : string.Join(" ", collapsed);
    }

    /// <summary>Chord labels placed over the words being sung when each chord starts.</summary>
    internal static string ChordLine(LyricLine line, IReadOnlyList<ChordSpan> chords)
    {
        var start = line.Start!.Value;
        var end = line.End ?? (line.Words.Count > 0 ? line.Words[^1].End ?? line.Words[^1].Start : start + TimeSpan.FromSeconds(4));
        var text = LineText(line);
        var offsets = WordOffsets(line);

        var chordLine = new StringBuilder();
        foreach (var chord in chords.Where(c => c.End > start && c.Start < end && c.Label != ChordDetector.NoChord))
        {
            var at = chord.Start <= start ? start : chord.Start;
            int column;
            if (line.Words.Count > 0)
            {
                // the last word that has started by the time the chord does (or the first word)
                var w = line.Words.Select((word, i) => (word, i)).LastOrDefault(x => x.word.Start <= at + TimeSpan.FromSeconds(0.1));
                column = offsets[w.word is null ? 0 : w.i];
            }
            else
            {
                var fraction = (at - start).TotalSeconds / Math.Max(0.001, (end - start).TotalSeconds);
                column = (int)Math.Round(Math.Clamp(fraction, 0, 1) * Math.Max(0, text.Length - 1));
            }
            column = Math.Max(column, chordLine.Length == 0 ? 0 : chordLine.Length + 1);
            chordLine.Append(' ', column - chordLine.Length).Append(chord.Label);
        }
        return chordLine.ToString();
    }

    private static string LineText(LyricLine line)
        => line.Words.Count > 0 ? string.Join(" ", line.Words.Select(w => w.Text.Trim())) : line.Text.Trim();

    private static int[] WordOffsets(LyricLine line)
    {
        var offsets = new int[line.Words.Count];
        var pos = 0;
        for (var i = 0; i < line.Words.Count; i++)
        {
            offsets[i] = pos;
            pos += line.Words[i].Text.Trim().Length + 1;
        }
        return offsets;
    }

    private static IReadOnlyList<ChordSpan> Chords(this AnalysisManifest manifest, Chapter chapter)
        => chapter.Chords.Count > 0 ? chapter.Chords : manifest.AllChords();

    private static IReadOnlyList<ChordSpan> AllChords(this AnalysisManifest manifest)
        => manifest.Chapters.SelectMany(c => c.Chords).ToList();

    internal static string Time(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
