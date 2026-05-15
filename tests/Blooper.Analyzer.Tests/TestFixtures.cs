namespace Blooper.Analyzer.Tests;

internal static class TestFixtures
{
    public static string BeckstromDrumLoop => Path.Combine(FixturesRoot.Value, "beckstrom_127bpm_drum_loop.mp3");
    public static double BeckstromDrumLoopBpm => 127.0;

    private static readonly Lazy<string> FixturesRoot = new(LocateFixturesRoot);

    private static string LocateFixturesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            $"Could not locate tests/fixtures starting from {AppContext.BaseDirectory}.");
    }
}
