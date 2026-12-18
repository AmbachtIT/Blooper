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
            new WaveFile("chapters/0/stems/drums.wav", 44100, 2, TimeSpan.FromSeconds(90)));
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
        Assert.Equal("chapters/0/stems/drums.wav", ch.Tracks[0].Wave.Path);
    }

    [Fact]
    public async Task RoundTripPreservesLyrics()
    {
        var manifestPath = Path.Combine(_workDir, "manifest.json");
        var line = new LyricLine("First line", TimeSpan.FromSeconds(12.5), TimeSpan.FromSeconds(15))
        {
            Words = [new LyricWord("First", TimeSpan.FromSeconds(12.5), TimeSpan.FromSeconds(13)),
                     new LyricWord("line", TimeSpan.FromSeconds(13), null)],
        };
        var untimed = new LyricLine("No timing", null, null);
        var lyrics = new Lyrics("song.lrc", [line, untimed])
        {
            Tags = new Dictionary<string, string> { ["ar"] = "Test Artist" },
        };
        var sample = BuildSample();
        var original = sample with
        {
            Lyrics = lyrics,
            Chapters = [sample.Chapters[0] with { Lyrics = [line] }],
        };

        await new ManifestWriter(new TestLogger()).WriteAsync(original, manifestPath);
        var loaded = await ManifestWriter.ReadAsync(manifestPath);

        Assert.NotNull(loaded.Lyrics);
        Assert.Equal("Test Artist", loaded.Lyrics.Tags["ar"]);
        Assert.Equal(2, loaded.Lyrics.Lines.Count);
        Assert.Equal(TimeSpan.FromSeconds(12.5), loaded.Lyrics.Lines[0].Start);
        Assert.Null(loaded.Lyrics.Lines[1].Start);
        Assert.Equal(2, loaded.Lyrics.Lines[0].Words.Count);
        Assert.Null(loaded.Lyrics.Lines[0].Words[1].End);
        Assert.Equal("First line", loaded.Chapters[0].Lyrics.Single().Text);
    }

    [Fact]
    public async Task ManifestWithoutLyricsReadsAsNull()
    {
        var manifestPath = Path.Combine(_workDir, "manifest.json");
        await new ManifestWriter(new TestLogger()).WriteAsync(BuildSample(), manifestPath);

        var loaded = await ManifestWriter.ReadAsync(manifestPath);

        Assert.Null(loaded.Lyrics);
        Assert.Empty(loaded.Chapters[0].Lyrics);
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
