using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class BassAwareChordTests
{
    // C, E, G and A equally loud: as close to C major as to A minor. The bass decides.
    private static BeatFeatures Ambiguous(int bassPitchClass, bool withBass = true)
    {
        const int n = 8;
        var chroma = new double[12];
        foreach (var pc in new[] { 0, 4, 7, 9 }) chroma[pc] = 1;
        var bass = new double[12];
        bass[bassPitchClass] = 1;
        return new BeatFeatures(
            Enumerable.Range(0, n).Select(i => i * 0.5).ToList(),
            Enumerable.Repeat(chroma, n).ToList(),
            Enumerable.Repeat(new double[13], n).ToList(),
            new Dictionary<string, double[]> { ["other"] = Enumerable.Repeat(-10.0, n).ToArray() },
            0)
        {
            ChordChroma = Enumerable.Repeat(chroma, n).ToList(),
            BassChroma = withBass ? Enumerable.Repeat(bass, n).ToList() : [],
        };
    }

    [Theory]
    [InlineData(9, "Am")]
    [InlineData(0, "C")]
    public void BassPlayingTheRootDecidesBetweenRelatedChords(int bass, string expected)
        => Assert.Equal(expected, Assert.Single(ChordDetector.Detect(Ambiguous(bass))).Label);

    [Fact]
    public void BeatFitIsTheTemplateMatchWithoutTheBassBonus()
    {
        var fit = ChordDetector.Analyze(Ambiguous(9)).BeatFit;
        Assert.All(fit, f => Assert.Equal(3 / Math.Sqrt(12), f, 6));
    }
}

public class ChordExtensionTests
{
    private static readonly string[] Labels = Enumerable.Range(0, 168)
        .Select(i => $"{new[] { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" }[i / 14]}:" +
                     new[] { "min", "maj", "dim", "aug", "min6", "maj6", "min7", "minmaj7", "maj7", "7", "dim7", "hdim7", "sus2", "sus4" }[i % 14])
        .Append("X").Append("N").ToArray();

    private static double[] Probs(string label, double p)
    {
        var probs = new double[Labels.Length];
        var rest = (1 - p) / (Labels.Length - 1);
        for (var i = 0; i < probs.Length; i++) probs[i] = Labels[i] == label ? p : rest;
        return probs;
    }

    [Theory]
    [InlineData("G", "G:7", 0.9, "G7")]
    [InlineData("C", "C:maj7", 0.85, "Cmaj7")]
    [InlineData("Am", "A:min7", 0.9, "Am7")]
    [InlineData("D", "D:sus4", 0.9, "Dsus4")]
    [InlineData("Dm", "D:sus2", 0.9, "Dsus2")]
    [InlineData("A#", "A#:7", 0.9, "A#7")]
    [InlineData("G", "G:7", 0.7, null)]      // not sure enough
    [InlineData("C", "C:maj7", 0.82, null)]  // unmeasured types need 0.85
    [InlineData("Am", "A:min7", 0.82, null)]
    [InlineData("G", "D:7", 0.95, "D7")]     // BTC sure of another root: follows it
    [InlineData("F#m", "D:maj", 0.77, "D")]  // the bass note taken for the root (D/F#, Zombie)
    [InlineData("Gm", "D:maj", 0.63, "D")]
    [InlineData("Bm", "G:min", 0.65, "Gm")]
    [InlineData("F#m", "D:maj", 0.55, null)] // not confident enough to change the root
    [InlineData("Am", "A:7", 0.95, "A7")]    // BTC sure of the major family: follows it
    [InlineData("C", "C:min7", 0.95, "Cm7")]
    [InlineData("E", "E:min", 0.75, "Em")]   // major/minor from BTC (Zombie)
    [InlineData("Em", "E:maj", 0.75, "E")]
    [InlineData("E", "E:min", 0.6, null)]    // not confident enough to switch
    [InlineData("C", "C:maj", 0.95, null)]   // plain triad: nothing to add
    [InlineData("N", "C:7", 0.95, null)]
    public void ExtendsOnlyWhenSureAndCompatible(string ours, string btc, double p, string? expected)
        => Assert.Equal(expected, ChordQualityRefiner.Extend(ours, Labels, Probs(btc, p)));

    [Fact]
    public void AppliesPerSpan()
    {
        var chords = new[] { new ChordSpan(TimeSpan.Zero, TimeSpan.FromSeconds(2), "G"), new ChordSpan(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), "C") };
        var json = System.Text.Json.JsonSerializer.Serialize(new { labels = Labels, spans = new[] { Probs("G:7", 0.9), Probs("C:7", 0.5) } });
        Assert.Equal(["G7", "C"], ChordQualityRefiner.Apply(chords, json).Select(c => c.Label).ToArray());
    }
}

