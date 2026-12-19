using System.Text.Json;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

/// <summary>
/// Beats and downbeats from beat_this (scripts/beats.py), run on the full mix.
/// Measures run from one downbeat to the next, so the grid follows tempo drift and
/// each measure carries its own BPM and beat count.
/// </summary>
public sealed class MeasureDetector
{
    private readonly IConsoleLogger _log;

    public MeasureDetector(IConsoleLogger log)
    {
        _log = log;
    }

    /// <summary>Path of the cached beat_this output for a sidecar directory.</summary>
    public static string BeatsJsonPath(string sidecarDir) => Path.Combine(sidecarDir, "beats.json");

    /// <summary>The placeholder grid used when no pulse is found (see <see cref="MeasureGrid.FreeTime"/>).</summary>
    public static string FreeTimeBeatsJsonPath(string sidecarDir) => Path.Combine(sidecarDir, "beats-free.json");

    /// <summary>The beats file the grid was built from: beats.json, or the free-time placeholder.</summary>
    public static string GridBeatsJsonPath(string sidecarDir, MeasureGrid grid)
        => grid.FreeTime ? FreeTimeBeatsJsonPath(sidecarDir) : BeatsJsonPath(sidecarDir);

    /// <summary>Fewer beats or downbeats than this means no usable pulse.</summary>
    internal const int MinBeats = 8;

    public async Task<MeasureGrid> DetectAsync(WaveFile mix, string sidecarDir, CancellationToken ct = default)
    {
        var beatsPath = BeatsJsonPath(sidecarDir);
        if (File.Exists(beatsPath) && File.GetLastWriteTimeUtc(beatsPath) >= File.GetLastWriteTimeUtc(mix.Path)
            && (await File.ReadAllTextAsync(beatsPath, ct)).Contains("\"beat_confidence\"", StringComparison.Ordinal))
        {
            _log.Info($"Using cached beats: {beatsPath}");
        }
        else
        {
            _log.Info($"Tracking beats and downbeats (beat_this) in {Path.GetFileName(mix.Path)}…");
            await PythonEnvironment.RunScriptAsync("beats.py", [mix.Path, beatsPath], _log, streamOutput: false, ct);
        }

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(beatsPath, ct));
        var beats = doc.RootElement.GetProperty("beats").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var downbeats = doc.RootElement.GetProperty("downbeats").EnumerateArray().Select(e => e.GetDouble()).ToArray();

        static double? Optional(JsonElement root, string name)
            => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        if (beats.Length < MinBeats || downbeats.Length < 2)
        {
            _log.Warn($"  no musical pulse found ({beats.Length} beats, {downbeats.Length} downbeats); " +
                      "using a fixed 60 BPM 4/4 grid as a placeholder (free time).");
            var (fixedBeats, fixedDownbeats) = FreeTimeBeats(mix.Duration.TotalSeconds);
            await File.WriteAllTextAsync(FreeTimeBeatsJsonPath(sidecarDir),
                JsonSerializer.Serialize(new { beats = fixedBeats, downbeats = fixedDownbeats }), ct);
            return BuildGrid(fixedBeats, fixedDownbeats, mix.Duration.TotalSeconds) with
            {
                FreeTime = true,
                BeatConfidence = 0,
                DownbeatConfidence = 0,
            };
        }

