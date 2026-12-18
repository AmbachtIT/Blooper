namespace Blooper.Core;

/// <summary>Song lyrics, from a user-supplied .lrc (timed) or .txt (untimed) file.</summary>
public sealed record Lyrics(string SourcePath, IReadOnlyList<LyricLine> Lines)
{
    /// <summary>Tags from the LRC header, e.g. "ar" (artist), "ti" (title), "al" (album).</summary>
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();

    public bool IsTimed => Lines.Any(l => l.Start is not null);
}

/// <summary>
/// One line of lyrics. Start is null when the line has no timing. End is the start
/// of the next timed line (or of an empty LRC "end marker" line), null for the last.
/// </summary>
public sealed record LyricLine(string Text, TimeSpan? Start, TimeSpan? End)
{
    /// <summary>Word-level timing (enhanced LRC &lt;mm:ss.xx&gt; tags); empty if absent.</summary>
    public IReadOnlyList<LyricWord> Words { get; init; } = [];
}

public sealed record LyricWord(string Text, TimeSpan Start, TimeSpan? End);
