using System.IO;
using System.Text.Json;

namespace Blooper.Player;

/// <summary>A sound of an instrument, as its MIDI bank and program (0-127) choose it.</summary>
public sealed record OutputToneSetting(string Instrument, int Msb, int Lsb, int Program);

/// <summary>What the player remembers between runs, in %USERPROFILE%\.blooper\player.json (or BLOOPER_HOME).</summary>
public sealed class PlayerSettings
{
    public string? MidiDevice { get; set; }

    /// <summary>The MIDI output the keyboard's notes are sent to (null: none), whether or not the player sounds them too.</summary>
    public string? MidiOutput { get; set; }

    /// <summary>The sound chosen on an instrument (InstrumentPreset), by MIDI output name; outputs not listed keep their own.</summary>
    public Dictionary<string, OutputToneSetting> OutputTones { get; set; } = [];

    /// <summary>The sound output of the song and the keyboard's sound (null: Windows' default), and its name for when it is not connected.</summary>
    public string? SoundDevice { get; set; }
    public string? SoundDeviceName { get; set; }

    /// <summary>The player sounds the keyboard itself (SoundFont). Load fills it in for settings from before it existed.</summary>
    public bool? KeyboardSound { get; set; }

    /// <summary>Open songs moved to C major / A minor (the last song saved with a key was).</summary>
    public bool Transpose { get; set; }

    /// <summary>
    /// Semitones songs are shown moved by ("Artist - Title"), from before their .bloop held it: used where the .bloop has none,
    /// and taken out when the song is saved. Nothing is added any more.
    /// </summary>
    public Dictionary<string, int> Transpositions { get; set; } = [];

    /// <summary>Playback speed per song ("Artist - Title"), as last chosen; songs not listed play at 1.</summary>
    public Dictionary<string, double> Speeds { get; set; } = [];

    /// <summary>The song's volume, 0 to 1 (as recorded); the keyboard's sound has its own (<see cref="SoundVolume"/>).</summary>
    public double SongVolume { get; set; } = 1;

    /// <summary>The keyboard's SoundFont (null: GeneralUser GS from bootstrap or next to the program).</summary>
    public string? SoundFont { get; set; }
    public int SoundBank { get; set; }
    public int SoundProgram { get; set; }
    public double SoundVolume { get; set; } = 0.8;

    /// <summary>Older settings: replaced by <see cref="KeyboardSound"/>.</summary>
    public bool SoundOff { get; set; }

    /// <summary>The chord track plays the chords along with the song (ChordPlayer), and how.</summary>
    public bool PlayChords { get; set; }
    public string ChordStyle { get; set; } = nameof(Blooper.Analyzer.Library.ChordStyle.Block);
    public int ChordOctave { get; set; }
    public int ChordNotesPerBeat { get; set; } = 2;

    /// <summary>Where songs dropped on the player are analyzed into (&lt;Artist&gt;\&lt;Title&gt;, with their .bloop); default Documents\Blooper.</summary>
    public string? LibraryFolder { get; set; }

    /// <summary>Look for a newer version at the start (an installed player only).</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>%USERPROFILE%\.blooper, or BLOOPER_HOME.</summary>
    public static string Folder =>
        Environment.GetEnvironmentVariable("BLOOPER_HOME") is { Length: > 0 } home ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".blooper");

    private static string FilePath => Path.Combine(Folder, "player.json");

    public static PlayerSettings Load()
    {
        PlayerSettings settings;
        try { settings = JsonSerializer.Deserialize<PlayerSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { settings = new(); }
        // before the setting existed, a MIDI output replaced the player's own sound
        settings.KeyboardSound ??= !settings.SoundOff && settings.MidiOutput is null;
        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
