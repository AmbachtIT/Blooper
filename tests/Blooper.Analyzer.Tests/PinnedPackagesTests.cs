using System.Reflection;
using Blooper.Tools;

namespace Blooper.Analyzer.Tests;

/// <summary>A new PC gets the package versions Blooper was tested with, not the newest ones.</summary>
public class PinnedPackagesTests
{
    private static readonly Dictionary<string, string> Pins = Lines("python-constraints.txt")
        .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split("==")).ToDictionary(p => p[0].ToLowerInvariant().Replace('_', '-'), p => p[1]);

    [Fact]
    public void EveryPackageBootstrapInstallsHasAFixedVersion()
    {
        var packages = (string[])typeof(ToolBootstrap).GetField("BasePackages", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        foreach (var package in packages.Where(p => p != ToolBootstrap.BeatThisPackage)
                     .Concat(["audio-separator", "torch", "torchaudio", "torchvision", "onnxruntime", "onnxruntime-gpu"]))
            Assert.True(Pins.ContainsKey(package.Replace('_', '-')), $"{package} has no version in python-constraints.txt");
    }

    [Fact]
    public void PackagesFromElsewhereArePinnedToo()
    {
        Assert.Matches("/archive/[0-9a-f]{40}\\.zip$", ToolBootstrap.BeatThisPackage);
        Assert.Contains("==", ToolBootstrap.BasicPitchPackage);
        Assert.Contains("==", ToolBootstrap.PipPackage);
    }

    private static IEnumerable<string> Lines(string resource)
    {
        using var reader = new StreamReader(typeof(ToolBootstrap).Assembly.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd().Split('\n').Select(l => l.Trim());
    }
}
