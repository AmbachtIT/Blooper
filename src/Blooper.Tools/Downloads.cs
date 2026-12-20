using System.IO.Compression;

namespace Blooper.Tools;

/// <summary>
/// Downloads for a machine with nothing installed: files and GitHub archives over HTTPS, into
/// Blooper's own folders (no admin rights, nothing installed system-wide).
/// </summary>
public static class Downloads
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

    static Downloads() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Blooper/1.0");

    /// <summary>Where Blooper keeps tools it downloaded itself (ffmpeg, uv, Python).</summary>
    public static string ToolsDir => Path.Combine(PythonEnvironment.Root, "tools");

    public static string FfmpegBinDir => Path.Combine(ToolsDir, "ffmpeg", "bin");

    /// <summary>
    /// Set (to anything) to act as on a machine without Python, ffmpeg and git on PATH: for testing
    /// the downloads. Blooper's own tools are still used.
    /// </summary>
    public static bool IgnoreSystemTools => Environment.GetEnvironmentVariable("BLOOPER_IGNORE_SYSTEM_TOOLS") is { Length: > 0 };

    /// <summary>Downloads <paramref name="url"/> to <paramref name="target"/>, logging progress every 10%.</summary>
    public static async Task DownloadAsync(string url, string target, string what, IConsoleLogger log, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        log.Info($"Downloading {what}" + (total is { } t ? $" ({t / 1e6:F0} MB)…" : "…"));
        var partial = target + ".partial";
        await using (var input = await response.Content.ReadAsStreamAsync(ct))
        await using (var output = File.Create(partial))
        {
            var buffer = new byte[1 << 20];
            long done = 0;
            var nextReport = 0.1;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total is > 0 && (double)done / total.Value >= nextReport)
                {
                    log.Info($"  {what}: {100.0 * done / total.Value:F0}%");
                    nextReport += 0.1;
                }
            }
        }
        File.Move(partial, target, overwrite: true);
    }

    /// <summary>
    /// Downloads a zip and extracts it into <paramref name="targetDir"/> (replacing it). With
    /// <paramref name="stripTopFolder"/>, the zip's single top folder is left out ("repo-commit/x" -> "x").
    /// </summary>
    public static async Task DownloadZipAsync(string url, string targetDir, string what, bool stripTopFolder, IConsoleLogger log,
        CancellationToken ct = default)
    {
        var zip = Path.Combine(ToolsDir, "downloads", Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await DownloadAsync(url, zip, what, log, ct);
            var temp = targetDir + ".extracting";
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
            ZipFile.ExtractToDirectory(zip, temp);
            var root = temp;
            if (stripTopFolder && Directory.GetDirectories(temp) is [var only] && Directory.GetFiles(temp).Length == 0) root = only;
            if (Directory.Exists(targetDir)) Directory.Delete(targetDir, recursive: true);
            Directory.CreateDirectory(Path.GetDirectoryName(targetDir)!);
            Directory.Move(root, targetDir);
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
        finally
        {
            if (File.Exists(zip)) File.Delete(zip);
        }
    }

    /// <summary>A GitHub repository at a commit, as its source archive (no git needed).</summary>
    public static string GitHubArchive(string repositoryUrl, string commit)
        => repositoryUrl.Replace("https://github.com/", "https://codeload.github.com/").TrimEnd('/') + "/zip/" + commit;
}
