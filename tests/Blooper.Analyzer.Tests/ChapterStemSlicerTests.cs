using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

[Trait("Category", "Slow")]
public class ChapterStemSlicerTests : IDisposable
{
    private readonly string _workDir;

    public ChapterStemSlicerTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task SlicesFullSongStemsPerChapter()
    {
        var log = new TestLogger();
        var decoded = await new Decoder(log).DecodeAsync(TestFixtures.BeckstromDrumLoop, _workDir);
        var stems = await new StemSeparator(log).SeparateAsync(decoded.Decoded, Path.Combine(_workDir, "stems-full"));

        var half = TimeSpan.FromSeconds(Math.Round(decoded.Decoded.Duration.TotalSeconds / 2, 3));
        var chapters = new[]
        {
            new Chapter(0, TimeSpan.Zero, half, 127, [new Measure(0, TimeSpan.Zero, half, 127)], []),
            new Chapter(1, half, decoded.Decoded.Duration, 127, [new Measure(1, half, decoded.Decoded.Duration, 127)], []),
        };

        var slicer = new ChapterStemSlicer(log);
        var result = await slicer.SliceAsync(decoded.Decoded, stems, chapters, _workDir);

        Assert.Equal(2, result.Count);
        foreach (var ch in result)
        {
            // Every stem is either a track or listed as silent (a drum loop has no singing).
            var stemTracks = ch.Tracks.Where(t => t.LevelDb is not null).Select(t => t.Stem).ToList();
            Assert.Equal(stems.Stems.Keys.Order(), stemTracks.Concat(ch.SilentStems).Order());
            Assert.Contains("drums", stemTracks);
            Assert.Contains(stemTracks, s => s.StartsWith("drums_"));
            Assert.All(ch.Tracks.Where(t => t.LevelDb is not null), t => Assert.InRange(t.LevelDb!.Value, -40, 12));
            if (stemTracks.Contains("other"))
                Assert.Equal(
                    ["other_harmonic", "other_percussive", "other_background", "other_foreground"],
                    ch.Tracks.Where(t => t.LevelDb is null).Select(t => t.Stem));
            foreach (var t in ch.Tracks)
            {
                Assert.True(File.Exists(t.Wave.Path), $"Missing: {t.Wave.Path}");
                Assert.Equal((ch.End - ch.Start).TotalSeconds, t.Wave.Duration.TotalSeconds, 1);
            }
        }
        Assert.True(File.Exists(Path.Combine(_workDir, "chapters", "1", "chapter.wav")));

        // Second run reuses the slices.
        var mtime = File.GetLastWriteTimeUtc(Path.Combine(_workDir, "chapters", "0", "stems", "drums.wav"));
        await slicer.SliceAsync(decoded.Decoded, stems, chapters, _workDir);
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(Path.Combine(_workDir, "chapters", "0", "stems", "drums.wav")));
    }
}
