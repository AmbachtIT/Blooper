using System.Globalization;
using System.Text;
using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

public sealed record AlignmentResult(Lyrics Lyrics, double MatchedFraction);

/// <summary>
/// Gives untimed lyrics (the user's text) the timing of a speech-recognition
/// transcript. The user's words are aligned to the recognized words in order
/// (Needleman-Wunsch on normalized words with fuzzy matching), so the user's text
/// is kept verbatim and only the timing comes from recognition. Words without a
/// match get times interpolated between their matched neighbors.
/// </summary>
public static class LyricsAligner
{
    // Two words match if their normalized spellings are at least this similar
    // (1 - edit distance / length): "gonna"/"gona" (0.8) match, "night"/"nite" (0.4) don't.
    public const double MatchSimilarity = 0.75;
    // Don't spread unmatched words over a stretch longer than this per word: the gap
    // is a pause (or a passage recognition missed), not slow singing.
    public const double MaxInterpolatedSecondsPerWord = 2.0;
    // Across such a pause, unmatched words that share a line with a matched neighbor
    // are placed right next to it, this long each.
    public const double PackedWordSeconds = 0.3;

    private const int MatchScore = 2;
    private const int MismatchScore = -1;
    private const int GapScore = -1;

    public static AlignmentResult Align(Lyrics lyrics, Transcript transcript)
    {
        var tokens = new List<(int Line, string Text, string Norm)>();
        for (var l = 0; l < lyrics.Lines.Count; l++)
            foreach (var t in lyrics.Lines[l].Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                tokens.Add((l, t, Normalize(t)));

        var recognized = transcript.Words.Select(w => (Word: w, Norm: Normalize(w.Word))).ToList();
        var pairs = AlignSequences(tokens.Select(t => t.Norm).ToList(), recognized.Select(r => r.Norm).ToList());

        // Times per token: matched tokens take the recognized word's times.
        var start = new double?[tokens.Count];
        var end = new double?[tokens.Count];
        var probability = new double?[tokens.Count];
        foreach (var (i, j) in pairs)
        {
            start[i] = recognized[j].Word.Start;
            end[i] = recognized[j].Word.End;
            probability[i] = recognized[j].Word.Probability;
        }
        Interpolate(start, end, tokens.Select(t => t.Line).ToArray());

        var lines = new List<LyricLine>(lyrics.Lines.Count);
        for (var l = 0; l < lyrics.Lines.Count; l++)
        {
            var idx = Enumerable.Range(0, tokens.Count).Where(i => tokens[i].Line == l).ToList();
            var timed = idx.Where(i => start[i] is not null).ToList();
            if (timed.Count == 0)
            {
                lines.Add(lyrics.Lines[l] with { Start = null, End = null, Words = [] });
                continue;
            }
            var words = timed.Count == idx.Count
                ? idx.Select(i => new LyricWord(tokens[i].Text, Seconds(start[i]!.Value), Seconds(end[i]!.Value))
                {
                    Probability = probability[i],
                }).ToList()
                : [];
            lines.Add(lyrics.Lines[l] with
            {
                Start = Seconds(start[timed[0]]!.Value),
                End = Seconds(end[timed[^1]]!.Value),
                Words = words,
            });
        }

        var matchable = tokens.Count(t => t.Norm.Length > 0);
        var fraction = matchable == 0 ? 0 : pairs.Count / (double)matchable;
        var aligned = lyrics with { Lines = lines };
        return new AlignmentResult(
            aligned with
            {
                Origin = LyricsOrigin.FileAligned,
                MatchedFraction = fraction,
                RecognitionModel = transcript.Model,
                Language = transcript.Language,
            },
            fraction);
    }

    /// <summary>Lowercase letters and digits only: "Don't," -> "dont".</summary>
    internal static string Normalize(string word)
    {
        var sb = new StringBuilder(word.Length);
        foreach (var c in word.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    internal static double Similarity(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return 1.0 - d[a.Length, b.Length] / (double)Math.Max(a.Length, b.Length);
    }

    /// <summary>Global alignment; returns (user index, recognized index) for matched words, in order.</summary>
    internal static List<(int User, int Recognized)> AlignSequences(IReadOnlyList<string> user, IReadOnlyList<string> recognized)
    {
        int n = user.Count, m = recognized.Count;
        var score = new int[n + 1, m + 1];
        for (var i = 1; i <= n; i++) score[i, 0] = i * GapScore;
        for (var j = 1; j <= m; j++) score[0, j] = j * GapScore;

        bool Match(int i, int j) => Similarity(user[i], recognized[j]) >= MatchSimilarity;

        for (var i = 1; i <= n; i++)
            for (var j = 1; j <= m; j++)
                score[i, j] = Math.Max(
                    score[i - 1, j - 1] + (Match(i - 1, j - 1) ? MatchScore : MismatchScore),
                    Math.Max(score[i - 1, j] + GapScore, score[i, j - 1] + GapScore));

        var pairs = new List<(int, int)>();
        int a = n, b = m;
        while (a > 0 && b > 0)
        {
            var matched = Match(a - 1, b - 1);
            if (score[a, b] == score[a - 1, b - 1] + (matched ? MatchScore : MismatchScore))
            {
                if (matched) pairs.Add((a - 1, b - 1));
                a--; b--;
            }
            else if (score[a, b] == score[a - 1, b] + GapScore) a--;
            else b--;
        }
        pairs.Reverse();
        return pairs;
    }

    /// <summary>
    /// Time the unmatched tokens. Between two matched neighbors they are spread evenly,
    /// unless that gap is a pause (over <see cref="MaxInterpolatedSecondsPerWord"/> per
    /// word): then tokens on the same line as the next matched word are packed just
    /// before it, those on the line of the previous one just after it, and the rest
    /// stay untimed. Tokens before the first or after the last match are packed the
    /// same way against their neighbor when they share its line.
    /// </summary>
    internal static void Interpolate(double?[] start, double?[] end, int[] line)
    {
        var i = 0;
        while (i < start.Length)
        {
            if (start[i] is not null) { i++; continue; }
            var runStart = i;
            while (i < start.Length && start[i] is null) i++;
            var runEnd = i; // exclusive
            int? prev = runStart > 0 ? runStart - 1 : null;
            int? next = runEnd < start.Length ? runEnd : null;

            if (prev is { } p && next is { } n)
            {
                var from = end[p]!.Value;
                var slot = (start[n]!.Value - from) / (runEnd - runStart);
                if (slot > 0 && slot <= MaxInterpolatedSecondsPerWord)
                {
                    for (var k = runStart; k < runEnd; k++)
                    {
                        start[k] = from + (k - runStart) * slot;
                        end[k] = from + (k - runStart + 1) * slot;
                    }
                    continue;
                }
            }

            // A pause: pack against the neighbor on the same line.
            var after = prev is { } pp ? Enumerable.Range(runStart, runEnd - runStart).TakeWhile(k => line[k] == line[pp]).ToList() : [];
            var before = next is { } nn ? Enumerable.Range(runStart, runEnd - runStart).Reverse().TakeWhile(k => line[k] == line[nn]).Reverse().ToList() : [];
            var t = prev is { } p2 ? end[p2]!.Value : 0;
            foreach (var k in after)
            {
                start[k] = t;
                end[k] = t += PackedWordSeconds;
            }
            if (next is { } n2)
            {
                var available = after.Count > 0 ? start[n2]!.Value - t : double.MaxValue;
                var width = Math.Min(PackedWordSeconds, available / Math.Max(1, before.Count));
                var u = start[n2]!.Value - before.Count * width;
                foreach (var k in before.Where(k => start[k] is null))
                {
                    start[k] = Math.Max(0, u);
                    end[k] = Math.Max(0, u += width);
                }
            }
        }
    }

    private static TimeSpan Seconds(double s) => TimeSpan.FromSeconds(s);
}
