using System.Text.Json.Serialization;

namespace Blooper.Core;

/// <summary>
/// Song lyrics: from a user-supplied .lrc (timed) or .txt (untimed) file, a .txt file
/// aligned to the vocals by speech recognition, or transcribed from the vocals.
/// SourcePath is the lyrics file, or the vocal stem for transcribed lyrics.
/// </summary>
public sealed record Lyrics(string SourcePath, IReadOnlyList<LyricLine> Lines)
{
    /// <summary>How the lyrics and their timing were obtained.</summary>
    public LyricsOrigin Origin { get; init; } = LyricsOrigin.File;

    /// <summary>Speech recognition model used for transcription or alignment, if any.</summary>
    public string? RecognitionModel { get; init; }

    /// <summary>Language code (e.g. "en") detected by speech recognition, if any.</summary>
    public string? Language { get; init; }

    /// <summary>For aligned lyrics: share of the file's words matched to recognized words.</summary>
    public double? MatchedFraction { get; init; }

    /// <summary>Tags from the LRC header, e.g. "ar" (artist), "ti" (title), "al" (album).</summary>
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();

    public bool IsTimed => Lines.Any(l => l.Start is not null);
}

/// <summary>
/// One line of lyrics. Start is null when the line has no timing. End is when the
/// line ends: for LRC the start of the next timed line (or of an empty "end marker"
/// line), null for the last; for recognized timing, the end of the last word.
/// </summary>
public sealed record LyricLine(string Text, TimeSpan? Start, TimeSpan? End)
{
    /// <summary>Word-level timing (enhanced LRC &lt;mm:ss.xx&gt; tags); empty if absent.</summary>
    public IReadOnlyList<LyricWord> Words { get; init; } = [];
}

public sealed record LyricWord(string Text, TimeSpan Start, TimeSpan? End)
{
    /// <summary>Speech recognition's probability for this word; null if not recognized.</summary>
    public double? Probability { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<LyricsOrigin>))]
public enum LyricsOrigin
{
    /// <summary>Text and timing (if any) come from the user's lyrics file.</summary>
    File,
    /// <summary>Text from the user's file, timing from speech recognition on the vocals.</summary>
    FileAligned,
    /// <summary>Text and timing from speech recognition on the vocals.</summary>
    Transcribed,
}
