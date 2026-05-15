namespace Blooper.Analyzer.Tests;

public class FixturePresenceTests
{
    [Fact]
    public void BeckstromDrumLoopIsPresent()
    {
        var path = TestFixtures.BeckstromDrumLoop;
        Assert.True(File.Exists(path), $"Fixture missing at {path}");

        var size = new FileInfo(path).Length;
        Assert.True(size > 100_000, $"Fixture suspiciously small: {size} bytes");
    }
}
