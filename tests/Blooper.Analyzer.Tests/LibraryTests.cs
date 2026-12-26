using Blooper.Analyzer.Pipeline;
using System.Text.Json;
using System.IO.Compression;
using Blooper.Analyzer.Library;
using Blooper.Core;

namespace Blooper.Analyzer.Tests;

public class LibraryTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));

    public LibraryTests() => Directory.CreateDirectory(_workDir);

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("Blur/Blur - Song 2.mp3", "Blur", "Song 2")]
    [InlineData("Coldplay/Parachutes (2000)/05 - Yellow.mp3", "Coldplay", "Yellow")]
    [InlineData("Coldplay/X&Y (2006)/04. Fix You.mp3", "Coldplay", "Fix You")]
    [InlineData("Coldplay/Viva La Vida (2008)/07  Coldplay - Viva La Vida.mp3", "Coldplay", "Viva La Vida")]
    [InlineData("Amy Winehouse/Back To Black/101-amy_winehouse-rehab-ukp.mp3", "Amy Winehouse", "Rehab")]
    [InlineData("Beatles/The Beatles - No 1 hits/01-The Beatles-Love Me Do.mp3", "The Beatles", "Love Me Do")]
    [InlineData("Death Cab for Cutie/Plans/02 Soul Meets Body.mp3", "Death Cab for Cutie", "Soul Meets Body")]
    [InlineData("Acda en de Munnik/Acda en de Munnik(2004) Liedjes Van Lenny/Acda En De Munnik - 01 - Duivel is dood.mp3", "Acda En De Munnik", "Duivel is dood")]
    [InlineData("Bob Dylan - 1964 - The Times They Are a-Changin'  KompletlyWyred DHZ Inc Release/01-Bob_Dylan-The_Times_They_Are_a-Changin'.mp3", "Bob Dylan", "The Times They Are a-Changin'")]
    [InlineData("Doedelzak/doedelzak.mp3", "Doedelzak", "Doedelzak")]
    [InlineData("2 Unlimited/2 Unlimited - No Limit.mp3", "2 Unlimited", "No Limit")]
    [InlineData("4 Non blondes - What's up.mp3", "4 Non blondes", "What's up")]
    [InlineData("3 Doors Down - Kryptonite.mp3", "3 Doors Down", "Kryptonite")]
    [InlineData("12 - Texas - I'll See It Through.mp3", "Texas", "I'll See It Through")]
    [InlineData("16-timbaland-apologize_(feat._one_republic).mp3", "Timbaland", "Apologize (Feat. One Republic)")]
    [InlineData("10cc - I'm not in Love.mp3", "10cc", "I'm not in Love")]
    [InlineData("Adele - Rolling In the Deep [2010-Single][SW]/Adele - Rolling In the Deep.mp3", "Adele", "Rolling In the Deep")]
    public void ArtistAndTitleFromFileName(string path, string artist, string title)
    {
        var (a, t) = SongInfo.FromFileName(path);
        Assert.Equal(artist, a);
        Assert.Equal(title, t);
    }

    private static Measure Bar(int i) => new(i, TimeSpan.FromSeconds(2 * i), TimeSpan.FromSeconds(2 * i + 2), 120)
    {
        Beats = Enumerable.Range(0, 4).Select(b => TimeSpan.FromSeconds(2 * i + 0.5 * b)).ToList(),
    };

    private static ChordSpan Span(double from, double to, string label) => new(TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to), label);

    [Fact]
    public void BarCellsCollapseRepeatsAndIgnoreSlivers()
    {
        ChordSpan[] chords = [Span(0, 1, "C"), Span(1, 1.2, "Dm"), Span(1.2, 2, "G"), Span(2, 4, "N")];
        Assert.Equal("C G", ChordSheet.BarCell(chords, Bar(0)));
        Assert.Equal("-", ChordSheet.BarCell(chords, Bar(1)));
    }

    [Fact]
    public void ChordsSitAboveTheWordSungWhenTheyStart()
    {
        LyricWord W(string text, double at) => new(text, TimeSpan.FromSeconds(at), TimeSpan.FromSeconds(at + 0.4));
        var line = new LyricLine("one two three four", TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(4))
        {
            Words = [W("one", 0), W("two", 1), W("three", 2), W("four", 3)],
        };
        ChordSpan[] chords = [Span(-2, 2, "Am"), Span(2, 6, "F")];

        Assert.Equal("Am      F", ChordSheet.ChordLine(line, chords));
        //            one two three four
    }

    [Fact]
    public void SparseStemsAreNotExported()
    {
        var wave = new WaveFile("x.wav", 44100, 2, TimeSpan.FromMinutes(3));
        var song = TimeSpan.FromMinutes(5); // 3% = 9 s
        Assert.True(SongExporter.IsWorthExporting(new Track("guitar", wave) { ActiveSeconds = 120 }, song));
        Assert.False(SongExporter.IsWorthExporting(new Track("piano", wave) { ActiveSeconds = 7 }, song));
        Assert.False(SongExporter.IsWorthExporting(new Track("piano", wave) { ActiveSeconds = 5 }, TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void PortableManifestPointsAtExportedStems()
    {
        var full = new WaveFile(@"C:\work\stems\drums.wav", 44100, 2, TimeSpan.FromSeconds(8));
        var chapter = new Chapter(0, TimeSpan.Zero, TimeSpan.FromSeconds(8), 120, [Bar(0)],
            [new Track("drums", full with { Path = @"C:\work\chapters\0\drums.wav" }) { LevelDb = -2 },
             new Track("piano", full) { LevelDb = -30 }]);
        var manifest = new AnalysisManifest(new Song("song.mp3", TimeSpan.FromSeconds(8), 44100, 2), DateTimeOffset.Now, "x", [chapter])
        {
            Stems = [new Track("drums", full) { ActiveSeconds = 8 }, new Track("piano", full) { ActiveSeconds = 1 }],
        };

        var portable = SongExporter.Portable(manifest,
            new Dictionary<string, WaveFile> { ["drums"] = full with { Path = "stems/drums.wav" } }, -1.5);

        Assert.Equal(["drums"], portable.Stems.Select(s => s.Stem));
        Assert.Equal("stems/drums.wav", portable.Stems[0].Wave.Path);
        Assert.Equal(["piano"], portable.NotExportedStems);
        Assert.Equal("stems/drums.wav", Assert.Single(portable.Chapters[0].Tracks).Wave.Path);
        Assert.Equal(-1.5, portable.StemExportGainDb);
    }

    [Fact]
    public void CatalogRoundTripsAndWritesWorkbook()
    {
        var catalog = Catalog.Load(_workDir);
        catalog.Upsert(new CatalogEntry { FileName = "A/a.mp3", Md5 = "x", Status = "failed", Error = "boom" });
        catalog.Upsert(new CatalogEntry
        {
            FileName = "A/a.mp3", Md5 = "abc", Status = "ok", Artist = "A", Title = "a", LengthSeconds = 185,
            Key = "C major", Time = "4/4", StemCount = 9, Quality = 0.7, Complexity = 0.5, OutputFolder = "A/a",
        });
        catalog.SaveJson();

        var reloaded = Catalog.Load(_workDir);
        Assert.Equal("ok", Assert.Single(reloaded.Entries).Status);
        Assert.True(reloaded.TrySaveWorkbook(out _));

        using var wb = new ClosedXML.Excel.XLWorkbook(Path.Combine(_workDir, Catalog.WorkbookFile));
        var ws = wb.Worksheet("Songs");
        Assert.Equal("MD5 hash of contents", ws.Cell(1, 10).GetString());
        Assert.Equal("C major", ws.Cell(2, 4).GetString());
        Assert.Equal(9, ws.Cell(2, 6).GetValue<int>());
    }

    [Fact]
    public void Md5MatchesKnownValue()
    {
        var path = Path.Combine(_workDir, "abc.txt");
        File.WriteAllText(path, "abc");
        Assert.Equal("900150983cd24fb0d6963f7d28e17f72", Catalog.Md5Of(path));
    }
}

public class ChordSpellingTests
{
    [Theory]
    [InlineData("F", "major", true)]
    [InlineData("D", "minor", true)]
    [InlineData("A#", "major", true)]
    [InlineData("G", "major", false)]
    [InlineData("E", "minor", false)]
    [InlineData("C", "major", false)]
    public void FlatKeys(string tonic, string mode, bool flats)
        => Assert.Equal(flats, ChordSheet.UsesFlats(new Scale(tonic, mode)));

    [Fact]
    public void SharpsBecomeFlatsInFlatKeys()
    {
        Assert.Equal("Bb", ChordSheet.Spell("A#", flats: true));
        Assert.Equal("Ebm", ChordSheet.Spell("D#m", flats: true));
        Assert.Equal("A#", ChordSheet.Spell("A#", flats: false));
        Assert.Equal("C", ChordSheet.Spell("C", flats: true));
        Assert.Equal("Eb/Bb", ChordSheet.Spell("D#/A#", flats: true));
        Assert.Equal("D/F#", ChordSheet.Spell("D/F#", flats: false));
        Assert.Equal("Bb\u00B9", ChordSheet.Spell("A#\u00B9", flats: true));   // an inversion keeps its mark
    }
}

public class TabsOutputTests
{
    [Fact]
    public void ChordLineStaysWithItsLyricAndSectionWithItsBars()
    {
        SheetLine L(SheetLineKind k, string t = "x") => new(k, t);
        var lines = new[]
        {
            L(SheetLineKind.Title), L(SheetLineKind.Blank, ""), L(SheetLineKind.Section),
            L(SheetLineKind.Bars), L(SheetLineKind.Bars), L(SheetLineKind.Blank, ""),
            L(SheetLineKind.Chords), L(SheetLineKind.Lyric), L(SheetLineKind.Lyric),
        };
        var blocks = TabsPdf.Blocks(lines).Select(b => b.Select(l => l.Kind).ToArray()).ToList();
        Assert.Equal(6, blocks.Count);
        Assert.Equal([SheetLineKind.Section, SheetLineKind.Bars, SheetLineKind.Bars], blocks[2]);
        Assert.Equal([SheetLineKind.Chords, SheetLineKind.Lyric], blocks[4]);
    }

    [Fact]
    public void PdfIsWrittenAndSpansPages()
    {
        var lines = new List<SheetLine> { new(SheetLineKind.Title, "Artist - Title") };
        for (var i = 0; i < 120; i++)
        {
            lines.Add(new(SheetLineKind.Chords, "Am      F       C"));
            lines.Add(new(SheetLineKind.Lyric, $"line {i} with some words and ünïcödé, 한국어"));
        }
        var path = Path.Combine(Path.GetTempPath(), $"blooper-tabs-{Guid.NewGuid():N}.pdf");
        try
        {
            TabsPdf.Write(lines, "Artist - Title", path);
            var bytes = File.ReadAllBytes(path);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            var text = System.Text.Encoding.Latin1.GetString(bytes);
            Assert.True(System.Text.RegularExpressions.Regex.Matches(text, @"/Type\s*/Page\b").Count >= 3);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void KaraokeLeavesOutVocalsAndDrumParts()
    {
        Track T(string stem) => new(stem, new WaveFile($"stems/{stem}.wav", 44100, 2, TimeSpan.Zero));
        var stems = SongExporter.KaraokeStems([T("vocals"), T("drums"), T("drums_kick"), T("bass"), T("other")]);
        Assert.Equal(["stems/drums.wav", "stems/bass.wav", "stems/other.wav"], stems);
    }
}

public class TitleTagTests
{
    [Theory]
    [InlineData("Batiste - Vakantieliefde", "Batiste", "Vakantieliefde")]
    [InlineData("batiste – Vakantieliefde", "Batiste", "Vakantieliefde")]
    [InlineData("Vakantieliefde", "Batiste", "Vakantieliefde")]
    [InlineData("Batiste", "Batiste", "Batiste")]
    [InlineData("Queen - Live", "Queen Tribute", "Queen - Live")]
    public void TitleTagWithoutTheArtist(string title, string artist, string expected)
        => Assert.Equal(expected, SongInfo.WithoutArtist(title, artist));
}

public class WhiteKeyTransposeTests
{
    private static AnalysisManifest Song(string tonic, string mode, params string[] chords)
    {
        var spans = chords.Select((c, i) => new ChordSpan(TimeSpan.FromSeconds(i), TimeSpan.FromSeconds(i + 1), c)).ToList();
        var end = TimeSpan.FromSeconds(Math.Max(1, chords.Length));
        var chapter = new Chapter(0, TimeSpan.Zero, end, 120,
            Enumerable.Range(0, Math.Max(1, chords.Length)).Select(i => new Measure(i, TimeSpan.FromSeconds(i), TimeSpan.FromSeconds(i + 1), 120)).ToList(), [])
        {
            Label = "A", Chords = spans, Scales = [new ScaleCandidate(new Scale(tonic, mode), 1)],
        };
        return new AnalysisManifest(new Song("song.mp3", end, 44100, 2), DateTimeOffset.Now, "x", [chapter])
        {
            Scales = [new ScaleCandidate(new Scale(tonic, mode), 1)],
            Melody = new Melody([new MelodyNote(TimeSpan.Zero, TimeSpan.FromSeconds(1), 62, 0.9)], 1, 1, "t"),
        };
    }

    [Theory]
    [InlineData("D", "major", -2)]
    [InlineData("F", "major", -5)]
    [InlineData("G", "major", 5)]
    [InlineData("F#", "major", 6)]
    [InlineData("E", "minor", 5)]
    [InlineData("B", "minor", -2)]
    public void ShiftsToCMajorOrAMinorTheShortWay(string tonic, string mode, int expected)
    {
        var (moved, shift) = ChordSheet.TransposeToWhiteKeys(Song(tonic, mode))!.Value;
        Assert.Equal(expected, shift);
        Assert.Equal(mode == "minor" ? "A" : "C", moved.Scales[0].Scale.Tonic);
        Assert.Equal(moved.Scales[0].Scale.Tonic, moved.Chapters[0].Scales[0].Scale.Tonic);
        Assert.Equal(62 + expected, moved.Melody!.Notes[0].Midi);
    }

    [Theory]
    [InlineData("C", "major")]
    [InlineData("A", "minor")]
    public void NothingToDoInCOrAMinor(string tonic, string mode)
        => Assert.Null(ChordSheet.TransposeToWhiteKeys(Song(tonic, mode)));

    [Fact]
    public void ChordsMoveAndAreSpelledForC()
    {
        // D major: D G A Bm C (bVII) -> C F G Am Bb
        var (moved, _) = ChordSheet.TransposeToWhiteKeys(Song("D", "major", "D", "G", "A", "Bm", "C", "N"))!.Value;
        Assert.Equal(["C", "F", "G", "Am", "A#", "N"], moved.Chapters[0].Chords.Select(c => c.Label).ToArray());
        var sheet = ChordSheet.WhiteKeyLines(Song("D", "major", "D", "G", "A", "Bm", "C"), "X", "Y")!;
        Assert.Equal("X - Y (in C major)", sheet[0].Text);
        Assert.Contains(sheet, l => l.Text.Contains("transposed down 2 semitones from D major"));
        Assert.Contains(sheet, l => l.Kind == SheetLineKind.Bars && l.Text.Contains("Bb"));
    }

    [Fact]
    public void SlashChordsMoveTheBassNoteToo()
    {
        // E minor -> A minor: Em C G D/F# -> Am F C G/B
        var (moved, _) = ChordSheet.TransposeToWhiteKeys(Song("E", "minor", "Em", "C", "G", "D\u00B9", "C/D"))!.Value;
        Assert.Equal(["Am", "F", "C", "G\u00B9", "F/G"], moved.Chapters[0].Chords.Select(c => c.Label).ToArray());
    }

    [Fact]
    public void MostPlayedChordsComeFirstWithoutNoChord()
    {
        var song = Song("D", "major", "D", "G", "D", "A", "N", "N", "D", "Bm", "A");
        Assert.Equal(["D", "A", "Bm", "G"], ChordSheet.MostPlayedChords(song));
        Assert.Equal(["D", "A"], ChordSheet.MostPlayedChords(song, max: 2));
    }

    [Theory]
    [InlineData("D", -2, "C")]
    [InlineData("Bm", -2, "Am")]
    [InlineData("D/F#", 2, "E/G#")]
    [InlineData("C7", -1, "B7")]
    [InlineData("N", 3, "N")]
    public void MovesAChordLabel(string label, int semitones, string expected)
        => Assert.Equal(expected, ChordSheet.Transpose(label, semitones));

    [Theory]
    [InlineData("D", "major", -2)]
    [InlineData("C", "major", 0)]
    [InlineData("E", "minor", 5)]
    public void WhiteKeyShiftIsTheShortWayToCOrAMinor(string tonic, string mode, int expected)
        => Assert.Equal(expected, ChordSheet.WhiteKeyShift(Song(tonic, mode)));
}

public class RomanNumeralTests
{
    [Theory]
    [InlineData("C", "major", "C", "I")]
    [InlineData("C", "major", "Dm", "ii")]
    [InlineData("C", "major", "G7", "V7")]
    [InlineData("C", "major", "Am7", "vi7")]
    [InlineData("C", "major", "Fmaj7", "IVmaj7")]
    [InlineData("C", "major", "A#", "bVII")]
    [InlineData("C", "major", "Gsus4", "Vsus4")]
    [InlineData("A", "minor", "Am", "i")]
    [InlineData("A", "minor", "C", "III")]
    [InlineData("A", "minor", "G", "VII")]
    [InlineData("A", "minor", "E", "V")]
    [InlineData("A", "minor", "Dm", "iv")]
    [InlineData("G", "major", "D/F#", "V6")]          // the bass on the third
    [InlineData("G", "major", "D\u00B9", "V6")]      // voiced with the third lowest
    [InlineData("G", "major", "C\u00B2", "IV64")]    // fifth in the bass
    [InlineData("G", "major", "D7\u00B3", "V42")]    // seventh in the bass
    [InlineData("G", "major", "D7\u00B9", "V65")]
    [InlineData("G", "major", "C/D", "IV/D")]         // a bass note outside the chord
    [InlineData("Bb", "major", "F", "V")]          // flat key names
    [InlineData("C", "major", "N", "N")]
    public void ChordsBecomeScaleDegrees(string tonic, string mode, string chord, string expected)
        => Assert.Equal(expected, ChordSheet.Roman(chord, new Scale(tonic, mode)));

    [Fact]
    public void ZombieInRomanNumerals()
        => Assert.Equal(["i", "VI", "III", "VII6"],
            new[] { "Em", "C", "G", "D/F#" }.Select(c => ChordSheet.Roman(c, new Scale("E", "minor"))).ToArray());
}

public class SongBundleTests
{
    private static BundleInfo Info(params BundleStem[] stems)
        => new(SongBundle.FormatName, SongBundle.FormatVersion, "A", "T", null, null, "0.8.0", "0.8.0", DateTimeOffset.Now, stems);

    [Theory]
    [InlineData("D:/Songs/Cranberries - Zombie.mp3", "source/Cranberries - Zombie.mp3")]
    [InlineData("D:/Songs/M\u00f6tley Cr\u00fce - Kickstart.flac", "source/M_tley Cr_e - Kickstart.flac")]
    [InlineData("D:/Songs/.hidden.wav", "source/song.wav")]
    public void SourceEntriesAreSafeNames(string path, string expected)
    {
        Assert.Equal(expected, SongBundle.SourceEntryFor(path));
        SongBundle.Validate(Info() with { SourceEntry = expected });
    }

    [Theory]
    [InlineData("source/../evil.exe")]
    [InlineData("stems/vocals.flac")]
    [InlineData("source/sub/x.mp3")]
    [InlineData("source/x")]
    public void RejectsOtherSourceEntries(string entry)
        => Assert.Throws<InvalidDataException>(() => SongBundle.Validate(Info() with { SourceEntry = entry }));

    [Fact]
    public void AcceptsOpusStemsWithTheirFileChecksum()
    {
        var stem = new BundleStem("vocals", "stems/vocals.opus", null, "abc", 44100);
        SongBundle.Validate(Info(stem));
        Assert.True(stem.Lossy);
        Assert.Equal("abc", stem.AudioKey);
        Assert.False(new BundleStem("vocals", "stems/vocals.flac", "x").Lossy);
    }

    [Theory]
    [InlineData("stems/vocals.opus", null, null)]     // an Opus stem without its checksum
    [InlineData("stems/vocals.flac", null, "abc")]    // a FLAC stem is checked by its samples
    [InlineData("stems/vocals.ogg", null, "abc")]
    public void RejectsStemsWithoutTheRightChecksum(string file, string? pcm, string? fileMd5)
        => Assert.Throws<InvalidDataException>(() => SongBundle.Validate(Info(new BundleStem("vocals", file, pcm, fileMd5))));

    [Fact]
    public void DrumPartsGetALowerOpusRate()
    {
        Assert.Equal(128, SongBundle.OpusKbps("vocals"));
        Assert.Equal(128, SongBundle.OpusKbps("drums"));
        Assert.Equal(64, SongBundle.OpusKbps("drums_kick"));
    }

    [Fact]
    public void ReadsTheWavSampleRate()
    {
        var wav = Path.Combine(Path.GetTempPath(), $"rate-{Guid.NewGuid():N}.wav");
        try
        {
            using (var w = new BinaryWriter(File.Create(wav)))
            {
                w.Write("RIFF"u8); w.Write(4 + 8 + 4 + 8 + 16); w.Write("WAVE"u8);
                w.Write("LIST"u8); w.Write(4); w.Write("INFO"u8);   // a chunk before fmt
                w.Write("fmt "u8); w.Write(16); w.Write((short)3); w.Write((short)2); w.Write(48000); w.Write(48000 * 8); w.Write((short)8); w.Write((short)32);
            }
            Assert.Equal(48000, SongBundle.WavSampleRate(wav));
        }
        finally { File.Delete(wav); }
    }

    [Fact]
    public void AcceptsPlainStemEntries()
        => SongBundle.Validate(Info(new BundleStem("vocals", "stems/vocals.flac", "x"), new BundleStem("drums_hh", "stems/drums_hh.flac", "y")));

    [Theory]
    [InlineData("..", "stems/...flac")]
    [InlineData("vocals", "../vocals.flac")]          // a path out of the folder
    [InlineData("vocals", "stems/other.flac")]        // file does not match the name
    [InlineData("a/b", "stems/a/b.flac")]
    public void RejectsOtherEntries(string name, string file)
        => Assert.Throws<InvalidDataException>(() => SongBundle.Validate(Info(new BundleStem(name, file, "x"))));

    [Fact]
    public void RejectsOtherFormatsAndNewerVersions()
    {
        Assert.Throws<InvalidDataException>(() => SongBundle.Validate(Info() with { Format = "zip" }));
        Assert.Throws<InvalidDataException>(() => SongBundle.Validate(Info() with { Version = SongBundle.FormatVersion + 1 }));
    }

    [Fact]
    public async Task SavingKeepsTheStemsAndStoresSectionNames()
    {
        var dir = Directory.CreateTempSubdirectory("bloop-test").FullName;
        try
        {
            var source = Path.Combine(dir, "a.bloop");
            var chapter = new Chapter(0, TimeSpan.Zero, TimeSpan.FromSeconds(8), 120, [], []) { Label = "A" };
            var manifest = new AnalysisManifest(new Song("song.mp3", TimeSpan.FromSeconds(8), 44100, 2), DateTimeOffset.Now, "x", [chapter]);
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            {
                await using (var info = zip.CreateEntry(SongBundle.InfoEntry).Open())
                    await JsonSerializer.SerializeAsync(info, Info(new BundleStem("vocals", "stems/vocals.flac", "x")),
                        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                await using (var analysis = zip.CreateEntry("analysis.json").Open()) await ManifestWriter.SerializeAsync(manifest, analysis);
                await using (var stem = zip.CreateEntry("stems/vocals.flac").Open()) stem.Write([1, 2, 3]);
            }

            var renamed = manifest with { Chapters = [chapter with { Name = "Chorus" }], Transpose = -3 };
            var target = Path.Combine(dir, "b.bloop");
            await SongBundle.SaveAnalysisAsync(source, renamed, target);

            using var saved = ZipFile.OpenRead(target);
            var loaded = await SongBundle.ReadAnalysisAsync(saved);
            Assert.Equal("Chorus", loaded.Chapters[0].DisplayName);
            Assert.Equal("A", loaded.Chapters[0].Label);
            Assert.Equal(-3, loaded.Transpose);
            using var bytes = new MemoryStream();
            await using (var stem = saved.GetEntry("stems/vocals.flac")!.Open()) await stem.CopyToAsync(bytes);
            Assert.Equal(new byte[] { 1, 2, 3 }, bytes.ToArray());
            Assert.False(File.Exists(target + ".partial"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

public class SongLayoutTests
{
    [Theory]
    [InlineData("  Zombie  ", "Zombie")]
    [InlineData("AC/DC", "AC_DC")]
    [InlineData("What's up?", "What's up_")]
    [InlineData("Help!.", "Help!")]
    [InlineData("a   b\tc", "a b c")]
    [InlineData("CON", "CON_")]
    [InlineData("   ", "fallback")]
    [InlineData("???", "fallback")]
    public void FolderNamesAreSafeAndTrimmed(string name, string expected)
        => Assert.Equal(expected, SongLayout.FolderName(name, "fallback"));

    [Theory]
    [InlineData("The Beatles", "Beatles")]
    [InlineData("Greenday", "Green Day")]
    [InlineData("2PAC", "2Pac")]
    [InlineData("Simon & Garfunkel", "Simon and Garfunkel")]
    public void SpellingsOfOneArtistShareAKey(string a, string b)
        => Assert.Equal(SongLayout.ArtistKey(a), SongLayout.ArtistKey(b));

    [Fact]
    public void MostCommonSpellingWins()
    {
        Assert.Equal("The Beatles", SongLayout.PreferredSpelling(["Beatles", "The Beatles", "The Beatles"]));
        Assert.Equal("Duran Duran", SongLayout.PreferredSpelling(["Duran duran", "Duran Duran"]));  // tie: more capitals
    }

    [Fact]
    public void SongsGoToArtistThenTitleWithNumbersForDuplicates()
    {
        var artists = new Dictionary<string, string> { [SongLayout.ArtistKey("The Beatles")] = "The Beatles" };
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine("The Beatles", "Help!") };
        Assert.Equal(Path.Combine("The Beatles", "Help! (2)"), SongLayout.SongFolder("Beatles", "Help!", "x.mp3", artists, taken.Contains));
        Assert.Equal(Path.Combine("Cranberries", "Zombie"), SongLayout.SongFolder(" Cranberries ", "Zombie ", "x.mp3", artists, taken.Contains));
        Assert.Equal(Path.Combine("Unknown artist", "track01"), SongLayout.SongFolder("", "", "dir/track01.mp3", artists, taken.Contains));
    }
}

public class PlayedChordsTests
{
    [Theory]
    [InlineData(new[] { 60, 64, 67 }, "C")]
    [InlineData(new[] { 57, 60, 64 }, "Am")]
    [InlineData(new[] { 64, 67, 72 }, "C\u00B9")]       // first inversion
    [InlineData(new[] { 54, 62, 66, 69 }, "D\u00B9")]   // Zombie's D over F#
    [InlineData(new[] { 55, 60, 64, 67 }, "C\u00B2")]   // second inversion
    [InlineData(new[] { 50, 60, 64, 67 }, "C/D")]        // a bass note outside the chord
    [InlineData(new[] { 55, 59, 62, 65 }, "G7")]
    [InlineData(new[] { 55, 59, 65 }, "G7")]             // no fifth
    [InlineData(new[] { 60, 62, 67 }, "Csus2")]          // bass decides: not Gsus4/C
    [InlineData(new[] { 60, 64, 67, 74 }, "C")]          // added 9th
    [InlineData(new[] { 48, 55 }, "C5")]
    [InlineData(new[] { 60, 72 }, null)]                 // octave: one pitch class
    [InlineData(new[] { 60, 61, 62 }, null)]             // cluster
    public void RecognizesHeldNotes(int[] notes, string? expected)
        => Assert.Equal(expected, PlayedChords.Recognize(notes));

    [Theory]
    [InlineData("D", "D\u00B9", ChordVerdict.Correct)]
    [InlineData("C", "C/D", ChordVerdict.Correct)]
    [InlineData("D7", "D", ChordVerdict.Correct)]
    [InlineData("Dm", "D", ChordVerdict.Wrong)]
    [InlineData("Em", "Em", ChordVerdict.Correct)]
    [InlineData("Esus4", "Em", ChordVerdict.Correct)]
    [InlineData("E5", "E", ChordVerdict.Correct)]
    [InlineData("A#", "Bb", ChordVerdict.Correct)]
    [InlineData("G", "Em", ChordVerdict.Wrong)]
    [InlineData("C", "N", ChordVerdict.NoChordExpected)]
    [InlineData("C", null, ChordVerdict.NoChordExpected)]
    public void JudgesAgainstTheSong(string played, string? expected, ChordVerdict verdict)
        => Assert.Equal(verdict, PlayedChords.Judge(played, expected));
}
