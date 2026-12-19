using System.Text;
using System.Text.RegularExpressions;

namespace Blooper.Analyzer.Library;

/// <summary>
/// Where a song's results go in the library output: &lt;Artist&gt;\&lt;Title&gt;, always two levels,
/// whatever the folders of the song files look like.
/// </summary>
/// <remarks>
/// Names are trimmed, characters Windows does not allow become "_", and runs of white space one
/// space. Spellings of one artist that differ only in case, punctuation, spacing or a leading
/// "The" (Beatles / The Beatles, Greenday / Green Day) share a folder: the folder the catalog has
/// for that artist already, or for a new set of songs the most common spelling. Two songs with
/// the same artist and title get "Title (2)", "Title (3)"...
/// </remarks>
public static partial class SongLayout
{
    private const int MaxNameLength = 100;
    private static readonly HashSet<char> Invalid = [.. Path.GetInvalidFileNameChars()];
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();

    [GeneratedRegex(@"^the\s+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingThe();

    /// <summary>A safe folder name: trimmed, no characters Windows forbids, no trailing dots; <paramref name="fallback"/> if nothing is left.</summary>
    public static string FolderName(string? name, string fallback)
    {
        var sb = new StringBuilder();
        foreach (var c in name ?? "") sb.Append(char.IsWhiteSpace(c) ? ' ' : Invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        var s = WhiteSpace().Replace(sb.ToString(), " ").Trim().TrimEnd('.', ' ');
        if (s.Length > MaxNameLength) s = s[..MaxNameLength].TrimEnd('.', ' ');
        if (s.Length == 0 || s.All(c => c == '_')) s = fallback;
        return Reserved.Contains(s) ? s + "_" : s;
    }

    /// <summary>What makes two artist spellings the same artist: lower case, letters and digits, no leading "The", "&amp;" as "and".</summary>
    public static string ArtistKey(string artist)
    {
        var s = LeadingThe().Replace(artist.Trim().ToLowerInvariant().Replace("&", "and"), "");
        return new string(s.Where(char.IsLetterOrDigit).ToArray());
    }

    /// <summary>The preferred spelling of an artist among several: the most common, then the one with more capitals, then the longer.</summary>
    public static string PreferredSpelling(IEnumerable<string> spellings)
        => spellings.GroupBy(s => s.Trim(), StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key.Count(char.IsUpper)).ThenByDescending(g => g.Key.Length)
            .ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;

    /// <summary>
    /// The folder (relative to the output root) for a song: &lt;artist folder&gt;\&lt;title&gt;, where the
    /// artist folder is <paramref name="artistFolders"/>' one for this artist if it has one, and
    /// the title gets " (2)" etc. while <paramref name="taken"/> says the folder belongs to another song.
    /// </summary>
    public static string SongFolder(string artist, string title, string fileName,
        IReadOnlyDictionary<string, string> artistFolders, Func<string, bool> taken)
    {
        var artistFolder = artistFolders.TryGetValue(ArtistKey(artist), out var known)
            ? known : FolderName(artist, "Unknown artist");
        var titleFolder = FolderName(title, FolderName(Path.GetFileNameWithoutExtension(fileName), "Untitled"));
        var folder = Path.Combine(artistFolder, titleFolder);
        for (var n = 2; taken(folder); n++) folder = Path.Combine(artistFolder, $"{titleFolder} ({n})");
        return folder;
    }

    /// <summary>The artist folders in use in a catalog: artist key -> the folder its songs are in.</summary>
    public static Dictionary<string, string> ArtistFolders(IEnumerable<CatalogEntry> entries)
    {
        var result = new Dictionary<string, string>();
        foreach (var e in entries.Where(e => e.Status == "ok" && e.OutputFolder.Length > 0))
        {
            var parts = e.OutputFolder.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parts.Length == 2) result.TryAdd(ArtistKey(e.Artist), parts[0]);
        }
        return result;
    }
}
