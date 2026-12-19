using System.IO;
using System.Text.Json;

namespace Blooper.Player;

/// <summary>What the player remembers between runs, in %USERPROFILE%\.blooper\player.json (or BLOOPER_HOME).</summary>
public sealed class PlayerSettings
{
    public string? MidiDevice { get; set; }
    public bool Transpose { get; set; }

    /// <summary>The keyboard's SoundFont (null: GeneralUser GS from bootstrap or next to the program).</summary>
    public string? SoundFont { get; set; }
    public int SoundBank { get; set; }
    public int SoundProgram { get; set; }
    public double SoundVolume { get; set; } = 0.8;
    public bool SoundOff { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetEnvironmentVariable("BLOOPER_HOME") is { Length: > 0 } home ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".blooper"),
        "player.json");

    public static PlayerSettings Load()
    {
        try { return JsonSerializer.Deserialize<PlayerSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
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
