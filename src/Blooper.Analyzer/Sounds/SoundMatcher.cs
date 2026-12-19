using System.Security.Cryptography;
using System.Text.Json;
using Blooper.Analyzer.Pipeline;
using Blooper.Core;
using Blooper.Tools;
using MeltySynth;

namespace Blooper.Analyzer.Sounds;

/// <summary>
/// Suggests SoundFont presets for each stem in each chapter: the chapter's loudest 10 s of the
/// stem and a reference phrase of every preset (<see cref="PresetRenderer.ReferenceNotes"/>) are
/// embedded with CLAP (scripts/embed_audio.py), and the presets closest to the stem are kept.
/// The presets' embeddings are cached per SoundFont. Vocals, drums and silent stems get none;
/// the bass stem is matched to basses only, the others to everything but basses (and never to
/// drum kits or GM sound effects).
/// </summary>
public sealed class SoundMatcher
{
    // laion/larger_clap_music gives degenerate embeddings in transformers 5.x (all ~0.95 alike, no
    // match to text); the general model works (sine vs noise 0.43, sine matches "a sine wave tone").
    public const string Model = "laion/clap-htsat-unfused";
    public const int Top = 5;
    public const double ClipSeconds = 10;
    public const double MinClipSeconds = 3;

    /// <summary>
    /// Below this the closest preset is not close (a stem that is all but empty there: Stairway's
    /// piano stem in the intro matched castanets at 0.27); such a section gets no suggestions.
    /// Clear matches score 0.6-0.8 (Final Countdown intro: Full Orchestra 0.80).
    /// </summary>
    public const double MinScore = 0.45;
    private const double ReferenceSeconds = 8;

    private readonly IConsoleLogger _log;

    public SoundMatcher(IConsoleLogger log) => _log = log;

    public static string CacheDir => Path.Combine(PythonEnvironment.Root, "cache", "sounds");

    /// <summary>Stems that get suggestions: everything but vocals and drums.</summary>
    public static bool Matches(string stem)
        => !stem.Equals("vocals", StringComparison.OrdinalIgnoreCase) && !stem.StartsWith("drums", StringComparison.OrdinalIgnoreCase);

    /// <param name="stems">Full-song stem WAVs by stem name.</param>
    public async Task<AnalysisManifest> MatchAsync(AnalysisManifest manifest, IReadOnlyDictionary<string, string> stems, string fontPath, CancellationToken ct = default)
    {
        var font = new SoundFont(fontPath);
        var presets = PresetRenderer.Presets(font).Where(p => !p.IsDrumKit && !p.IsSoundEffect).ToList();
        var references = await ReferenceEmbeddingsAsync(font, fontPath, presets, ct);

        var clips = new List<(int Chapter, string Stem, string Id, string Path, double Start, double End)>();
        foreach (var (stem, path) in stems.Where(kv => Matches(kv.Key) && File.Exists(kv.Value)))
        {
            var windows = WavLevel.WindowDb(path);
            foreach (var chapter in manifest.Chapters)
            {
                if (chapter.SilentStems.Contains(stem, StringComparer.OrdinalIgnoreCase)) continue;
                if (LoudestWindow(windows, chapter.Start.TotalSeconds, chapter.End.TotalSeconds) is not var (start, end)) continue;
                clips.Add((chapter.Index, stem, $"{chapter.Index}/{stem}", path, start, end));
            }
        }
        if (clips.Count == 0) return manifest with { SoundFont = PresetRenderer.BankName(font, fontPath) };

        _log.Info($"  matching {clips.Count} stem sections to {presets.Count} sounds of {PresetRenderer.BankName(font, fontPath)}…");
        var embedded = await EmbedAsync(clips.Select(c => (c.Id, c.Path, (double?)c.Start, (double?)c.End)).ToList(), ct);

        var byChapter = new Dictionary<int, List<SoundSuggestion>>();
        foreach (var clip in clips)
        {
            if (!embedded.TryGetValue(clip.Id, out var vector)) continue;
            var bass = clip.Stem.Equals("bass", StringComparison.OrdinalIgnoreCase);
            var best = presets
                .Where(p => p.IsBass == bass && references.ContainsKey(p.Id))
                .Select(p => (Preset: p, Score: Dot(vector, references[p.Id])))
                .OrderByDescending(x => x.Score)
                .Take(Top)
                .Where(x => x.Score >= MinScore)
                .Select(x => new SoundSuggestion(clip.Stem, x.Preset.Name, x.Preset.Bank, x.Preset.Program, Math.Round(x.Score, 4)));
            if (!byChapter.TryGetValue(clip.Chapter, out var list)) byChapter[clip.Chapter] = list = [];
            list.AddRange(best);
        }
        return manifest with
        {
            SoundFont = PresetRenderer.BankName(font, fontPath),
            Chapters = manifest.Chapters.Select(c => c with { Sounds = byChapter.GetValueOrDefault(c.Index) ?? [] }).ToList(),
        };
    }

