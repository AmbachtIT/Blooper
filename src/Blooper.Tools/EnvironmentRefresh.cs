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
    }

    [SupportedOSPlatform("windows")]
    private static string ReadPath(EnvironmentVariableTarget target)
        => Environment.GetEnvironmentVariable("PATH", target) ?? string.Empty;
}
