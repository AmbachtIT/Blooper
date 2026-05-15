using Blooper.Analyzer.Pipeline;

namespace Blooper.Analyzer.Tests;

public class DecoderTests : IDisposable
{
    private readonly string _workDir;

    public DecoderTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task DecodesFixtureToCanonicalWav()
    {
        var decoder = new Decoder(new TestLogger());

        var result = await decoder.DecodeAsync(TestFixtures.BeckstromDrumLoop, _workDir);

        Assert.False(result.FromCache);
        Assert.True(File.Exists(result.Decoded.Path));
        Assert.Equal(Decoder.CanonicalSampleRate, result.Decoded.SampleRate);
        Assert.Equal(Decoder.CanonicalChannels, result.Decoded.ChannelCount);
        Assert.InRange(result.Decoded.Duration.TotalSeconds, 14.0, 16.0);
        Assert.Equal(TestFixtures.BeckstromDrumLoop, result.Source.SourcePath);
    }

    [Fact]
    public async Task UsesCacheOnSecondCall()
    {
        var decoder = new Decoder(new TestLogger());

        var first = await decoder.DecodeAsync(TestFixtures.BeckstromDrumLoop, _workDir);
        var second = await decoder.DecodeAsync(TestFixtures.BeckstromDrumLoop, _workDir);

        Assert.False(first.FromCache);
        Assert.True(second.FromCache);
        Assert.Equal(first.Decoded.Path, second.Decoded.Path);
    }

    [Fact]
    public async Task ThrowsWhenSourceMissing()
    {
        var decoder = new Decoder(new TestLogger());
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => decoder.DecodeAsync(Path.Combine(_workDir, "does-not-exist.mp3"), _workDir));
    }
}
