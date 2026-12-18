using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class LyricsRecognitionTests
{
    private static TranscriptWord W(string word, double start, double end) => new(word, start, end, 0.9);

    private static Transcript T(params TranscriptSegment[] segments) => new("turbo", "en", segments);

    private static TranscriptSegment Seg(params TranscriptWord[] words)
        => new(words[0].Start, words[^1].End, string.Join(" ", words.Select(w => w.Word)), words);

    private static Lyrics Untimed(params string[] lines)
        => new("song.txt", lines.Select(l => new LyricLine(l, null, null)).ToList());

    [Fact]
    public void TranscriptLinesSplitOnPauses()
    {
        var transcript = T(Seg(W("one", 1, 1.4), W("two", 1.5, 2), W("three", 3.5, 4)), Seg(W("four", 4.2, 5)));

        var lyrics = LyricsTranscriber.ToLyrics(transcript, "vocals.wav")!;

        Assert.Equal(LyricsOrigin.Transcribed, lyrics.Origin);
        Assert.Equal("turbo", lyrics.RecognitionModel);
        Assert.Equal(["one two", "three", "four"], lyrics.Lines.Select(l => l.Text));
        Assert.Equal(TimeSpan.FromSeconds(2), lyrics.Lines[0].End);
        Assert.Equal(2, lyrics.Lines[0].Words.Count);
    }

    [Fact]
    public void EmptyTranscriptGivesNoLyrics()
        => Assert.Null(LyricsTranscriber.ToLyrics(T(), "vocals.wav"));

    [Fact]
    public void AlignmentKeepsUserTextAndTakesRecognizedTiming()
    {
        var lyrics = Untimed("Don't stop, now", "Keep on going");
        var transcript = T(Seg(W("dont", 10, 10.4), W("stop", 10.5, 11), W("now", 11.1, 11.5)),
                           Seg(W("keep", 20, 20.3), W("on", 20.4, 20.6), W("going", 20.7, 21.5)));

        var (aligned, matched) = LyricsAligner.Align(lyrics, transcript);

        Assert.Equal(1.0, matched);
        Assert.Equal(LyricsOrigin.FileAligned, aligned.Origin);
        Assert.Equal(["Don't stop, now", "Keep on going"], aligned.Lines.Select(l => l.Text));
        Assert.Equal(TimeSpan.FromSeconds(10), aligned.Lines[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(11.5), aligned.Lines[0].End);
        Assert.Equal(["Don't", "stop,", "now"], aligned.Lines[0].Words.Select(w => w.Text));
        Assert.Equal(TimeSpan.FromSeconds(20.7), aligned.Lines[1].Words[2].Start);
    }

    [Fact]
    public void MisrecognizedWordIsInterpolatedBetweenNeighbors()
    {
        var lyrics = Untimed("the quick brown fox");
        // Recognition heard "crown" for "brown" -> still similar enough to match...
        // "kwik" for "quick" (0.4) is not: that one gets interpolated.
        var transcript = T(Seg(W("the", 1, 1.5), W("kwik", 1.5, 2), W("crown", 2.5, 3), W("fox", 3, 4)));

        var (aligned, matched) = LyricsAligner.Align(lyrics, transcript);

        Assert.Equal(0.75, matched);
        var words = aligned.Lines[0].Words;
        Assert.Equal(4, words.Count);
        Assert.Equal(TimeSpan.FromSeconds(1.5), words[1].Start); // between "the" (ends 1.5) and "brown" (starts 2.5)
        Assert.Equal(TimeSpan.FromSeconds(2.5), words[1].End);
    }

    [Fact]
    public void LinesRecognitionMissedEntirelyStayUntimed()
    {
        var lyrics = Untimed("first line here", "a passage nobody recognized", "last line here");
        var transcript = T(Seg(W("first", 1, 1.3), W("line", 1.3, 1.6), W("here", 1.6, 2)),
                           Seg(W("last", 60, 60.3), W("line", 60.3, 60.6), W("here", 60.6, 61)));

        var (aligned, _) = LyricsAligner.Align(lyrics, transcript);

        Assert.NotNull(aligned.Lines[0].Start);
        Assert.Null(aligned.Lines[1].Start); // 58 s for 4 words: too long to interpolate
        Assert.Equal(TimeSpan.FromSeconds(60), aligned.Lines[2].Start);
    }

    [Fact]
    public void ExtraRecognizedWordsAreSkipped()
    {
        var lyrics = Untimed("hold me tight");
        var transcript = T(Seg(W("oh", 0, 0.5), W("hold", 1, 1.5), W("me", 1.5, 2), W("yeah", 2, 2.5), W("tight", 2.5, 3)));

        var (aligned, matched) = LyricsAligner.Align(lyrics, transcript);

        Assert.Equal(1.0, matched);
        Assert.Equal(TimeSpan.FromSeconds(1), aligned.Lines[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(2.5), aligned.Lines[0].Words[2].Start);
    }

    [Theory]
    [InlineData("Don't,", "dont")]
    [InlineData("Café", "cafe")]
    [InlineData("--", "")]
    public void NormalizeKeepsLettersAndDigits(string input, string expected)
        => Assert.Equal(expected, LyricsAligner.Normalize(input));

    [Fact]
    public void SimilarityIsOneMinusRelativeEditDistance()
    {
        Assert.Equal(1.0, LyricsAligner.Similarity("love", "love"));
        Assert.Equal(0.8, LyricsAligner.Similarity("gonna", "gona"), 6);
        Assert.Equal(0.0, LyricsAligner.Similarity("", "x"));
    }
}