        var grid = BuildGrid(beats, downbeats, mix.Duration.TotalSeconds) with
        {
            BeatConfidence = Optional(doc.RootElement, "beat_confidence"),
            DownbeatConfidence = Optional(doc.RootElement, "downbeat_confidence"),
        };
        _log.Info($"  {beats.Length} beats, {downbeats.Length} downbeats, {grid.Measures.Count} measures " +
                  $"of {grid.BeatsPerMeasure} beats, median {grid.Bpm:F2} BPM " +
                  $"(range {grid.Measures.Min(m => m.Bpm):F1}-{grid.Measures.Max(m => m.Bpm):F1})");
        return grid;
    }

    /// <summary>
    /// Turns beat and downbeat times (seconds) into measures. Beats before the first
    /// downbeat (a pickup) belong to no measure. The final measure is kept only if it
    /// is complete, i.e. has the song's usual number of beats.
    /// </summary>
    /// <summary>One beat per second, a downbeat every four.</summary>
    internal static (double[] Beats, double[] Downbeats) FreeTimeBeats(double durationSeconds)
    {
        var beats = Enumerable.Range(0, Math.Max(2, (int)Math.Floor(durationSeconds))).Select(i => (double)i).ToArray();
        return (beats, beats.Where((_, i) => i % 4 == 0).ToArray());
    }

    internal static MeasureGrid BuildGrid(double[] beats, double[] downbeats, double durationSeconds)
    {
        if (beats.Length < 2)
            throw new InvalidOperationException("Too few beats detected to build measures.");

        // beat_this downbeats coincide with beats, but snap them to be sure.
        var downIdx = downbeats
            .Select(d => NearestIndex(beats, d))
            .Distinct()
            .Order()
            .ToList();
        if (downIdx.Count == 0) downIdx.Add(0);

        var beatsPerMeasure = ModeBeatsPerMeasure(downIdx, beats.Length);
        var assumedFourFour = false;

        // Without harmonic cues (e.g. a bare drum loop repeating every two beats) the
        // tracker can put a downbeat on every half bar. Popular music is overwhelmingly
        // 4/4, so read 1- or 2-beat "bars" as halves/quarters of a 4/4 bar.
        if (beatsPerMeasure is 1 or 2)
        {
            var stride = 4 / beatsPerMeasure;
            downIdx = downIdx.Where((_, i) => i % stride == 0).ToList();
            beatsPerMeasure = ModeBeatsPerMeasure(downIdx, beats.Length);
            assumedFourFour = true;
        }

        var medianPeriod = Median(Enumerable.Range(1, beats.Length - 1).Select(i => beats[i] - beats[i - 1]));

        var measures = new List<Measure>();
        for (var i = 0; i < downIdx.Count; i++)
        {
            var first = downIdx[i];
            var isLast = i + 1 == downIdx.Count;
            var nextFirst = isLast ? beats.Length : downIdx[i + 1];
            var beatCount = nextFirst - first;

            double end;
            if (!isLast)
            {
                end = beats[nextFirst];
            }
            else
            {
                if (beatCount < beatsPerMeasure) break; // incomplete trailing bar
                beatCount = beatsPerMeasure;
                end = Math.Min(durationSeconds, beats[first + beatCount - 1] + medianPeriod);
            }

            var start = beats[first];
            var measureBeats = Enumerable.Range(first, beatCount).Select(b => TimeSpan.FromSeconds(beats[b])).ToList();
            var bpm = 60.0 * beatCount / (end - start);
            measures.Add(new Measure(measures.Count, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), bpm)
            {
                Beats = measureBeats,
            });
        }

        if (measures.Count == 0)
            throw new InvalidOperationException("No complete measures found.");

        var bars = Enumerable.Range(0, Math.Max(0, downIdx.Count - 1)).Select(i => downIdx[i + 1] - downIdx[i]).ToList();
        return new MeasureGrid(
            Median(measures.Select(m => m.Bpm)),
            beatsPerMeasure,
            beats.Select(TimeSpan.FromSeconds).ToList(),
            measures)
        {
            BarConsistency = bars.Count == 0 ? 1.0 : bars.Count(b => b == beatsPerMeasure) / (double)bars.Count,
            AssumedFourFour = assumedFourFour,
        };
    }

    private static int ModeBeatsPerMeasure(IReadOnlyList<int> downIdx, int beatCount)
    {
        if (downIdx.Count < 2) return beatCount - downIdx[0];
        return Enumerable.Range(0, downIdx.Count - 1)
            .Select(i => downIdx[i + 1] - downIdx[i])
            .GroupBy(c => c)
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => g.Key)
            .First().Key;
    }

    private static int NearestIndex(double[] sorted, double value)
    {
        var i = Array.BinarySearch(sorted, value);
        if (i >= 0) return i;
        i = ~i;
        if (i == 0) return 0;
        if (i == sorted.Length) return sorted.Length - 1;
        return value - sorted[i - 1] <= sorted[i] - value ? i - 1 : i;
    }

    internal static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return 0;
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : 0.5 * (sorted[mid - 1] + sorted[mid]);
    }
}
