using System.ComponentModel;

namespace Blooper.Tools;

public sealed class ToolBootstrap
{
    private readonly IConsoleLogger _log;

    public ToolBootstrap(IConsoleLogger log)
    {
        _log = log;
    }

    public async Task<IReadOnlyList<ToolReport>> EnsureAllAsync(CancellationToken ct = default)
    {
        var ffmpeg = await EnsureFfmpegAsync(ct);
        var python = await EnsurePythonAsync(ct);
        var demucs = python.Ok
            ? await EnsureDemucsAsync(ct)
            : new ToolReport("demucs", ToolState.Missing, null, "demucs requires Python; install Python first.");
        var librosa = python.Ok
            ? await EnsureLibrosaAsync(ct)
            : new ToolReport("librosa", ToolState.Missing, null, "librosa requires Python; install Python first.");
        return [ffmpeg, python, demucs, librosa];
    }

    public async Task<ToolReport> EnsureFfmpegAsync(CancellationToken ct = default)
    {
        EnvironmentRefresh.RefreshPath();
        var version = await ProbeFfmpegAsync(ct);
        if (version is not null)
            return new ToolReport("ffmpeg", ToolState.AlreadyInstalled, version, "ffmpeg is on PATH.");

        _log.Info("ffmpeg not found. Installing via winget…");
        var install = await TryRunAsync(
            "winget",
            ["install", "--id=Gyan.FFmpeg", "-e",
             "--silent", "--accept-source-agreements", "--accept-package-agreements"],
            streamOutput: true,
            ct,
            _log);

        if (install is null)
            return new ToolReport("ffmpeg", ToolState.Missing, null,
                "winget not available. Install ffmpeg manually and ensure it is on PATH.");

        EnvironmentRefresh.RefreshPath();
        version = await ProbeFfmpegAsync(ct);
        if (version is not null)
            return new ToolReport("ffmpeg", ToolState.Installed, version, "ffmpeg installed and on PATH.");

        return new ToolReport("ffmpeg", ToolState.Missing, null,
            $"winget install completed (exit {install.ExitCode}) but ffmpeg is not callable. Restart your terminal and re-run.");
    }

    public async Task<ToolReport> EnsurePythonAsync(CancellationToken ct = default)
    {
        var version = await ProbePythonAsync(ct);
        if (version is not null)
            return new ToolReport("python", ToolState.AlreadyInstalled, version, "python is on PATH.");

        return new ToolReport("python", ToolState.Missing, null,
            "Python not found. Install Python 3.10+ (e.g. `winget install --id=Python.Python.3.13`) and re-run.");
    }

    public async Task<ToolReport> EnsureLibrosaAsync(CancellationToken ct = default)
    {
        var version = await ProbeLibrosaAsync(ct);
        if (version is not null)
            return new ToolReport("librosa", ToolState.AlreadyInstalled, version, "librosa is installed.");

        _log.Info("librosa not found. Installing via pip…");
        var install = await TryRunAsync(
            "python",
            ["-m", "pip", "install", "--user", "librosa", "soundfile"],
            streamOutput: true,
            ct,
            _log);

        if (install is null)
            return new ToolReport("librosa", ToolState.Missing, null,
                "Could not invoke `python -m pip`. Ensure Python is on PATH.");

        if (!install.Succeeded)
            return new ToolReport("librosa", ToolState.Missing, null,
                $"pip install librosa failed (exit {install.ExitCode}). See output above.");

        version = await ProbeLibrosaAsync(ct);
        return version is not null
            ? new ToolReport("librosa", ToolState.Installed, version, "librosa installed.")
            : new ToolReport("librosa", ToolState.Missing, null,
                "pip reported success but `import librosa` failed. Check pip output.");
    }

    public async Task<ToolReport> EnsureDemucsAsync(CancellationToken ct = default)
    {
        var version = await ProbeDemucsAsync(ct);
        if (version is not null)
            return new ToolReport("demucs", ToolState.AlreadyInstalled, version, "demucs is installed.");

        _log.Info("demucs not found. Installing via pip (this can take a few minutes)…");
        var install = await TryRunAsync(
            "python",
            ["-m", "pip", "install", "--user", "demucs"],
            streamOutput: true,
            ct,
            _log);

        if (install is null)
            return new ToolReport("demucs", ToolState.Missing, null,
                "Could not invoke `python -m pip`. Ensure Python is on PATH.");

        if (!install.Succeeded)
            return new ToolReport("demucs", ToolState.Missing, null,
                $"pip install demucs failed (exit {install.ExitCode}). See output above.");

        version = await ProbeDemucsAsync(ct);
        return version is not null
            ? new ToolReport("demucs", ToolState.Installed, version, "demucs installed.")
            : new ToolReport("demucs", ToolState.Missing, null,
                "pip reported success but `import demucs` failed. Check pip output.");
    }

    private static async Task<string?> ProbeFfmpegAsync(CancellationToken ct)
    {
        var r = await TryRunAsync("ffmpeg", ["-version"], streamOutput: false, ct);
        if (r is null || !r.Succeeded) return null;
        var firstLine = r.Stdout.Split('\n').FirstOrDefault()?.Trim() ?? "";
        return firstLine.StartsWith("ffmpeg version", StringComparison.OrdinalIgnoreCase) ? firstLine : null;
    }

    private static async Task<string?> ProbePythonAsync(CancellationToken ct)
    {
        var r = await TryRunAsync("python", ["--version"], streamOutput: false, ct);
        if (r is null || !r.Succeeded) return null;
        var combined = (r.Stdout + r.Stderr).Trim();
        return combined.StartsWith("Python ", StringComparison.OrdinalIgnoreCase) ? combined : null;
    }

    private static async Task<string?> ProbeLibrosaAsync(CancellationToken ct)
    {
        var r = await TryRunAsync(
            "python",
            ["-c", "import librosa, soundfile; print(librosa.__version__)"],
            streamOutput: false,
            ct);
        if (r is null || !r.Succeeded) return null;
        var v = r.Stdout.Trim();
        return string.IsNullOrEmpty(v) ? null : $"librosa {v}";
    }

    private static async Task<string?> ProbeDemucsAsync(CancellationToken ct)
    {
        var r = await TryRunAsync(
            "python",
            ["-c", "import demucs; print(getattr(demucs, '__version__', 'unknown'))"],
            streamOutput: false,
            ct);
        if (r is null || !r.Succeeded) return null;
        var v = r.Stdout.Trim();
        return string.IsNullOrEmpty(v) ? null : $"demucs {v}";
    }

    private static async Task<ProcessResult?> TryRunAsync(
        string fileName,
        IEnumerable<string> args,
        bool streamOutput,
        CancellationToken ct,
        IConsoleLogger? log = null)
    {
        try
        {
            return await ProcessRunner.RunAsync(fileName, args, log, streamOutput, ct);
        }
        catch (Win32Exception)
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
}
