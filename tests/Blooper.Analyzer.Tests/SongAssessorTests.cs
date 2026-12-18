using Blooper.Analyzer.Pipeline;
using Blooper.Core;
using static Blooper.Analyzer.Tests.SyntheticFeatures;

namespace Blooper.Analyzer.Tests;

public class SongAssessorTests
{
    private static ScaleCandidate Key(string tonic, string mode, double fit = 0.8) => new(new Scale(tonic, mode), fit);

    private static ChordAnalysis Chords(params string[] perBeat)
        => new([], perBeat, perBeat.Select(l => l == ChordDetector.NoChord ? double.NaN : 0.9).ToArray());

    private static MeasureGrid Grid(double bars = 1.0, bool assumed = false, double? beat = 0.99, double? down = 0.98)
        => new(120, 4, [], [])
        {
            BeatConfidence = beat,
            DownbeatConfidence = down,
            BarConsistency = bars,
            AssumedFourFour = assumed,
        };

    [Fact]
    public void RampIsClampedAndLinear()
    {
        Assert.Equal(0.0, SongAssessor.Ramp(-5, 0, 10));
        Assert.Equal(0.5, SongAssessor.Ramp(5, 0, 10));
        Assert.Equal(1.0, SongAssessor.Ramp(50, 0, 10));
    }

    [Fact]
    public void DiatonicChordsOfCMajorAndAMinor()
    {
        Assert.Equal(new HashSet<string> { "C", "Dm", "Em", "F", "G", "Am" }, SongAssessor.DiatonicChords(new Scale("C", "major")));
        Assert.Equal(new HashSet<string> { "Am", "C", "Dm", "Em", "E", "F", "G" }, SongAssessor.DiatonicChords(new Scale("A", "minor")));
    }

    [Fact]
    public void ThreeChordSongIsHarmonicallySimple()
    {
        // C F G C, one chord per bar, all in the key.
        var labels = new[] { "C", "F", "G", "C" }.SelectMany(c => Enumerable.Repeat(c, 4)).ToArray();
        var features = FromChroma(Enumerable.Repeat(Triad(0), labels.Length).ToList());

        var c = SongAssessor.AssessSection(features, Chords(labels), Key("C", "major"),
            Enumerable.Range(0, labels.Length).ToList(), beatsPerMeasure: 4, bpm: 100);

        Assert.Equal(3, c.Metrics["distinct_chords"]);
        Assert.Equal(0.75, c.Metrics["chord_changes_per_bar"], 6); // 3 changes over 4 bars
        Assert.Equal(0.0, c.Metrics["non_diatonic_share"]);
        Assert.True(c.Harmonic < 0.2, $"harmonic {c.Harmonic}");
    }

    [Fact]
    public void ManyChromaticChordsAreHarmonicallyComplex()
    {
        // A new chord on every beat, cycling through all 12 major chords: mostly outside C major.
        var labels = Enumerable.Range(0, 24).Select(i => ScaleDetector.TonicNames[i % 12]).ToArray();
        var features = FromChroma(Enumerable.Repeat(Triad(0), labels.Length).ToList());

        var c = SongAssessor.AssessSection(features, Chords(labels), Key("C", "major"),
            Enumerable.Range(0, labels.Length).ToList(), 4, 100);

        Assert.True(c.Harmonic > 0.8, $"harmonic {c.Harmonic}");
    }

    [Fact]
    public void SyncopatedBusyRhythmIsMoreComplexThanQuarterNotes()
    {
        var beats = Enumerable.Range(0, 16).ToList();
        BeatFeatures WithOnsets(double[] pattern)
            => FromChroma(Enumerable.Repeat(Triad(0), 16).ToList()) with
            {
                Onsets16 = new Dictionary<string, double[][]> { ["drums"] = Enumerable.Repeat(pattern, 16).ToArray() },
            };

        var simple = SongAssessor.AssessSection(WithOnsets([1, 0, 0, 0]), Chords(Enumerable.Repeat("C", 16).ToArray()),
            Key("C", "major"), beats, 4, 100);
        var busy = SongAssessor.AssessSection(WithOnsets([1, 1, 0, 1]), Chords(Enumerable.Repeat("C", 16).ToArray()),
            Key("C", "major"), beats, 4, 100);

        Assert.Equal(0.25, simple.Metrics["drums_onset_density"]);
        Assert.Equal(0.0, simple.Metrics["drums_sixteenth_offbeat_share"]);
        Assert.True(busy.Rhythmic > simple.Rhythmic + 0.3, $"{busy.Rhythmic} vs {simple.Rhythmic}");
    }

