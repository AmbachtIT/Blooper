using System.Globalization;
using System.Text.Json;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

/// <summary>The notes of the instrument stems (scripts/notes.py: basic-pitch, several notes at once).</summary>
public sealed class NoteTranscriber
{
    /// <summary>The stems transcribed: what plays notes besides the voice (drums do not).</summary>
    public static readonly string[] Stems = ["bass", "guitar", "piano", "other"];

    private readonly IConsoleLogger _log;

    public NoteTranscriber(IConsoleLogger log) => _log = log;

    /// <param name="stemPaths">Stem name to WAV, for the audible stems among <see cref="Stems"/>.</param>
    public async Task<IReadOnlyList<StemNotes>> TranscribeAsync(IReadOnlyDictionary<string, string> stemPaths, double tuningCents,
        string outputJson, CancellationToken ct = default)
    {
        var stems = Stems.Where(stemPaths.ContainsKey).ToList();
        if (stems.Count == 0) return [];
        _log.Info($"Transcribing the notes of {string.Join(", ", stems)} (basic-pitch)…");
        List<string> args = [outputJson, "--tuning-cents", tuningCents.ToString("F1", CultureInfo.InvariantCulture)];
        foreach (var stem in stems) args.AddRange(["--stem", $"{stem}={stemPaths[stem]}"]);
        await PythonEnvironment.RunScriptAsync("notes.py", args, _log, streamOutput: false, ct);
        var notes = Parse(await File.ReadAllTextAsync(outputJson, ct));
        _log.Info("  notes: " + string.Join(", ", notes.Select(n => $"{n.Stem} {n.Notes.Count}")));
        return notes;
    }

    internal static IReadOnlyList<StemNotes> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var transcriber = root.GetProperty("transcriber").GetString() ?? "";
        var result = new List<StemNotes>();
        foreach (var stem in root.GetProperty("stems").EnumerateObject())
        {
            var notes = stem.Value.EnumerateArray().Select(n => new PlayedNote(
                TimeSpan.FromSeconds(n.GetProperty("start").GetDouble()),
                TimeSpan.FromSeconds(n.GetProperty("end").GetDouble()),
                n.GetProperty("midi").GetInt32(),
                n.GetProperty("velocity").GetDouble())).OrderBy(n => n.Start).ThenBy(n => n.Midi).ToList();
            result.Add(new StemNotes(stem.Name, notes, transcriber));
        }
        return result.OrderBy(s => Array.IndexOf(Stems, s.Stem)).ToList();
    }
}
