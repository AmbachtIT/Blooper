using Blooper.Analyzer.Pipeline;
using Blooper.Analyzer.Sounds;

namespace Blooper.Analyzer.Tests;

public class SoundMatcherTests
{
    // 50 ms windows: 20 per second
    private static List<double> Level(int seconds, double db) => Enumerable.Repeat(db, seconds * 20).ToList();

    [Fact]
    public void TakesTheLoudestTenSecondsOfASection()
    {
        // 30 s section: quiet, then loud from 18 s to 28 s, then quiet
        var windows = Level(18, -50).Concat(Level(10, -10)).Concat(Level(2, -50)).ToList();
        var (start, end) = SoundMatcher.LoudestWindow(windows, 0, 30)!.Value;
        Assert.Equal(18, start, 1);
        Assert.Equal(28, end, 1);
    }

    [Fact]
    public void TakesAllOfAShortSection()
    {
        var (start, end) = SoundMatcher.LoudestWindow(Level(60, -20), 12, 17)!.Value;
        Assert.Equal(12, start, 1);
        Assert.Equal(17, end, 1);
    }

    [Fact]
    public void SkipsTooShortOrSilentSections()
    {
        Assert.Null(SoundMatcher.LoudestWindow(Level(60, -20), 10, 12));   // under 3 s
        Assert.Null(SoundMatcher.LoudestWindow(Level(60, -90), 0, 30));    // nothing there
    }

    [Theory]
    [InlineData("Grand Piano", 0, 0, false, false, false)]
    [InlineData("Finger Bass", 0, 33, true, false, false)]
    [InlineData("Seashore", 0, 122, false, true, false)]
    [InlineData("Standard Kit", 128, 0, false, false, true)]
    [InlineData("Jazz Kit", 0, 32, true, false, true)]       // a kit outside bank 128
    public void ClassifiesPresets(string name, int bank, int program, bool bass, bool effect, bool kit)
    {
        var preset = new FontPreset(name, bank, program);
        Assert.Equal(kit, preset.IsDrumKit);
        if (!kit)
        {
            Assert.Equal(bass, preset.IsBass);
            Assert.Equal(effect, preset.IsSoundEffect);
        }
    }

    [Fact]
    public void ScoresBelowTheFloorAreNotSuggestions() => Assert.InRange(SoundMatcher.MinScore, 0.3, 0.6);

    [Fact]
    public void MatchesEverythingButVocalsAndDrums()
    {
        Assert.True(SoundMatcher.Matches("other"));
        Assert.True(SoundMatcher.Matches("bass"));
        Assert.False(SoundMatcher.Matches("vocals"));
        Assert.False(SoundMatcher.Matches("drums_kick"));
    }

    [Fact]
    public void WindowsAreFiftyMilliseconds() => Assert.Equal(0.05, WavLevel.WindowSeconds);
}
