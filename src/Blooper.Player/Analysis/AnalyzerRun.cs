using System.Diagnostics;
using System.IO;
using System.Text;

namespace Blooper.Player.Analysis;

/// <summary>
/// Runs the analyzer that ships with the player (Blooper.Cli.exe next to BlooperPlayer.exe) on a
/// song file: <c>import &lt;file&gt; --out &lt;library&gt;</c>. It installs what it needs on first use
/// (a Python environment with a CUDA build of torch when there is an NVIDIA GPU, the models), so
/// the first song takes much longer. Steps are reported in plain words as the analyzer logs them.
/// </summary>
public sealed class AnalyzerRun
{
    /// <summary>Song files the analyzer reads (anything ffmpeg decodes would do; these are the usual ones).</summary>
    public static readonly string[] AudioExtensions = [".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".aif", ".aiff"];

    public static bool IsAudio(string path) => AudioExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>The analyzer next to the player, or the one the library batch uses.</summary>
    public static string? FindAnalyzer()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "Blooper.Cli.exe");
        if (File.Exists(local)) return local;
        var home = Environment.GetEnvironmentVariable("BLOOPER_HOME")
                   ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".blooper");
        var app = Path.Combine(home, "app", "Blooper.Cli.exe");
        return File.Exists(app) ? app : null;
    }

    private readonly StringBuilder _errors = new();

    /// <summary>A step in plain words ("Separating the instruments"), on the thread that reads the analyzer's output.</summary>
    public event Action<string>? Step;

    /// <summary>Analyzes <paramref name="song"/> into <paramref name="library"/> and returns the bundle to open.</summary>
    public async Task<string> RunAsync(string song, string library, CancellationToken ct)
    {
        var exe = FindAnalyzer() ?? throw new InvalidOperationException("The analyzer (Blooper.Cli.exe) is missing next to the player.");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[] { "import", song, "--out", library }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the analyzer.");
        string? bundle = null;
        var output = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("BUNDLE: ", StringComparison.Ordinal)) bundle = line[8..].Trim();
                else if (Describe(line) is { } step) Step?.Invoke(step);
                if (line.Contains("[error]", StringComparison.OrdinalIgnoreCase) || line.Contains("failed", StringComparison.OrdinalIgnoreCase))
                    lock (_errors) _errors.AppendLine(Clean(line));
            }
        });
        var errors = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
                lock (_errors) _errors.AppendLine(Clean(line));
        });
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        await Task.WhenAll(output, errors);
        if (process.ExitCode != 0 || bundle is null || !File.Exists(bundle))
        {
            string detail;
            lock (_errors) detail = string.Join(Environment.NewLine, _errors.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(4));
            throw new InvalidOperationException($"The analysis failed (exit code {process.ExitCode}).{(detail.Length > 0 ? Environment.NewLine + detail : "")}");
        }
        return bundle;
    }

    private static string Clean(string line) => line.Replace("[info]", "").Replace("[warn]", "").Replace("[error]", "").Trim();

    /// <summary>The analyzer's log line as a step for a player, or null for detail.</summary>
    internal static string? Describe(string line)
    {
        var text = Clean(line);
        bool Has(string s) => text.Contains(s, StringComparison.OrdinalIgnoreCase);
        const string setup = "Installing the analysis tools (first time only: several GB, this can take a while)";
        // Blooper's own downloads report progress: "ffmpeg: 40%"
        if (System.Text.RegularExpressions.Regex.Match(text, @"^(?<what>[^:]{1,60}): (?<pct>\d{1,3})%$") is { Success: true } m)
            return $"{setup}: {m.Groups["what"].Value} {m.Groups["pct"].Value}%";
        if (text.StartsWith("Installing Python ")) return $"{setup}: Python";
        if (text.StartsWith("Installing CUDA build of torch")) return $"{setup}: the GPU build of PyTorch";
        if (Has("Installing") || Has("Python environment") || Has("Fetching") || Has("Downloading")) return setup;
        if (text.StartsWith("Checking required tools")) return "Checking the analysis tools";
        if (text.StartsWith("Decoding")) return "Decoding the song";
        if (text.StartsWith("Tracking beats")) return "Finding the beats and bars";
        if (text.StartsWith("Separating stems")) return "Separating the instruments (the longest step)";
        if (text.StartsWith("Extracting beat-synchronous")) return "Listening for the key and the chords";
        if (text.StartsWith("chords refined")) return "Checking the chords";
        if (text.StartsWith("segmented into")) return "Finding the sections";
        if (text.StartsWith("Recognizing lyrics")) return "Recognizing the lyrics";
        if (text.StartsWith("Detecting the melody")) return "Detecting the melody";
        if (text.StartsWith("exported")) return "Writing the stems";
        if (text.StartsWith("rendering") || text.StartsWith("matching")) return "Finding matching sounds";
        if (text.StartsWith("packed")) return "Packing the song";
        return null;
    }
}
