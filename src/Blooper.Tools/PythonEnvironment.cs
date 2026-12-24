using System.Security.Cryptography;

namespace Blooper.Tools;

/// <summary>
/// Blooper's private Python environment. All Python tools (torch, beat_this,
/// audio-separator, librosa) live in a dedicated venv so a CUDA build of torch never
/// collides with whatever is installed in the user's global Python.
/// </summary>
/// <remarks>
/// The venv lives under %USERPROFILE%\.blooper rather than %LOCALAPPDATA%: the
/// Microsoft Store Python silently redirects writes under AppData into its own
/// package sandbox, so a venv created there ends up somewhere else.
/// </remarks>
public static class PythonEnvironment
{
    /// <summary>%USERPROFILE%\.blooper, or the BLOOPER_HOME environment variable if set.</summary>
    public static string Root { get; } =
        Environment.GetEnvironmentVariable("BLOOPER_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".blooper");

    public static string VenvDir => Path.Combine(Root, "pyenv");

    /// <summary>Where separation model checkpoints are downloaded and cached.</summary>
    public static string ModelDir => Path.Combine(Root, "models");

    public static string PythonExe => OperatingSystem.IsWindows()
        ? Path.Combine(VenvDir, "Scripts", "python.exe")
        : Path.Combine(VenvDir, "bin", "python");

    /// <summary>
    /// Path of an analyzer script (scripts/*.py): next to the program, or, when the program is a single exe,
    /// unpacked from it into <see cref="Root"/>.
    /// </summary>
    public static string ScriptPath(string scriptName)
    {
        var shipped = Path.Combine(AppContext.BaseDirectory, "scripts", scriptName);
        return File.Exists(shipped) ? shipped : UnpackScript(scriptName, Path.Combine(Root, "scripts"));
    }

    /// <summary>
    /// Writes an embedded script into <paramref name="folder"/>, in a subfolder named by its content: versions
    /// running side by side each keep their own.
    /// </summary>
    internal static string UnpackScript(string scriptName, string folder)
    {
        using var resource = typeof(PythonEnvironment).Assembly.GetManifestResourceStream($"scripts/{scriptName}")
            ?? throw new InvalidOperationException($"Script not found: {scriptName}");
        using var content = new MemoryStream();
        resource.CopyTo(content);
        var bytes = content.ToArray();
        var path = Path.Combine(folder, Convert.ToHexString(SHA256.HashData(bytes))[..12], scriptName);
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var partial = $"{path}.{Guid.NewGuid():N}.partial";
        File.WriteAllBytes(partial, bytes);
        File.Move(partial, path, overwrite: true);
        return path;
    }

    public static async Task<ProcessResult> RunScriptAsync(
        string scriptName,
        IEnumerable<string> args,
        IConsoleLogger? log = null,
        bool streamOutput = false,
        CancellationToken ct = default)
    {
        var script = ScriptPath(scriptName);
        if (!File.Exists(script))
            throw new InvalidOperationException($"Script not found: {script}");
        if (!File.Exists(PythonExe))
            throw new InvalidOperationException(
                $"Blooper's Python environment is missing ({PythonExe}). Run `blooper bootstrap`.");

        EnvironmentRefresh.RefreshPath();
        var result = await ProcessRunner.RunAsync(PythonExe, [script, .. args], log, streamOutput, ct);
        if (!result.Succeeded)
            throw new InvalidOperationException(
                $"{scriptName} failed (exit {result.ExitCode}):{Environment.NewLine}{result.Stderr}");
        return result;
    }
}
