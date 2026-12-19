using System.Text.Json;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

/// <summary>Melody notes from the vocal stem (scripts/melody.py: CREPE and pYIN must agree).</summary>
public sealed class MelodyDetector
{
    private readonly IConsoleLogger _log;

    public MelodyDetector(IConsoleLogger log) => _log = log;

    public async Task<Melody> DetectAsync(string vocalsPath, double tuningCents, string outputJson, CancellationToken ct = default)
    {
        _log.Info("Detecting the melody in the vocal stem (CREPE + pYIN)…");
        await PythonEnvironment.RunScriptAsync("melody.py",
            [vocalsPath, outputJson, "--tuning-cents", tuningCents.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)],
            _log, streamOutput: false, ct);
        var melody = Parse(await File.ReadAllTextAsync(outputJson, ct));
        _log.Info($"  melody: {melody.Notes.Count} notes, {melody.ConfidentSeconds:F0} s of {melody.VoicedSeconds:F0} s of audible vocals");
        return melody;
    }

    internal static Melody Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var notes = root.GetProperty("notes").EnumerateArray().Select(n => new MelodyNote(
            TimeSpan.FromSeconds(n.GetProperty("start").GetDouble()),
            TimeSpan.FromSeconds(n.GetProperty("end").GetDouble()),
            n.GetProperty("midi").GetInt32(),
            n.GetProperty("confidence").GetDouble())
        {
            Cents = n.TryGetProperty("cents", out var c) ? c.GetDouble() : 0,
        }).ToList();
        var sung = root.TryGetProperty("sung", out var su)
            ? su.EnumerateArray().Select(r => new TimeRange(TimeSpan.FromSeconds(r[0].GetDouble()), TimeSpan.FromSeconds(r[1].GetDouble()))).ToList()
            : [];
        return new Melody(notes, root.GetProperty("voiced_seconds").GetDouble(),
            root.GetProperty("confident_seconds").GetDouble(), root.GetProperty("trackers").GetString() ?? "")
        {
            Sung = sung,
        };
    }
}
