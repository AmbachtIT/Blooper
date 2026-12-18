using Blooper.Analyzer.Pipeline;
using static Blooper.Analyzer.Tests.SyntheticFeatures;

namespace Blooper.Analyzer.Tests;

public class StemOptionsTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));

    public StemOptionsTests() => Directory.CreateDirectory(_workDir);

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void AliasesResolveToModelFiles()
    {
        Assert.Equal("BS-Roformer-SW.ckpt", StemSeparator.ResolveModel("bs_roformer_sw"));
        Assert.Equal(StemSeparator.DefaultDrumModel, StemSeparator.ResolveModel("DrumSep"));
        Assert.Equal("htdemucs_6s", StemSeparator.ResolveModel("htdemucs_6s"));
        Assert.Equal("bs_roformer_ep_317 + BS-Roformer-SW + MDX23C-DrumSep-aufr33-jarredou",
            StemSeparator.Describe(StemSeparator.DefaultVocalModel, "BS-Roformer-SW.ckpt", StemSeparator.DefaultDrumModel));
    }

    [Fact]
    public void DrumPartsAreRecognized()
    {
        Assert.True(StemSet.IsDrumPart("drums_kick"));
        Assert.False(StemSet.IsDrumPart("drums"));
    }

    private string WriteWav(string name, Func<int, float> sample, int frames, bool asFloat)
    {
        var path = Path.Combine(_workDir, name);
        using var w = new BinaryWriter(File.Create(path));
        short bits = (short)(asFloat ? 32 : 16);
        const short channels = 2;
        const int rate = 44100;
        var data = frames * channels * bits / 8;
        w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)(asFloat ? 3 : 1)); w.Write(channels);
        w.Write(rate); w.Write(rate * channels * bits / 8); w.Write((short)(channels * bits / 8)); w.Write(bits);
        w.Write("LIST"u8); w.Write(4); w.Write("INFO"u8); // an extra chunk to skip
        w.Write("data"u8); w.Write(data);
        for (var i = 0; i < frames; i++)
            for (var c = 0; c < channels; c++)
            {
                var x = sample(i);
                if (asFloat) w.Write(x); else w.Write((short)Math.Round(x * 32767));
            }
        return path;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PeakWindowLevelOfSineAndBurst(bool asFloat)
    {
        // A full-scale sine has RMS 1/sqrt(2) = -3 dB.
        var sine = WriteWav("sine.wav", i => (float)Math.Sin(2 * Math.PI * 440 * i / 44100.0), 44100, asFloat);
        Assert.Equal(-3.0, WavLevel.PeakWindowDb(sine), 1);

        // One loud 50 ms burst in a second of near-silence sets the level.
        var burst = WriteWav("burst.wav",
            i => i is >= 22050 and < 24255 ? (float)(0.5 * Math.Sin(2 * Math.PI * 440 * i / 44100.0)) : 0.00001f, 44100, asFloat);
        Assert.InRange(WavLevel.PeakWindowDb(burst), -10, -8.5);
    }

    [Fact]
    public void SilentStemsDoNotCountTowardsRhythm()
    {
        var features = FromChroma(Enumerable.Repeat(Triad(0), 8).ToList()) with
        {
            Onsets16 = new Dictionary<string, double[][]>
            {
                ["drums"] = Enumerable.Repeat(new double[] { 1, 0, 0, 0 }, 8).ToArray(),
                // Normalized bleed looks busy: it must not raise the score when the stem is silent.
                ["piano"] = Enumerable.Repeat(new double[] { 1, 1, 1, 1 }, 8).ToArray(),
            },
        };
        var chords = new ChordAnalysis([], Enumerable.Repeat("C", 8).ToArray(), Enumerable.Repeat(0.9, 8).ToArray());
        var beats = Enumerable.Range(0, 8).ToList();

        var all = SongAssessor.AssessSection(features, chords, null, beats, 4, 100);
        var audible = SongAssessor.AssessSection(features, chords, null, beats, 4, 100, new HashSet<string> { "drums" });

        Assert.True(all.Metrics.ContainsKey("piano_onset_density"));
        Assert.False(audible.Metrics.ContainsKey("piano_onset_density"));
        Assert.True(audible.Rhythmic < all.Rhythmic);
    }
}
