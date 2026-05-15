using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

[Trait("Category", "Slow")]
public class PerChapterSeparatorTests : IDisposable
{
    private readonly string _workDir;

    public PerChapterSeparatorTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task SeparatesEachChapterAndPopulatesTracks()
    {
        var log = new TestLogger();
        var decoded = await new Decoder(log).DecodeAsync(TestFixtures.BeckstromDrumLoop, _workDir);

        // One chapter covering the whole song (skip pipeline stages 3-4 in this test).
        var measure = new Measure(0, TimeSpan.Zero, decoded.Decoded.Duration, 120.0);
        var chapter = new Chapter(
            Index: 0,
            Start: TimeSpan.Zero,
            End: decoded.Decoded.Duration,
            Bpm: 120.0,
            Measures: [measure],
            Tracks: []);

        var separator = new PerChapterSeparator(log);
        var result = await separator.SeparateAsync(decoded.Decoded, [chapter], _workDir);

        Assert.Single(result);
        var withTracks = result[0];
        Assert.Equal(4, withTracks.Tracks.Count);
        Assert.Contains(withTracks.Tracks, t => t.Stem == "drums");
        Assert.Contains(withTracks.Tracks, t => t.Stem == "bass");
        Assert.Contains(withTracks.Tracks, t => t.Stem == "vocals");
        Assert.Contains(withTracks.Tracks, t => t.Stem == "other");
        foreach (var t in withTracks.Tracks)
            Assert.True(File.Exists(t.Wave.Path), $"Stem file missing: {t.Wave.Path}");

        // Slice and stems both written under chapters/0.
        Assert.True(File.Exists(Path.Combine(_workDir, "chapters", "0", "chapter.wav")));
    }

    [Fact]
    public async Task SliceIsReusedOnSecondCall()
    {
        var log = new TestLogger();
        var decoded = await new Decoder(log).DecodeAsync(TestFixtures.BeckstromDrumLoop, _workDir);
        var chapter = new Chapter(0, TimeSpan.Zero, decoded.Decoded.Duration, 120.0,
            [new Measure(0, TimeSpan.Zero, decoded.Decoded.Duration, 120.0)], []);

        var separator = new PerChapterSeparator(log);
        await separator.SeparateAsync(decoded.Decoded, [chapter], _workDir);
        var sliceMtime = File.GetLastWriteTimeUtc(Path.Combine(_workDir, "chapters", "0", "chapter.wav"));

        await separator.SeparateAsync(decoded.Decoded, [chapter], _workDir);
        var sliceMtimeAfter = File.GetLastWriteTimeUtc(Path.Combine(_workDir, "chapters", "0", "chapter.wav"));

        Assert.Equal(sliceMtime, sliceMtimeAfter);
    }
}
