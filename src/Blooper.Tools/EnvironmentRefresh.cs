using System.Runtime.Versioning;

namespace Blooper.Tools;

public static class EnvironmentRefresh
{
    public static void RefreshPath()
    {
        if (!OperatingSystem.IsWindows()) return;
        var machine = ReadPath(EnvironmentVariableTarget.Machine);
        var user = ReadPath(EnvironmentVariableTarget.User);
        var combined = string.Join(';', new[] { machine, user }.Where(s => !string.IsNullOrEmpty(s)));
        Environment.SetEnvironmentVariable("PATH", combined, EnvironmentVariableTarget.Process);
        AddBlooperTools();
    }

    /// <summary>Puts the tools Blooper downloaded itself (ffmpeg) first on this process's PATH, when there.</summary>
    public static void AddBlooperTools()
    {
        var bin = Downloads.FfmpegBinDir;
        if (!Directory.Exists(bin)) return;
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (path.Split(';').Any(p => p.Equals(bin, StringComparison.OrdinalIgnoreCase))) return;
        Environment.SetEnvironmentVariable("PATH", bin + ";" + path, EnvironmentVariableTarget.Process);
    }

    [SupportedOSPlatform("windows")]
    private static string ReadPath(EnvironmentVariableTarget target)
        => Environment.GetEnvironmentVariable("PATH", target) ?? string.Empty;
}
