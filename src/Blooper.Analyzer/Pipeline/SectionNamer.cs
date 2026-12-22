using System.Globalization;
using System.Text;
using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Names the chapters as song sections (Intro, Verse 1, Pre-chorus, Chorus 2, Bridge, Instrumental, Outro)
/// from what the analysis already has: where the singing is (timed lyrics, else the vocal stem), which
/// lyric lines come back (a chorus repeats its words, a verse repeats the chords with new words), the
/// chapter labels (same chord progression, same letter), the song title and the order of the sections.
/// A heuristic, checked by eye on library songs, not measured: no reference annotates these songs' sections.
/// </summary>
public static class SectionNamer
{
    public const string Intro = "Intro", Verse = "Verse", PreChorus = "Pre-chorus", Chorus = "Chorus",
        Bridge = "Bridge", Instrumental = "Instrumental", Outro = "Outro";

    /// <summary>A chapter is sung when the singing covers this share of it (or <see cref="MinSungSeconds"/>).</summary>
    public const double MinSungShare = 0.15;
    public const double MinSungSeconds = 4;

    /// <summary>Lines count as the same when this share of their words agree (Jaccard of the word sets).</summary>
    public const double SameLine = 0.6;

    /// <summary>A chapter whose words are this much made of the chorus's lines is a chorus too.</summary>
    public const double ChorusLike = 0.5;

    /// <summary>A chapter whose words are this much sung again in other chapters is a chorus too.</summary>
    public const double RepeatedElsewhere = 0.6;

    /// <summary>The chorus label needs this much of its words repeated (or the title in it).</summary>
    public const double MinChorusRepeat = 0.35;

    /// <summary>Returns the manifest with <see cref="Chapter.AutoName"/> set on every chapter.</summary>
    /// <param name="title">The song's title, if known: the chapter that sings it is likely the chorus.</param>
    public static AnalysisManifest Name(AnalysisManifest manifest, string? title = null)
    {
        var names = Names(manifest, title ?? TitleFromFile(manifest.Source.SourcePath));
        return manifest with { Chapters = manifest.Chapters.Select((c, i) => c with { AutoName = names[i] }).ToList() };
    }