public class SlashChordTests
{
    private static readonly double[] Beats = [0, 1, 2, 3, 4, 5];

    // one row per beat: the given pitch class with share p, the rest spread evenly
    private static double[][] Bass(double p, params int[] notes) => notes.Select(n =>
        Enumerable.Range(0, 12).Select(k => k == n ? p : (1 - p) / 11).ToArray()).ToArray();

    private static string? Note(string label, double[][] bass, double start = 0, double end = 4)
        => ChordDetector.BassNote(new ChordSpan(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), label), Beats, bass);

    [Fact]
    public void ThirdInTheBassMakesASlashChord()
        => Assert.Equal("F#", Note("D", Bass(0.35, 6, 6, 7, 7, 4, 4)));   // Zombie: F# F# G G under D

    [Fact]
    public void FifthAndSeventhCountToo()
    {
        Assert.Equal("G", Note("C", Bass(0.4, 7, 7, 7, 7, 0, 0)));
        Assert.Equal("C", Note("D7", Bass(0.4, 0, 0, 0, 2, 0, 0)));
    }

    [Theory]
    [InlineData("D", 0.35, new[] { 2, 2, 6, 6, 0, 0 })]   // root first: plain D
    [InlineData("D", 0.35, new[] { 6, 7, 7, 7, 0, 0 })]   // F# only on one beat of four
    [InlineData("D", 0.25, new[] { 6, 6, 6, 6, 0, 0 })]   // not clearly the strongest note
    [InlineData("D", 0.35, new[] { 4, 4, 4, 4, 0, 0 })]   // E is not a chord tone of D
    [InlineData("N", 0.5, new[] { 6, 6, 6, 6, 0, 0 })]
    public void NoSlashWithoutClearEvidence(string label, double p, int[] notes)
        => Assert.Null(Note(label, Bass(p, notes)));

    [Fact]
    public void OnlyTheChordsBeatsCount()
        => Assert.Equal("B", Note("G", Bass(0.4, 2, 2, 11, 11, 11, 0), start: 2, end: 5));
}

public class UpperThirdTests
{
    private static double[] Chroma(params (int Pc, double V)[] notes)
    {
        var c = new double[12];
        foreach (var (pc, v) in notes) c[pc] = v;
        return c;
    }

    [Fact]
    public void MinorThirdInTheUpperHarmonyTurnsEMajorIntoEMinor()
    {
        // E major (state 4) over 2 beats, but the guitars play G (minor third) more than G#
        var path = new[] { 4, 4, 0 };
        var upper = new[] { Chroma((4, 1), (11, 0.8), (7, 0.5), (8, 0.3)), Chroma((4, 1), (11, 0.8), (7, 0.5), (8, 0.3)), Chroma((0, 1), (4, 1), (7, 1)) };
        ChordDetector.ThirdsFromUpper(path, upper, noChord: 24);
        Assert.Equal([16, 16, 0], path);
    }

    [Fact]
    public void CloseCallsKeepTheChord()
    {
        var path = new[] { 4, 24 };
        var upper = new[] { Chroma((4, 1), (7, 0.55), (8, 0.5)), Chroma() };
        ChordDetector.ThirdsFromUpper(path, upper, noChord: 24);
        Assert.Equal([4, 24], path);
    }
}