    [Fact]
    public void BeatConfidenceIsBoundedByBarRegularityAndAssumedMeter()
    {
        Assert.Equal(0.985, SongAssessor.BeatConfidence(Grid()).Score, 6);
        Assert.Equal(0.7, SongAssessor.BeatConfidence(Grid(bars: 0.7)).Score, 6);
        var assumed = SongAssessor.BeatConfidence(Grid(assumed: true));
        Assert.Equal(0.5, assumed.Score);
        Assert.Contains("4/4 was assumed", assumed.Basis);
    }

    [Fact]
    public void StemConfidenceNeedsTheMeasurement()
    {
        var stems = new StemSet("m", new Dictionary<string, WaveFile>(), false);
        Assert.Null(SongAssessor.StemConfidence(stems));
        Assert.Equal(0.8, SongAssessor.StemConfidence(stems with { UnassignedRatio = 0.01 })!.Score, 6);
    }

    [Fact]
    public void AmbiguousKeyHasLowConfidence()
    {
        var clear = SongAssessor.KeyConfidence([Key("G", "major", 0.8), Key("E", "minor", 0.5)]);
        var ambiguous = SongAssessor.KeyConfidence([Key("C", "major", 0.5), Key("C", "minor", 0.48)]);

        Assert.Equal(1.0, clear.Score, 6);
        Assert.True(ambiguous.Score < 0.1, $"{ambiguous.Score}");
    }

    [Fact]
    public void ChapterConfidenceUsesBoundariesAndLabelClearance()
    {
        var distances = new double[3, 3];
        distances[1, 0] = distances[0, 1] = 0.9;  // clearly different
        distances[2, 0] = distances[0, 2] = 0.05; // clearly the same
        distances[2, 1] = distances[1, 2] = 0.9;
        var d = new SegmentationDiagnostics([1.0, 1.0], 0.5, distances, 0.35);

        var score = SongAssessor.ChapterConfidence(d)!;

        Assert.Equal(1.0, score.Score, 6);
        Assert.Null(SongAssessor.ChapterConfidence(new SegmentationDiagnostics([], 0.5, new double[1, 1], 0.35)));
    }

    [Fact]
    public void LyricsConfidenceDependsOnOrigin()
    {
        var word = new LyricWord("hey", TimeSpan.Zero, TimeSpan.FromSeconds(0.5)) { Probability = 0.6 };
        var line = new LyricLine("hey", TimeSpan.Zero, TimeSpan.FromSeconds(0.5)) { Words = [word] };
        var untimed = new LyricLine("there", null, null);

        Assert.Equal(1.0, SongAssessor.LyricsConfidence(new Lyrics("a.lrc", [line])).Score);
        Assert.Equal(0.6, SongAssessor.LyricsConfidence(
            new Lyrics("v.wav", [line]) { Origin = LyricsOrigin.Transcribed }).Score, 6);
        Assert.Equal(0.4, SongAssessor.LyricsConfidence(
            new Lyrics("a.txt", [line, untimed]) { Origin = LyricsOrigin.FileAligned, MatchedFraction = 0.8 }).Score, 6);
    }

    [Fact]
    public void ReplacingLyricsUpdatesOnlyTheLyricsParts()
    {
        var complexity = new Complexity(0.5, 0.4, 0.6, 0.5, null);
        var confidence = new Confidence(0.9, new Dictionary<string, ConfidenceScore> { ["beats"] = new(0.9, "b") });
        var words = Enumerable.Range(0, 10)
            .Select(i => new LyricWord($"w{i}", TimeSpan.FromSeconds(i * 0.2), TimeSpan.FromSeconds(i * 0.2 + 0.2))).ToList();
        // 10 words in 3 s = 200 words per minute -> lyrical 1.0
        var lyrics = new Lyrics("v.wav", [new LyricLine("x", TimeSpan.Zero, TimeSpan.FromSeconds(3)) { Words = words }])
        {
            Origin = LyricsOrigin.Transcribed,
        };

        var c = SongAssessor.WithLyrics(complexity, lyrics);
        var f = SongAssessor.WithLyrics(confidence, null);

        Assert.Equal(1.0, c.Lyrical!.Value, 6);
        Assert.Equal((0.4 + 0.6 + 0.5 + 1.0) / 4, c.Overall, 6);
        Assert.Equal(0.4, c.Harmonic);
        Assert.False(f.Components.ContainsKey("lyrics"));
        Assert.Equal("beats", f.Weakest);
    }
}
