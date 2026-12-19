using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blooper.Tools;

namespace Blooper.Analyzer.Library;

/// <summary>Artist and title of a song file, from its tags or else its file name.</summary>
public static partial class SongInfo
{
    /// <summary>
    /// The length the file claims, or null if unknown: the smaller of the duration in its header
    /// and its size divided by the audio bit rate. Both can be wrong in old VBR files (claims of
    /// 997 s and 1117 s for songs that decode cleanly to 217 s and 279 s), so use it together
    /// with <see cref="DecodeErrorsAsync"/>.
    /// </summary>
    public static async Task<double?> ContainerSecondsAsync(string path, CancellationToken ct = default)
    {
        var result = await ProcessRunner.RunAsync("ffprobe",
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "format=duration:stream=bit_rate",
             "-of", "default=nw=1", path], ct: ct);
        if (!result.Succeeded) return null;
        double? header = null, bitRate = null;
        foreach (var line in result.Stdout.Split('\n', StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('=', 2);
            if (parts.Length != 2 || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0)
                continue;
            if (parts[0] == "duration") header = v;
            else if (parts[0] == "bit_rate") bitRate = v;
        }
        double? fromSize = bitRate is { } br ? new FileInfo(path).Length * 8 / br : null;
        return header is { } h && fromSize is { } f ? Math.Min(h, f) : header ?? fromSize;
    }

    /// <summary>The first decoder errors ffmpeg reports for the file, or null if it decodes cleanly.</summary>
    public static async Task<string?> DecodeErrorsAsync(string path, CancellationToken ct = default)
    {
        var result = await ProcessRunner.RunAsync("ffmpeg",
            ["-hide_banner", "-nostdin", "-v", "error", "-i", path, "-f", "null", "-"], ct: ct);
        var errors = result.Stderr.Trim();
        return errors.Length == 0 ? null : errors.Split('\n')[0].Trim();
    }

    public static async Task<(string Artist, string Title)> ReadAsync(string path, string libraryRelativePath, CancellationToken ct = default)
    {
        var fromName = FromFileName(libraryRelativePath);
        var (artist, title) = await ReadTagsAsync(path, ct);
        var a = IsUsable(artist) ? Clean(artist!) : fromName.Artist;
        var t = IsUsable(title) && !TrackPlaceholder().IsMatch(title!) ? Clean(title!) : fromName.Title;
        return (a, WithoutArtist(t, a));
    }

    /// <summary>"Batiste - Vakantieliefde" by Batiste -> "Vakantieliefde" (some title tags repeat the artist).</summary>
    internal static string WithoutArtist(string title, string artist)
    {
        foreach (var sep in new[] { " - ", " – ", ": " })
        {
            var prefix = artist + sep;
            if (title.Length > prefix.Length && title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return title[prefix.Length..].Trim();
        }
        return title;
    }

    private static async Task<(string? Artist, string? Title)> ReadTagsAsync(string path, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync("ffprobe",
            ["-v", "error", "-show_entries", "format_tags=artist,title", "-of", "json", path], ct: ct);
        if (!result.Succeeded) return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(result.Stdout);
            if (!doc.RootElement.TryGetProperty("format", out var format) || !format.TryGetProperty("tags", out var tags))
                return (null, null);
            string? Tag(string name) => tags.EnumerateObject()
                .FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String } v
                ? v.GetString() : null;
            return (Tag("artist"), Tag("title"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static bool IsUsable(string? s)
        => !string.IsNullOrWhiteSpace(s) && !s.Contains("www.", StringComparison.OrdinalIgnoreCase)
           && !s.Trim().Equals("unknown", StringComparison.OrdinalIgnoreCase)
           && !s.Trim().StartsWith("unknown artist", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "Artist - Title.mp3", "01 - Title.mp3" (artist from the folder), "101-artist-title-ukp.mp3",
    /// "01-The Beatles-Love Me Do.mp3" and the like.
    /// </summary>
    public static (string Artist, string Title) FromFileName(string libraryRelativePath)
    {
        var parts = libraryRelativePath.Replace('\\', '/').Split('/');
        var folderArtist = parts.Length > 1 ? Clean(FolderArtist().Replace(parts[0], "")) : "";
        var name = Path.GetFileNameWithoutExtension(parts[^1]);
        if (!name.Contains(' ')) name = name.Replace('_', ' ');
        name = ReleaseSuffix().Replace(name, "");
        name = LeadingTrack().Replace(name, "");

        var pieces = name.Split(" - ", 2, StringSplitOptions.TrimEntries);
        if (pieces.Length < 2 && name.Count(c => c == '-') >= 1 && !name.Contains(" -") && !name.Contains("- "))
            pieces = name.Split('-', 2, StringSplitOptions.TrimEntries);
        if (pieces.Length == 2 && pieces[0].Length > 0)
        {
            // "Acda En De Munnik - 01 - Duivel is dood": drop a track number after the artist.
            var title = LeadingTrack().Replace(pieces[1], "");
            return (Clean(pieces[0]), Clean(title));
        }
        return (folderArtist.Length > 0 ? folderArtist : "Unknown", Clean(name));
    }

    private static string Clean(string s)
    {
        s = MultiSpace().Replace(s.Replace('_', ' '), " ").Trim(' ', '-', '.');
        // all-lowercase names ("amy winehouse") get title case
        if (s != s.ToLowerInvariant()) return s;
        // capitalize words that start with a letter ("10cc" stays "10cc")
        return string.Join(' ', s.Split(' ').Select(w =>
            w.Length > 0 && char.IsLetter(w[0]) ? char.ToUpperInvariant(w[0]) + w[1..]
            : w.Length > 1 && w[0] == '(' && char.IsLetter(w[1]) ? "(" + char.ToUpperInvariant(w[1]) + w[2..]
            : w));
    }

    // A track number: digits followed by "." "-" or "_" ("12 - ", "101-", "04. "), or a zero-padded
    // or two/three-digit number followed by a space ("01 Marching", "07  Coldplay"). A single digit
    // followed by a space is part of the name ("2 Unlimited", "4 Non Blondes", "3 Doors Down").
    [GeneratedRegex(@"^\s*(\d{1,3}\s*[.\-_]+\s*|0\d\s+|\d{2,3}\s+)(?=\D)")]
    private static partial Regex LeadingTrack();

    [GeneratedRegex(@"-(ukp|tsm)$", RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseSuffix();

    [GeneratedRegex(@"\s*[\[(].*$|\s+-\s+\d{4}\s+-.*$")]
    private static partial Regex FolderArtist();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpace();

    [GeneratedRegex(@"^\s*track\s*\d+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrackPlaceholder();
}
