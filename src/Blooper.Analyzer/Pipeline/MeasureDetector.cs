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
        if (grid.FilledBeats > 0 || grid.SplitBars > 0 || grid.MergedBeats > 0 || grid.OffPhaseDownbeats > 0)
            _log.Info($"  put back {grid.FilledBeats} missed beats, removed {grid.MergedBeats} doubled beats and {grid.OffPhaseDownbeats} off-beat downbeats, split {grid.SplitBars} double-length bars");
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
        beats = MergeDoubledBeats(beats, out var mergedBeats);
        beats = FillMissedBeats(beats, out var filledBeats);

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

        var offPhase = 0;
        if (beatsPerMeasure >= 3) downIdx = DropOffPhaseDownbeats(downIdx, beatsPerMeasure, out offPhase);

        // A bar holding exactly two or more bars' worth of beats is that many bars: the tracker
        // ran at half tempo there (its beats refilled above), so its downbeats came every other bar.
        var splitBars = 0;
        if (beatsPerMeasure >= 2)
        {
            var split = new List<int>();
            for (var i = 0; i < downIdx.Count; i++)
            {
                split.Add(downIdx[i]);
                if (i + 1 == downIdx.Count) break;
                var count = downIdx[i + 1] - downIdx[i];
                if (count < 2 * beatsPerMeasure || count % beatsPerMeasure != 0) continue;
                for (var k = 1; k < count / beatsPerMeasure; k++) split.Add(downIdx[i] + k * beatsPerMeasure);
                splitBars++;
            }
            downIdx = split;
        }

        // A first "bar" of at most half a bar is a pickup with a downbeat on it (The Final
        // Countdown: two beats before the first real bar): like beats before the first downbeat,
        // it belongs to no bar.
        if (downIdx.Count >= 3 && downIdx[1] - downIdx[0] <= beatsPerMeasure / 2) downIdx.RemoveAt(0);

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
            FilledBeats = filledBeats,
            MergedBeats = mergedBeats,
            OffPhaseDownbeats = offPhase,
            SplitBars = splitBars,
        };
    }

    /// <summary>What a change of where bars start costs, in downbeats that must agree with it.</summary>
    internal const double PhaseSwitchCost = 3;

    /// <summary>
    /// Drops downbeats that fall off where bars start around them. A bar position is a beat index
    /// modulo the beats per bar; a Viterbi path through the downbeats keeps one position, scoring
    /// a point for each downbeat on it and moving to another only when at least
    /// <see cref="PhaseSwitchCost"/> more downbeats agree (a real shift, like an inserted 2/4 bar
    /// or a medley's join). A downbeat off the path goes, unless it is in a run of four downbeats
    /// at a regular spacing of 3 or more beats (a stretch in another meter). beat_this adds
    /// downbeats on other beats in busy stretches with even beats: Killer / Papa Was a Rolling
    /// Stone had 119 bars of 1-3 beats, with downbeats on three positions or every 2 beats. The
    /// bars left holding two or more bars are split afterwards.
    /// </summary>
    internal static List<int> DropOffPhaseDownbeats(List<int> downIdx, int beatsPerMeasure, out int dropped)
    {
        dropped = 0;
        var n = downIdx.Count;
        if (n < 3) return downIdx;
        var bpm = beatsPerMeasure;
        var score = new double[n, bpm];
        var from = new int[n, bpm];
        for (var p = 0; p < bpm; p++) score[0, p] = downIdx[0] % bpm == p ? 1 : 0;
        for (var i = 1; i < n; i++)
            for (var p = 0; p < bpm; p++)
            {
                var best = 0;
                var bestScore = double.MinValue;
                for (var q = 0; q < bpm; q++)
                {
                    var s = score[i - 1, q] - (q == p ? 0 : PhaseSwitchCost);
                    if (s > bestScore) { bestScore = s; best = q; }
                }
                score[i, p] = bestScore + (downIdx[i] % bpm == p ? 1 : 0);
                from[i, p] = best;
            }
        var phase = new int[n];
        for (var p = 1; p < bpm; p++) if (score[n - 1, p] > score[n - 1, phase[n - 1]]) phase[n - 1] = p;
        for (var i = n - 1; i > 0; i--) phase[i - 1] = from[i, phase[i]];

        var kept = new List<int>(n);
        for (var i = 0; i < n; i++)
        {
            if (downIdx[i] % bpm == phase[i] || InRegularMeter(downIdx, i)) kept.Add(downIdx[i]);
            else dropped++;
        }
        return kept;
    }

    /// <summary>Downbeat <paramref name="i"/> is in a run of four downbeats that come every k beats, k at least 3.</summary>
    private static bool InRegularMeter(List<int> downIdx, int i)
    {
        for (var start = Math.Max(0, i - 3); start <= i && start + 3 < downIdx.Count; start++)
        {
            var gap = downIdx[start + 1] - downIdx[start];
            if (gap >= 3 && downIdx[start + 2] - downIdx[start + 1] == gap && downIdx[start + 3] - downIdx[start + 2] == gap)
                return true;
        }
        return false;
    }

    /// <summary>Two beats closer than this share of the beat period are one beat counted twice.</summary>
    internal const double DoubledBeatShare = 0.4;

    /// <summary>
    /// Removes beats the tracker counted twice: of two beats closer than <see cref="DoubledBeatShare"/>
    /// of the song's beat period, the one that fits the beat grid worse (between the beats around
    /// them) goes. beat_this does this on sharp attacks: The Final Countdown has 31 pairs 80 ms
    /// apart, often each with a downbeat, which made 0.08 s bars and 5- to 7-beat bars. A downbeat
    /// on the removed beat snaps to the kept one.
    /// </summary>
    internal static double[] MergeDoubledBeats(double[] beats, out int merged)
    {
        merged = 0;
        if (beats.Length < 3) return beats;
        var period = Median(Enumerable.Range(1, beats.Length - 1).Select(i => beats[i] - beats[i - 1]));
        if (period <= 0) return beats;
        var list = beats.ToList();
        for (var i = 1; i < list.Count;)
        {
            if (list[i] - list[i - 1] >= DoubledBeatShare * period) { i++; continue; }
            var before = i >= 2 ? list[i - 2] : list[i - 1] - period;
            var after = i + 1 < list.Count ? list[i + 1] : list[i] + period;
            double Misfit(double t) => Math.Abs(t - before - period) + Math.Abs(after - t - period);
            list.RemoveAt(Misfit(list[i - 1]) <= Misfit(list[i]) ? i : i - 1);
            merged++;
        }
        return list.ToArray();
    }

    /// <summary>A gap this close to a whole number of beat periods (relative) counts as missed beats.</summary>
    internal const double MissedBeatTolerance = 0.12;

    /// <summary>
    /// Puts back beats the tracker skipped: where the gap between two beats is two to four times
    /// the song's beat period (median), within <see cref="MissedBeatTolerance"/>, the missing beats
    /// go in evenly. That covers a single missed beat and a stretch tracked at half tempo (beat_this
    /// does that in sparse passages: Nothing Compares 2 U, 88-148 s, with high confidence).
    /// </summary>
    internal static double[] FillMissedBeats(double[] beats, out int filled)
    {
        filled = 0;
        if (beats.Length < 3) return beats;
        var period = Median(Enumerable.Range(1, beats.Length - 1).Select(i => beats[i] - beats[i - 1]));
        if (period <= 0) return beats;
        var result = new List<double>(beats.Length) { beats[0] };
        for (var i = 1; i < beats.Length; i++)
        {
            var gap = beats[i] - beats[i - 1];
            var n = (int)Math.Round(gap / period);
            if (n is >= 2 and <= 4 && Math.Abs(gap / period - n) <= MissedBeatTolerance * n)
                for (var k = 1; k < n; k++)
                {
                    result.Add(beats[i - 1] + gap * k / n);
                    filled++;
                }
            result.Add(beats[i]);
        }
        return result.ToArray();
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