    /// <summary>The section names, one per chapter, numbered where a kind comes more than once.</summary>
    public static IReadOnlyList<string> Names(AnalysisManifest manifest, string? title)
    {
        var chapters = manifest.Chapters;
        var n = chapters.Count;
        if (n == 0) return [];
        var timed = manifest.Lyrics is { IsTimed: true };
        var sung = chapters.Select(c => timed ? IsSung(c, manifest.Lyrics!) : HasVocals(c)).ToArray();
        var lines = chapters.Select(c => timed ? c.Lyrics.Select(l => Words(l.Text)).Where(w => w.Length > 0).ToList() : []).ToList();
        var titleWords = Words(title ?? "");

        // per chapter: share of its words in lines heard again (elsewhere in it or in another chapter)
        // and the share in lines heard in another chapter
        var repeat = new double[n];
        var elsewhere = new double[n];
        var hasTitle = new bool[n];
        for (var i = 0; i < n; i++)
        {
            int total = 0, repeated = 0, inOthers = 0;
            for (var k = 0; k < lines[i].Count; k++)
            {
                var line = lines[i][k];
                total += line.Length;
                var other = lines.Where((_, j) => j != i).Any(o => o.Any(l => Similar(line, l)));
                if (other) inOthers += line.Length;
                if (other || lines[i].Where((_, m) => m != k).Any(l => Similar(line, l))) repeated += line.Length;
            }
            repeat[i] = total == 0 ? 0 : (double)repeated / total;
            elsewhere[i] = total == 0 ? 0 : (double)inOthers / total;
            hasTitle[i] = titleWords.Length > 0 && lines[i].Any(l => Contains(l, titleWords));
        }

        // the chorus: the sung label whose chapters repeat their words most (the title counts in)
        string? chorusLabel = null;
        var best = 0.0;
        foreach (var group in Enumerable.Range(0, n).Where(i => timed && sung[i]).GroupBy(i => chapters[i].Label))
        {
            var r = group.Average(i => repeat[i]);
            var t = group.Count(i => hasTitle[i]) / (double)group.Count();
            var count = group.Count();
            if (r < MinChorusRepeat && t < 0.5) continue;
            // a chorus comes back more often than anything else
            var score = r + 0.4 * t + Math.Min(0.3, 0.1 * (count - 1));
            if (score > best) { best = score; chorusLabel = group.Key; }
        }
        if (!timed)
        {
            // without timed lyrics only the order says it: of the sung labels that come back, the first is the
            // verse and the next the chorus
            var recurring = Enumerable.Range(0, n).Where(i => sung[i]).GroupBy(i => chapters[i].Label)
                .Where(g => g.Count() >= 2).OrderBy(g => g.First()).Select(g => g.Key).ToList();
            if (recurring.Count >= 2) chorusLabel = recurring[1];
        }
        var chorusLines = Enumerable.Range(0, n).Where(i => sung[i] && chapters[i].Label == chorusLabel)
            .SelectMany(i => lines[i]).ToList();
        // chorus chapters: the chorus label's, and (the chord labels split more than the song does) those
        // singing the chorus's lines, or mostly lines that come back elsewhere
        var isChorus = Enumerable.Range(0, n).Select(i => sung[i] && chorusLabel is not null
            && (chapters[i].Label == chorusLabel
                || (lines[i].Count > 0 && (Share(lines[i], chorusLines) >= ChorusLike || elsewhere[i] >= RepeatedElsewhere)))).ToArray();
        var firstChorus = Array.IndexOf(isChorus, true);

        // a pre-chorus: a sung label (not the first verse's), first heard before the first chorus, that is
        // always followed by a chorus
        var firstSung = Array.IndexOf(sung, true);
        var preChorusLabels = Enumerable.Range(0, n)
            .Where(i => sung[i] && !isChorus[i] && i != firstSung && firstChorus >= 0)
            .GroupBy(i => chapters[i].Label)
            .Where(g => g.Key != chapters[firstSung].Label && g.First() < firstChorus && g.All(i => i + 1 < n && isChorus[i + 1]))
            .Select(g => g.Key).ToHashSet();

        // the other sung chapters are verses, but for one bridge: chords heard only there, after the first
        // chorus, the last such run before the last chorus (the chord labels split often, so not every
        // new progression is a bridge)
        var sungCount = Enumerable.Range(0, n).Where(i => sung[i] && !isChorus[i]).GroupBy(i => chapters[i].Label)
            .ToDictionary(g => g.Key, g => (Count: g.Count(), First: g.First()));
        var kinds = new string[n];
        var lastSung = Array.LastIndexOf(sung, true);
        var lastChorus = Array.LastIndexOf(isChorus, true);
        // ... and after the second chorus: what follows the first is verse 2
        var chorusRuns = Enumerable.Range(0, n).Where(i => isChorus[i] && (i == 0 || !isChorus[i - 1])).ToList();
        var afterSecond = chorusRuns.Count >= 2 ? chorusRuns[1] : n;
        bool Candidate(int i) => sung[i] && !isChorus[i] && !preChorusLabels.Contains(chapters[i].Label)
            && i > afterSecond && i < lastChorus && sungCount[chapters[i].Label].Count == 1;
        var bridge = new HashSet<int>();
        for (var i = lastChorus - 1; i > afterSecond; i--)
        {
            if (Candidate(i)) bridge.Add(i);
            else if (bridge.Count > 0) break;
        }
        for (var i = 0; i < n; i++)
        {
            var label = chapters[i].Label;
            if (!sung[i]) kinds[i] = firstSung < 0 ? (i == 0 ? Intro : i == n - 1 ? Outro : Instrumental)
                : i < firstSung ? Intro : i > lastSung ? Outro : Instrumental;
            else if (isChorus[i]) kinds[i] = Chorus;
            else if (preChorusLabels.Contains(label)) kinds[i] = PreChorus;
            // the end: a last sung chapter after the last chorus to chords of its own, sung only in part
            else if (i == n - 1 && i > lastChorus && lastChorus >= 0 && sungCount[label].Count == 1
                     && SungShare(chapters[i], manifest.Lyrics) < 0.4) kinds[i] = Outro;
            else kinds[i] = bridge.Contains(i) ? Bridge : Verse;
        }
        return Number(kinds);
    }

