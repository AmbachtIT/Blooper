using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class ManifestWriterTests : IDisposable
{
    private readonly string _workDir;

    public ManifestWriterTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    private static AnalysisManifest BuildSample()
    {
        var song = new Song("input.mp3", TimeSpan.FromSeconds(180), 44100, 2);
        var measure = new Measure(0, TimeSpan.Zero, TimeSpan.FromSeconds(2), 120.0);
        var track = new Track("drums",
            new WaveFile("chapters/0/stems/drums.mp3", 44100, 2, TimeSpan.FromSeconds(90)));
        var chapter = new Chapter(
            Index: 0,
            Start: TimeSpan.Zero,
            End: TimeSpan.FromSeconds(90),
            Bpm: 120.0,
            Measures: [measure],
            Tracks: [track]);
        return new AnalysisManifest(
            Source: song,
            AnalyzedAt: new DateTimeOffset(2026, 5, 15, 12, 0, 0, TimeSpan.Zero),
            AnalyzerVersion: AnalysisManifest.CurrentVersion,
            Chapters: [chapter]);
    }

    [Fact]
    public async Task RoundTripPreservesFields()
    {
        var manifestPath = Path.Combine(_workDir, "manifest.json");
        var writer = new ManifestWriter(new TestLogger());

        var original = BuildSample();
        await writer.WriteAsync(original, manifestPath);
        var loaded = await ManifestWriter.ReadAsync(manifestPath);

        Assert.Equal(original.AnalyzerVersion, loaded.AnalyzerVersion);
        Assert.Equal(original.AnalyzedAt, loaded.AnalyzedAt);
        Assert.Equal(original.Source.SourcePath, loaded.Source.SourcePath);
        Assert.Equal(original.Source.Duration, loaded.Source.Duration);
        Assert.Equal(original.Source.SampleRate, loaded.Source.SampleRate);
        Assert.Equal(original.Source.ChannelCount, loaded.Source.ChannelCount);
        Assert.Single(loaded.Chapters);

        var ch = loaded.Chapters[0];
        Assert.Equal(0, ch.Index);
        Assert.Equal(TimeSpan.Zero, ch.Start);
        Assert.Equal(TimeSpan.FromSeconds(90), ch.End);
        Assert.Equal(120.0, ch.Bpm);
        Assert.Single(ch.Measures);
        Assert.Equal(120.0, ch.Measures[0].Bpm);
        Assert.Single(ch.Tracks);
        Assert.Equal("drums", ch.Tracks[0].Stem);
        Assert.Equal("chapters/0/stems/drums.mp3", ch.Tracks[0].Wave.Path);
    }

    [Fact]
    public async Task WriteCreatesParentDirectory()
    {
        var manifestPath = Path.Combine(_workDir, "nested", "deeply", "manifest.json");
        await new ManifestWriter(new TestLogger()).WriteAsync(BuildSample(), manifestPath);
        Assert.True(File.Exists(manifestPath));
    }

    [Fact]
    public void CurrentVersionIsSemverString()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", AnalysisManifest.CurrentVersion);
    }
}