    /// <summary>
    /// The loudest <see cref="ClipSeconds"/> of a chapter (all of it when shorter), in seconds,
    /// or null when the chapter is too short or the stem is all but silent there.
    /// </summary>
    internal static (double Start, double End)? LoudestWindow(IReadOnlyList<double> windowsDb, double start, double end)
    {
        var first = Math.Max(0, (int)Math.Ceiling(start / WavLevel.WindowSeconds));
        var last = Math.Min(windowsDb.Count, (int)Math.Floor(end / WavLevel.WindowSeconds));
        if ((last - first) * WavLevel.WindowSeconds < MinClipSeconds) return null;
        var span = Math.Min(last - first, (int)Math.Round(ClipSeconds / WavLevel.WindowSeconds));
        var power = windowsDb.Skip(first).Take(last - first).Select(db => Math.Pow(10, db / 10)).ToArray();
        double sum = power.Take(span).Sum(), bestSum = sum;
        var bestAt = 0;
        for (var i = span; i < power.Length; i++)
        {
            sum += power[i] - power[i - span];
            if (sum > bestSum) { bestSum = sum; bestAt = i - span + 1; }
        }
        if (10 * Math.Log10(bestSum / span + 1e-20) < -60) return null;  // nothing there to match
        var from = (first + bestAt) * WavLevel.WindowSeconds;
        return (from, from + span * WavLevel.WindowSeconds);
    }

    private static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++) sum += a[i] * b[i];
        return sum;
    }

    private async Task<Dictionary<string, float[]>> ReferenceEmbeddingsAsync(SoundFont font, string fontPath, IReadOnlyList<FontPreset> presets, CancellationToken ct)
    {
        string md5;
        await using (var stream = File.OpenRead(fontPath)) md5 = Convert.ToHexStringLower(await MD5.HashDataAsync(stream, ct));
        var cache = Path.Combine(CacheDir, $"{md5}-r{PresetRenderer.ReferenceVersion}-{Model.Replace('/', '_')}.json");
        if (File.Exists(cache))
        {
            var cached = JsonSerializer.Deserialize<Dictionary<string, float[]>>(await File.ReadAllTextAsync(cache, ct));
            if (cached is not null && presets.All(p => cached.ContainsKey(p.Id))) return cached;
        }

        _log.Info($"  rendering {presets.Count} sounds of {PresetRenderer.BankName(font, fontPath)} once, to learn how they sound…");
        var temp = Path.Combine(Path.GetTempPath(), "blooper-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var items = new List<(string, string, double?, double?)>();
            foreach (var preset in presets)
            {
                var wav = Path.Combine(temp, $"{preset.Bank}_{preset.Program}.wav");
                PresetRenderer.Render(font, preset, PresetRenderer.ReferenceNotes(preset), ReferenceSeconds, wav);
                items.Add((preset.Id, wav, null, null));
            }
            var embeddings = await EmbedAsync(items, ct);
            Directory.CreateDirectory(CacheDir);
            await File.WriteAllTextAsync(cache, JsonSerializer.Serialize(embeddings), ct);
            return embeddings;
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private async Task<Dictionary<string, float[]>> EmbedAsync(IReadOnlyList<(string Id, string Path, double? Start, double? End)> items, CancellationToken ct)
    {
        var temp = Path.Combine(Path.GetTempPath(), "blooper-embed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var job = Path.Combine(temp, "job.json");
            var output = Path.Combine(temp, "embeddings.json");
            await File.WriteAllTextAsync(job, JsonSerializer.Serialize(new
            {
                model = Model,
                items = items.Select(i => new { id = i.Id, path = i.Path, start = i.Start, end = i.End }),
            }), ct);
            await PythonEnvironment.RunScriptAsync("embed_audio.py", [job, output], _log, streamOutput: false, ct);
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(output, ct));
            return doc.RootElement.GetProperty("embeddings").EnumerateObject()
                .ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(v => v.GetSingle()).ToArray());
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
