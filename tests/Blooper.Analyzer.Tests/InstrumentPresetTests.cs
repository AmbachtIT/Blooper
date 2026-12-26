using Blooper.Core.Sounds;

namespace Blooper.Analyzer.Tests;

public class InstrumentPresetTests
{
    private static readonly InstrumentPreset Fp60X = InstrumentPreset.RolandFp60X;

    [Fact]
    public void Fp60XHasEveryToneOfRolandsList()
    {
        var counts = Fp60X.Tones.GroupBy(t => t.Section).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(new Dictionary<string, int>
        {
            ["Piano"] = 16, ["E.Piano"] = 18, ["Organ"] = 18, ["Strings/Pad"] = 27, ["Synth/Other"] = 14, ["Drums"] = 9, ["GM2"] = 256,
        }, counts);
        Assert.All(Fp60X.Tones, t => Assert.True(t.Msb is >= 0 and <= 127 && t.Lsb is >= 0 and <= 127 && t.Program is >= 0 and <= 127, t.Name));
        Assert.Equal(Fp60X.Tones.Count, Fp60X.Tones.Select(t => (t.Msb, t.Lsb, t.Program)).Distinct().Count());  // Find is unambiguous
    }

    [Fact]
    public void GeneralMidiHasEveryProgramOnce()
    {
        var gm = InstrumentPreset.GeneralMidi;
        Assert.Equal(Enumerable.Range(0, 128), gm.Tones.Select(t => t.Program));
        Assert.All(gm.Tones, t => Assert.True(t is { Msb: 0, Lsb: 0, Tags.Count: > 0 }, t.Name));
        Assert.Equal("Violin", gm.Find(0, 0, 40)?.Name);
        Assert.Equal("Gunshot", gm.Find(0, 0, 127)?.Name);
    }

    [Theory]  // as printed, with the program counted from 0
    [InlineData("Concert Piano", 0, 68, 0)]
    [InlineData("Ballad Piano", 16, 67, 0)]
    [InlineData("Harpsi 8'+4'", 8, 67, 6)]
    [InlineData("Wurly 200", 25, 64, 4)]
    [InlineData("EQ Lead", 8, 68, 81)]
    [InlineData("SFX Set", 120, 0, 56)]
    [InlineData("Explosion", 121, 3, 127)]
    public void TonesHaveTheirBankAndProgram(string name, int msb, int lsb, int program)
        => Assert.Equal(name, Fp60X.Find(msb, lsb, program)?.Name);

    [Fact]
    public void EveryToneHasKnownTags()
    {
        Assert.All(Fp60X.Tones, t => Assert.NotEmpty(t.Tags));
        Assert.All(SoundTags.All, tag => Assert.Contains(Fp60X.Tones, t => t.Tags.Contains(tag)));
    }

    [Theory]
    [InlineData("Concert Piano", "piano acoustic")]
    [InlineData("Mellow Upright", "piano acoustic mellow")]
    [InlineData("1976SuitCase", "e-piano vintage")]
    [InlineData("Super Saw", "lead synth")]
    [InlineData("Air Pad", "choir pad synth")]
    [InlineData("SFX Set", "drums effects")]
    [InlineData("Orchestra Set", "drums orchestral")]
    [InlineData("BrillClav DB", "clav & harpsichord bright")]
    public void TagsSayWhatASoundIs(string name, string tags)
        => Assert.Equal(tags, string.Join(' ', Fp60X.Tones.First(t => t.Name == name).Tags));
}
