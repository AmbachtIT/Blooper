using System.Security.Cryptography;
using System.Text.Json;

namespace Blooper.Tools;

/// <summary>
/// A newer release of the player on GitHub: its version, and the installer with the size and SHA-256 GitHub lists.
/// GitHub shows releases without a login only for a public repository; for a private one there is never an update.
/// </summary>
public sealed record PlayerUpdate(Version Version, Uri Installer, long Size, string Sha256)
{
    public const string LatestRelease = "https://api.github.com/repos/AmbachtIT/Blooper/releases/latest";
    public const string InstallerName = "BlooperSetup.exe";

    /// <summary>The newest release when it is newer than <paramref name="current"/> and has an installer; else null.</summary>
    public static async Task<PlayerUpdate?> CheckAsync(HttpClient http, string url, Version current, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("User-Agent", "BlooperPlayer");  // GitHub refuses requests without one
        request.Headers.Add("Accept", "application/vnd.github+json");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return null;
        return Parse(await response.Content.ReadAsStringAsync(ct), current);
    }

    public static PlayerUpdate? Parse(string json, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        if (!Version.TryParse(release.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)
            || version <= ThreeParts(current)) return null;
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != InstallerName) continue;
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            if (digest is null || !digest.StartsWith("sha256:", StringComparison.Ordinal)) return null;  // nothing to check it against
            return new PlayerUpdate(version, new Uri(asset.GetProperty("browser_download_url").GetString()!),
                asset.GetProperty("size").GetInt64(), digest["sha256:".Length..]);
        }
        return null;
    }

    /// <summary>1.0.5.0 (an assembly's version) as 1.0.5 (a release's), which would otherwise be the older one.</summary>
    public static Version ThreeParts(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>Downloads the installer into a folder and returns its path; throws when it is not the file GitHub lists.</summary>
    public async Task<string> DownloadAsync(HttpClient http, string folder, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, $"BlooperSetup-{Version}.exe");
        var partial = target + ".partial";
        try
        {
            using var response = await http.GetAsync(Installer, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var from = await response.Content.ReadAsStreamAsync(ct))
            await using (var to = File.Create(partial))
            {
                var buffer = new byte[1 << 17];
                long done = 0;
                int n;
                while ((n = await from.ReadAsync(buffer, ct)) > 0)
                {
                    done += n;
                    if (done > Size) break;
                    sha.AppendData(buffer, 0, n);
                    await to.WriteAsync(buffer.AsMemory(0, n), ct);
                    progress?.Report((double)done / Size);
                }
            }
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download is damaged (its checksum is wrong).");
            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch
        {
            try { File.Delete(partial); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