    // "Verse 1", "Verse 2" ... where a kind comes more than once; a run of the same kind counts once
    // (a chorus the segmenter cut in two is one chorus); Intro and Outro are never numbered.
    private static IReadOnlyList<string> Number(string[] kinds)
    {
        var runs = new Dictionary<string, int>();
        for (var i = 0; i < kinds.Length; i++)
            if (i == 0 || kinds[i - 1] != kinds[i]) runs[kinds[i]] = runs.GetValueOrDefault(kinds[i]) + 1;
        var seen = new Dictionary<string, int>();
        var names = new string[kinds.Length];
        for (var i = 0; i < kinds.Length; i++)
        {
            var kind = kinds[i];
            if (i == 0 || kinds[i - 1] != kind) seen[kind] = seen.GetValueOrDefault(kind) + 1;
            names[i] = runs[kind] > 1 && kind is not (Intro or Outro) ? $"{kind} {seen[kind]}" : kind;
        }
        return names;
    }

    private static bool IsSung(Chapter chapter, Lyrics lyrics)
    {
        var seconds = SungSeconds(chapter, lyrics);
        var length = (chapter.End - chapter.Start).TotalSeconds;
        // a line of bleed or an ad-lib in a long chapter does not make it sung
        return seconds >= Math.Min(MinSungSeconds, 0.5 * length) && seconds >= MinSungShare * length;
    }

    // Share of the chapter with words sung in it (1 without timed lyrics: nothing says otherwise).
    private static double SungShare(Chapter chapter, Lyrics? lyrics) => lyrics is { IsTimed: true }
        ? SungSeconds(chapter, lyrics) / Math.Max(1e-3, (chapter.End - chapter.Start).TotalSeconds) : 1;

    private static double SungSeconds(Chapter chapter, Lyrics lyrics)
    {
        var seconds = 0.0;
        foreach (var line in lyrics.Lines.Where(l => l.Start is not null))
        {
            var spans = line.Words.Count > 0
                ? line.Words.Select(w => (w.Start, End: w.End ?? w.Start + TimeSpan.FromSeconds(0.3)))
                : [(line.Start!.Value, End: line.End ?? line.Start!.Value + TimeSpan.FromSeconds(2))];
            foreach (var (start, end) in spans)
            {
                var overlap = (Min(end, chapter.End) - Max(start, chapter.Start)).TotalSeconds;
                if (overlap > 0) seconds += overlap;
            }
        }
        return seconds;
    }

    private static bool HasVocals(Chapter chapter) =>
        chapter.Tracks.Any(t => t.Stem.Equals("vocals", StringComparison.OrdinalIgnoreCase));

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    // Share of the words of these lines that are in one of the others.
    private static double Share(List<string[]> lines, List<string[]> others)
    {
        var total = lines.Sum(l => l.Length);
        return total == 0 ? 0 : lines.Where(l => others.Any(o => Similar(l, o))).Sum(l => l.Length) / (double)total;
    }

    internal static bool Similar(string[] a, string[] b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        var sa = a.ToHashSet();
        var sb = b.ToHashSet();
        var common = sa.Count(sb.Contains);
        return common / (double)(sa.Count + sb.Count - common) >= SameLine;
    }

    // The phrase in the line, with one word in it allowed to differ when it has three or more
    // (speech recognition hears "Rolling in the deep" as "Falling in the deep").
    internal static bool Contains(string[] line, string[] phrase)
    {
        var allowed = phrase.Length >= 3 ? 1 : 0;
        for (var i = 0; i + phrase.Length <= line.Length; i++)
            if (phrase.Where((w, k) => line[i + k] != w).Count() <= allowed) return true;
        return false;
    }

    /// <summary>The words of a text, lower case, without accents and punctuation ("Don't" -> "dont").</summary>
    internal static string[] Words(string text)
    {
        var plain = new StringBuilder();
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark || ch is '\'' or '’') continue;
            plain.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }
        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    // "Artist - Title (Remastered).mp3" -> "Title"
    private static string? TitleFromFile(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var dash = name.IndexOf(" - ", StringComparison.Ordinal);
        if (dash < 0) return null;
        var title = name[(dash + 3)..];
        var paren = title.IndexOfAny(['(', '[']);
        return (paren > 0 ? title[..paren] : title).Trim();
    }
}
