using System.Globalization;
using System.Text.RegularExpressions;
using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

public sealed record LyricsReadResult(Lyrics Lyrics, IReadOnlyList<string> Warnings);

/// <summary>
/// Reads lyrics from a user-supplied file. Timing is optional:
/// <list type="bullet">
/// <item>LRC: <c>[mm:ss.xx]line</c>, several timestamps on one line (repeated chorus),
/// header tags such as <c>[ar:...]</c> and <c>[offset:+/-ms]</c>, an empty timed line
/// as an end marker, and enhanced LRC word timing <c>&lt;mm:ss.xx&gt;word</c>.</item>
/// <item>Plain text: one lyric line per text line, no timing.</item>
/// </list>
/// The format is decided by content, not extension: any line starting with a
/// timestamp makes the file LRC.
/// </summary>
public static partial class LyricsReader
{
    public static readonly string[] Extensions = [".lrc", ".txt"];

    [GeneratedRegex(@"^\[(\d+):(\d{1,2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex LineTimestamp();

    [GeneratedRegex(@"^\[([A-Za-z#]+):(.*)\]\s*$")]
    private static partial Regex TagLine();

    [GeneratedRegex(@"<(\d+):(\d{1,2})(?:[.:](\d{1,3}))?>")]
    private static partial Regex WordTimestamp();

    /// <summary>A lyrics file next to the song with the same name (song.lrc, then song.txt), or null.</summary>
    public static string? FindNextTo(string songPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(songPath)) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(songPath);
        return Extensions.Select(ext => Path.Combine(dir, stem + ext)).FirstOrDefault(File.Exists);
    }

    public static async Task<LyricsReadResult> ReadAsync(string path, CancellationToken ct = default)
        => Parse(await File.ReadAllTextAsync(path, ct), path);

    public static LyricsReadResult Parse(string content, string sourcePath)
    {
        var rawLines = content.Replace("\r\n", "\n").Split('\n');
        var timed = rawLines.Any(l => LineTimestamp().IsMatch(l.Trim()));
        return timed ? ParseLrc(rawLines, sourcePath) : ParsePlain(rawLines, sourcePath);
    }

    private static LyricsReadResult ParsePlain(string[] rawLines, string sourcePath)
    {
        var lines = rawLines
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Select(l => new LyricLine(l, null, null))
            .ToList();
        return new LyricsReadResult(new Lyrics(sourcePath, lines), []);
    }

    private static LyricsReadResult ParseLrc(string[] rawLines, string sourcePath)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        // Every timestamp occurrence; Text == "" marks the end of the previous line.
        var entries = new List<(TimeSpan Start, string Body)>();

        for (var n = 0; n < rawLines.Length; n++)
        {
            var line = rawLines[n].Trim();
            if (line.Length == 0) continue;

            var stamps = new List<TimeSpan>();
            Match m;
            while ((m = LineTimestamp().Match(line)).Success)
            {
                stamps.Add(ToTime(m));
                line = line[m.Length..].TrimStart();
            }

            if (stamps.Count > 0)
            {
                foreach (var s in stamps) entries.Add((s, line));
                continue;
            }

            var tag = TagLine().Match(line);
            if (tag.Success)
            {
                tags[tag.Groups[1].Value] = tag.Groups[2].Value.Trim();
                continue;
            }

            warnings.Add($"line {n + 1} has no timestamp and was skipped: \"{line}\"");
        }

        var offset = TimeSpan.Zero;
        if (tags.TryGetValue("offset", out var offsetText))
        {
            if (int.TryParse(offsetText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ms))
                offset = TimeSpan.FromMilliseconds(ms);
            else
                warnings.Add($"invalid [offset:{offsetText}] ignored");
        }

        // LRC spec: a positive offset makes lyrics appear sooner.
        TimeSpan Shift(TimeSpan t) => t - offset < TimeSpan.Zero ? TimeSpan.Zero : t - offset;

        var ordered = entries.Select(e => (Start: Shift(e.Start), e.Body)).OrderBy(e => e.Start).ToList();
        var lines = new List<LyricLine>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var (start, body) = ordered[i];
            var words = ParseWords(body, start, Shift);
            var text = words.Count > 0
                ? string.Join(" ", words.Select(w => w.Text))
                : WordTimestamp().Replace(body, "").Trim();
            if (text.Length == 0) continue; // end marker

            TimeSpan? end = i + 1 < ordered.Count ? ordered[i + 1].Start : null;
            if (words.Count > 0)
                words[^1] = words[^1] with { End = words[^1].End ?? end };
            lines.Add(new LyricLine(text, start, end) { Words = words });
        }

        return new LyricsReadResult(new Lyrics(sourcePath, lines) { Tags = tags }, warnings);
    }

    /// <summary>Enhanced LRC words; empty when the line has no &lt;mm:ss.xx&gt; tags.</summary>
    private static List<LyricWord> ParseWords(string body, TimeSpan lineStart, Func<TimeSpan, TimeSpan> shift)
    {
        var matches = WordTimestamp().Matches(body);
        if (matches.Count == 0) return [];

        var pieces = new List<(TimeSpan Start, string Text)>();
        TimeSpan? lastEnd = null;
        var leading = body[..matches[0].Index].Trim();
        if (leading.Length > 0) pieces.Add((lineStart, leading));
        for (var i = 0; i < matches.Count; i++)
        {
            var from = matches[i].Index + matches[i].Length;
            var to = i + 1 < matches.Count ? matches[i + 1].Index : body.Length;
            var text = body[from..to].Trim();
            var time = shift(ToTime(matches[i]));
            if (text.Length > 0) pieces.Add((time, text));
            else if (i + 1 == matches.Count) lastEnd = time; // trailing tag: end of the last word
        }
        return Words(pieces, lastEnd);
    }

    private static List<LyricWord> Words(List<(TimeSpan Start, string Text)> pieces, TimeSpan? lastEnd)
        => pieces.Select((p, i) => new LyricWord(
            p.Text, p.Start, i + 1 < pieces.Count ? pieces[i + 1].Start : lastEnd)).ToList();

    private static TimeSpan ToTime(Match m)
    {
        var minutes = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var fraction = m.Groups[3].Success
            ? double.Parse("0." + m.Groups[3].Value, CultureInfo.InvariantCulture)
            : 0.0;
        return TimeSpan.FromSeconds(minutes * 60 + seconds + fraction);
    }

    /// <summary>
    /// The timed lines that start inside the chapter. Lines before the first chapter
    /// (e.g. during a pickup) go to the first one, lines after the last to the last one.
    /// </summary>
    public static IReadOnlyList<LyricLine> ForChapter(Lyrics? lyrics, Chapter chapter, bool isFirst, bool isLast)
    {
        if (lyrics is null) return [];
        return lyrics.Lines
            .Where(l => l.Start is { } s
                && (s >= chapter.Start || isFirst)
                && (s < chapter.End || isLast))
            .ToList();
    }
}
