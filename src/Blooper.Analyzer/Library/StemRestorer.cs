using System.Globalization;
using System.Text.Json;
using Blooper.Analyzer.Pipeline;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Library;

/// <summary>
/// Puts an analyzed song's exported stems back where <see cref="StemSeparator"/> caches its output,
/// so a re-analysis skips separation (the slowest step) and redoes the rest. The export gain is
/// undone; stems too quiet to export come back as silence, which they all but were.
/// </summary>
public static class StemRestorer
{
    /// <summary>
    /// Restores the stems of <paramref name="songDir"/> into <paramref name="stemDir"/>; false when the
    /// folder has no stems to restore (then the song is separated again). Call after decoding: the
    /// cache counts only stems newer than the decoded song.
    /// </summary>
    public static async Task<bool> RestoreAsync(string songDir, AnalysisManifest exported, WaveFile decoded, string stemDir,
        IConsoleLogger log, CancellationToken ct = default)
    {
        var from = Path.Combine(songDir, SongExporter.StemsFolder);
        if (!Directory.Exists(from)) return false;
        var files = Directory.EnumerateFiles(from, "*.wav").ToList();
        if (files.Count == 0) return false;

        Directory.CreateDirectory(stemDir);
        var undoDb = -(exported.StemExportGainDb ?? 0);
        var restored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            List<string> args = ["-v", "error", "-y", "-i", file];
            if (undoDb > 0) args.AddRange(["-af", string.Create(CultureInfo.InvariantCulture, $"volume={undoDb:F2}dB")]);
            args.AddRange(["-c:a", "pcm_f32le", Path.Combine(stemDir, name + ".wav")]);
            var result = await ProcessRunner.RunAsync("ffmpeg", args, ct: ct);
            if (!result.Succeeded) throw new InvalidOperationException($"ffmpeg failed restoring {name}: {result.Stderr}");
            restored.Add(name);
        }

        var silent = StemSeparator.RequiredStems
            .Concat(exported.Stems.Select(s => s.Stem)).Concat(exported.SilentStems).Concat(exported.NotExportedStems)
            .Where(s => !restored.Contains(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var layout = decoded.ChannelCount == 1 ? "mono" : "stereo";
        foreach (var name in silent)
        {
            var result = await ProcessRunner.RunAsync("ffmpeg",
            [
                "-v", "error", "-y", "-f", "lavfi",
                "-i", string.Create(CultureInfo.InvariantCulture, $"anullsrc=r={decoded.SampleRate}:cl={layout}"),
                "-t", decoded.Duration.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture),
                "-c:a", "pcm_f32le", Path.Combine(stemDir, name + ".wav"),
            ], ct: ct);
            if (!result.Succeeded) throw new InvalidOperationException($"ffmpeg failed writing silence for {name}: {result.Stderr}");
        }

        // What the separation measured, as far as the analysis kept it (it feeds the stems confidence).
        var stats = new Dictionary<string, double>();
        if (exported.Confidence?.Components.GetValueOrDefault("stems")?.Metrics is { } metrics)
            foreach (var key in new[] { "unassigned_ratio", "drum_unassigned_ratio" })
                if (metrics.TryGetValue(key, out var v)) stats[key] = v;
        await File.WriteAllTextAsync(Path.Combine(stemDir, "separation.json"), JsonSerializer.Serialize(stats), ct);

        log.Info($"  reusing {restored.Count} exported stems" + (silent.Count > 0 ? $" ({silent.Count} silent: {string.Join(", ", silent)})" : "")
                 + (undoDb > 0 ? string.Create(CultureInfo.InvariantCulture, $", export gain {-undoDb:F1} dB undone") : ""));
        return true;
    }
}
