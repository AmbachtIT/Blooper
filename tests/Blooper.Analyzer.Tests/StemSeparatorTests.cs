using Blooper.Analyzer.Pipeline;

namespace Blooper.Analyzer.Tests;

[Trait("Category", "Slow")]
public class StemSeparatorTests : IDisposable
{
    private readonly string _workDir;

    public StemSeparatorTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task SeparatesFixtureIntoFourAlignedStems()
    {
        var log = new TestLogger();
        var decoder = new Decoder(log);
        var decoded = await decoder.DecodeAsync(TestFixtures.BeckstromDrumLoop, _workDir);

        var separator = new StemSeparator(log);
        var stemsDir = Path.Combine(_workDir, "stems-full");
        var stems = await separator.SeparateAsync(decoded.Decoded, stemsDir);

        Assert.False(stems.FromCache);
        Assert.Equal(StemSeparator.Describe(
            StemSeparator.DefaultVocalModel, StemSeparator.DefaultInstrumentModel, StemSeparator.DefaultDrumModel), stems.Model);
        Assert.Equal(
            ["drums_crash", "drums_hh", "drums_kick", "drums_ride", "drums_snare", "drums_toms"],
            stems.Stems.Keys.Where(StemSet.IsDrumPart).Order());
        Assert.NotNull(stems.DrumUnassignedRatio);
        Assert.Contains("drums", stems.Stems.Keys);
        Assert.Contains("bass", stems.Stems.Keys);
        Assert.Contains("vocals", stems.Stems.Keys);
        Assert.Contains("other", stems.Stems.Keys);
        Assert.True(File.Exists(stems.Drums.Path));
        Assert.InRange(stems.Drums.Duration.TotalSeconds, 14.0, 16.0);
        Assert.Equal(decoded.Decoded.Duration.TotalSeconds, stems.Drums.Duration.TotalSeconds, 2);
    }

    [Fact]
    public async Task UsesCacheOnSecondCall()
    {
        var log = new TestLogger();
        var decoder = new Decoder(log);
        var decoded = await decoder.DecodeAsync(TestFixtures.BeckstromDrumLoop, _workDir);

        var separator = new StemSeparator(log);
        var stemsDir = Path.Combine(_workDir, "stems-full");
        var first = await separator.SeparateAsync(decoded.Decoded, stemsDir);
        var second = await separator.SeparateAsync(decoded.Decoded, stemsDir);

        Assert.False(first.FromCache);
        Assert.True(second.FromCache);
        Assert.Equal(first.Stems.Count, second.Stems.Count);
    }
}
