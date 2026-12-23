using Blooper.Analyzer.Pipeline;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class PushedChordTests
{
    private const int C = 0, G = 7;

    private static double[] Triad(int root, double weight = 1)
    {
        var chroma = new double[12];
        foreach (var iv in new[] { 0, 4, 7 }) chroma[(root + iv) % 12] = weight;
        return chroma;
    }

    // Three bars of four, C then G; the G starts at a half beat (two per beat). A pushed chord is
    // struck louder than the ringing chord before it, so it wins the whole beat.
    private static BeatFeatures Song(int changeHalfBeat, bool halves = true)
    {
        const int n = 12;
        var half = Enumerable.Range(0, 2 * n).Select(h => h < changeHalfBeat ? Triad(C) : Triad(G, 3)).ToList();
        var beats = Enumerable.Range(0, n).Select(i => half[2 * i].Zip(half[2 * i + 1], (a, b) => (a + b) / 2).ToArray()).ToList();
        return new BeatFeatures(
            Enumerable.Range(0, n).Select(i => i * 0.5).ToList(), beats, Enumerable.Repeat(new double[13], n).ToList(),
            new Dictionary<string, double[]> { ["other"] = Enumerable.Repeat(-10.0, n).ToArray() }, 0)
        {
            ChordChroma = beats,
            ChordChromaHalf = halves ? half : [],
        };
    }

    private static readonly HashSet<int> Strong = [0, 2, 4, 6, 8, 10];

    private static double ChangeBeat(BeatFeatures features, IReadOnlySet<int>? strong)
    {
        var spans = ChordDetector.Analyze(features, strongBeats: strong).Spans;
        Assert.Equal(["C", "G"], spans.Select(s => s.Label));
        return spans[1].Start.TotalSeconds / 0.5;
    }

    [Theory]
    [InlineData(15, 8)]  // on the "and" of 4: written on the next bar
    [InlineData(11, 6)]  // on the "and" of 2: on beat 3
    [InlineData(14, 7)]  // really on beat 4: stays
    [InlineData(16, 8)]  // on the bar: stays
    [InlineData(17, 8)]  // on the "and" of 1: not a push into a strong beat
    public void APushedChordStartsOnTheStrongBeatItLeadsInto(int changeHalfBeat, int expectedBeat)
        => Assert.Equal(expectedBeat, ChangeBeat(Song(changeHalfBeat), Strong));

    [Fact]
    public void WithoutHalfBeatsOrBarsNothingMoves()
    {
        Assert.Equal(7, ChangeBeat(Song(15, halves: false), Strong));
        Assert.Equal(7, ChangeBeat(Song(15), null));
    }

    [Fact]
    public void AChordOfOneBeatStays()
    {
        int[] path = [C, C, C, G, 5, 5, 5, 5];
        ChordDetector.DelayPushedChords(path, new HashSet<int> { 0, 2, 4, 6 }, 24, (_, _) => 0);
        Assert.Equal([C, C, C, G, 5, 5, 5, 5], path);
    }

    [Fact]
    public void SilenceIsNotMoved()
    {
        int[] path = [24, 24, 24, G, G, G];
        ChordDetector.DelayPushedChords(path, new HashSet<int> { 0, 2, 4 }, 24, (_, _) => 0);
        Assert.Equal([24, 24, 24, G, G, G], path);
    }

    [Fact]
    public void StrongBeatsAreTheFirstOfABarAndTheThirdOfFour()
    {
        var features = Song(16);
        static Measure Bar(int first, int count, bool pickup = false)
        {
            var beats = Enumerable.Range(first, count).Select(i => TimeSpan.FromSeconds(i * 0.5)).ToList();
            return new Measure(0, beats[0], TimeSpan.FromSeconds((first + count) * 0.5), 120) { Beats = beats, Pickup = pickup };
        }
        Assert.Equal([1, 3, 5, 8], ChordDetector.StrongBeats(features, [Bar(0, 1, pickup: true), Bar(1, 4), Bar(5, 3), Bar(8, 3)]).Order());
    }
}
