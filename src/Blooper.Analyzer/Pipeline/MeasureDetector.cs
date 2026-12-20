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

    /// <summary><see cref="MinBeats"/>, for callers outside the analyzer.</summary>
    public const int MinBeatsForGrid = MinBeats;

    public async Task<MeasureGrid> DetectAsync(WaveFile mix, string sidecarDir, CancellationToken ct = default)
    {
        var beatsPath = BeatsJsonPath(sidecarDir);
        if (File.Exists(beatsPath) && File.GetLastWriteTimeUtc(beatsPath) >= File.GetLastWriteTimeUtc(mix.Path)
            && (await File.ReadAllTextAsync(beatsPath, ct)).Contains("\"beat_strengths\"", StringComparison.Ordinal))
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
        var strengths = doc.RootElement.TryGetProperty("beat_strengths", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().Select(e => e.GetDouble()).ToArray()
            : null;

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

        var grid = BuildGrid(beats, downbeats, mix.Duration.TotalSeconds, strengths) with
        {
            BeatConfidence = Optional(doc.RootElement, "beat_confidence"),
            DownbeatConfidence = Optional(doc.RootElement, "downbeat_confidence"),
        };
        if (grid.FilledBeats > 0 || grid.MergedBeats > 0 || grid.FoldedBeats > 0 || grid.RealignedBeats > 0 || grid.OffPhaseDownbeats > 0 || grid.AddedDownbeats > 0)
            _log.Info($"  put back {grid.FilledBeats} missed beats, removed {grid.MergedBeats} doubled beats and {grid.FoldedBeats} double-time beats, " +
                      $"moved {grid.RealignedBeats} off-beat beats onto the beat; " +
                      $"overruled {grid.OffPhaseDownbeats} downbeats off the bar start, added {grid.AddedDownbeats} bar starts");
        _log.Info($"  {beats.Length} beats, {downbeats.Length} downbeats, {grid.Measures.Count} measures " +
                  $"of {grid.BeatsPerMeasure} beats, median {grid.Bpm:F2} BPM " +
                  $"(range {grid.Measures.Min(m => m.Bpm):F1}-{grid.Measures.Max(m => m.Bpm):F1})");
        return grid;
    }

    /// <summary>One beat per second, a downbeat every four.</summary>
    internal static (double[] Beats, double[] Downbeats) FreeTimeBeats(double durationSeconds)
    {
        var beats = Enumerable.Range(0, Math.Max(2, (int)Math.Floor(durationSeconds))).Select(i => (double)i).ToArray();
        return (beats, beats.Where((_, i) => i % 4 == 0).ToArray());
    }

    /// <summary>
    /// Turns beat and downbeat times (seconds) into measures, after repairing the beats. Beats before
    /// the first bar are its pickup (<see cref="MeasureGrid.Pickup"/>) where the tracker is sure of them
    /// (<paramref name="beatStrengths"/>: its probability at each of <paramref name="beats"/>; without
    /// them every beat counts as sure). The final measure is kept only if it is complete, i.e. has the
    /// song's usual number of beats.
    /// </summary>
    public static MeasureGrid BuildGrid(double[] beats, double[] downbeats, double durationSeconds, double[]? beatStrengths = null)
    {
        if (beats.Length < 2)
            throw new InvalidOperationException("Too few beats detected to build measures.");
        var rawBeats = beats;
        beats = MergeDoubledBeats(beats, out var mergedBeats);
        beats = FoldDoubleTime(beats, downbeats, out var foldedBeats);
        beats = RealignOffBeatStretches(beats, out var realignedBeats);
        beats = FillMissedBeats(beats, out var filledBeats);

        // beat_this downbeats coincide with beats, but snap them to be sure (a downbeat on a beat
        // that was folded away goes to the nearest beat kept).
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
            beatsPerMeasure = 4;
            assumedFourFour = true;
        }

        var isDownbeat = new bool[beats.Length];
        foreach (var i in downIdx) isDownbeat[i] = true;
        var position = BarPositions(isDownbeat, beatsPerMeasure);
        var rawDownbeats = downIdx.Count;
        downIdx = Enumerable.Range(0, beats.Length).Where(i => position[i] == 0).ToList();
        var offPhase = Enumerable.Range(0, beats.Length).Count(i => isDownbeat[i] && position[i] != 0);
        var addedDownbeats = downIdx.Count - (rawDownbeats - offPhase);
        if (downIdx.Count == 0) downIdx.Add(0);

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

        var pickup = Pickup(beats, downIdx[0], beatsPerMeasure, medianPeriod, t => Strength(rawBeats, beatStrengths, t, medianPeriod));
        var bars = Enumerable.Range(0, Math.Max(0, downIdx.Count - 1)).Select(i => downIdx[i + 1] - downIdx[i]).ToList();
        return new MeasureGrid(
            Median(measures.Select(m => m.Bpm)),
            beatsPerMeasure,
            beats.Select(TimeSpan.FromSeconds).ToList(),
            measures)
        {
            BarConsistency = bars.Count == 0 ? 1.0 : bars.Count(b => b == beatsPerMeasure) / (double)bars.Count,
            Pickup = pickup,
            AssumedFourFour = assumedFourFour,
            FilledBeats = filledBeats,
            MergedBeats = mergedBeats,
            FoldedBeats = foldedBeats,
            RealignedBeats = realignedBeats,
            OffPhaseDownbeats = offPhase,
            AddedDownbeats = Math.Max(0, addedDownbeats),
        };
    }

    /// <summary>
    /// The beats right before the first bar, as a pickup measure (an upbeat: a song that starts on beat 4,
    /// or on 3 and 4): at most one beat less than a bar, going back from the first bar while the beats come
    /// at about the beat period (a beat after a long silence, or the tracker's stray beat in the noise
    /// before the music, is not a pickup). Null when there is none. Before, these beats belonged to no bar
    /// and the player showed nothing for them; with the old downbeat rules, a downbeat on them made the
    /// first bar a 5- or 6-beat bar instead.
    /// </summary>
    internal static Measure? Pickup(double[] beats, int firstBar, int beatsPerMeasure, double period, Func<double, double>? strength = null)
    {
        var first = firstBar;
        while (first > 0 && firstBar - first < beatsPerMeasure - 1)
        {
            var gap = beats[first] - beats[first - 1];
            if (gap < 0.6 * period || gap > 1.6 * period) break;
            if (strength is not null && strength(beats[first - 1]) < MinPickupStrength) break;
            first--;
        }
        if (first == firstBar) return null;
        var start = beats[first];
        var end = beats[firstBar];
        return new Measure(-1, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), 60.0 * (firstBar - first) / (end - start))
        {
            Beats = Enumerable.Range(first, firstBar - first).Select(b => TimeSpan.FromSeconds(beats[b])).ToList(),
            Pickup = true,
        };
    }

    /// <summary>
    /// How sure beat_this must be of a beat before the first bar for it to be a pickup. A sung or played
    /// upbeat is a clear beat (Something's beat 4, Penny Lane's "In": 0.99); a chord ringing before the
    /// first bar is not (A Hard Day's Night's opening chord: three beats at 0.50-0.68; The Long and
    /// Winding Road: 0.53).
    /// </summary>
    internal const double MinPickupStrength = 0.8;

    /// <summary>
    /// The tracker's probability at a beat: that of its own beat within a fifth of a beat of it, 0 for a
    /// beat the repair put in or moved (filled, realigned), 1 when the probabilities are not known.
    /// </summary>
    private static double Strength(double[] rawBeats, double[]? strengths, double t, double period)
    {
        if (strengths is null || strengths.Length != rawBeats.Length) return 1;
        var i = NearestIndex(rawBeats, t);
        return Math.Abs(rawBeats[i] - t) <= 0.2 * period ? strengths[i] : 0;
    }

    /// <summary>What one bar of another length than the meter costs, in downbeats that must agree with it.</summary>
    internal const double IrregularBarCost = 8;

    /// <summary>What a change of meter costs (on top of the bars of the new meter fitting the downbeats).</summary>
    internal const double MeterChangeCost = 24;

    /// <summary>What a beat at the start of a bar without a downbeat from the tracker costs.</summary>
    internal const double MissedDownbeatCost = 0.5;

    /// <summary>The meters a song can move to for a while besides its own.</summary>
    private static readonly int[] OtherMeters = [3, 4, 5, 6, 7];

    /// <summary>
    /// Where in its bar each beat falls (0 = the first beat of a bar). A Viterbi path through every
    /// beat: from one beat to the next the position goes up by one, back to 0 after the last beat of
    /// the bar, at no cost; a bar of another length costs <see cref="IrregularBarCost"/>, and moving
    /// to another meter (3 to 7 beats, for a stretch) <see cref="MeterChangeCost"/>. A downbeat from
    /// the tracker scores a point at position 0 and loses one elsewhere; position 0 without one costs
    /// <see cref="MissedDownbeatCost"/>. So a single stray downbeat, or a few, no longer make a bar of
    /// 2, 3 or 5 beats in a 4/4 song (beat_this puts one off the bar start now and then, and shifts
    /// its downbeats for a few bars in busy passages), while an inserted 2/4 bar or a stretch in 3/4
    /// stays where the downbeats keep agreeing with it. Another meter is open only where the tracker's
    /// downbeats come at its spacing at least four times in a row: where beat_this marks every beat or
    /// every other beat as a downbeat (U2's I Still Haven't Found What I'm Looking For, from 3:05), those
    /// fit a short bar better than the song's own, and the path took a minute of 3/4.
    /// </summary>
    internal static int[] BarPositions(bool[] isDownbeat, int beatsPerMeasure)
    {
        var meters = OtherMeters.Append(beatsPerMeasure).Distinct().Order().ToArray();
        var states = meters.SelectMany(m => Enumerable.Range(0, m).Select(k => (Meter: m, Pos: k))).ToArray();
        var s = states.Length;
        var n = isDownbeat.Length;
        if (n == 0) return [];

        // open[m][i]: beat i lies in a run of four or more downbeats m beats apart (for the song's own meter: everywhere)
        var downs = Enumerable.Range(0, n).Where(i => isDownbeat[i]).ToList();
        var open = meters.ToDictionary(m => m, m => new bool[n]);
        Array.Fill(open[beatsPerMeasure], true);
        foreach (var m in meters.Where(m => m != beatsPerMeasure))
            for (var a = 0; a + 3 < downs.Count; a++)
            {
                var b = a;
                while (b + 1 < downs.Count && downs[b + 1] - downs[b] == m) b++;
                if (b - a < 3) continue;
                for (var i = downs[a]; i < Math.Min(n, downs[b] + m); i++) open[m][i] = true;
                a = b - 1;
            }

        // on a tie (a downbeat on every other beat of a 4/4 song) the earlier downbeats win, by a hair
        double Emission(int beat, int pos) => isDownbeat[beat]
            ? (pos == 0 ? 1 + 1e-3 * (n - beat) / n : -1)
            : (pos == 0 ? -MissedDownbeatCost : 0);

        double Transition(int from, int to)
        {
            var (m, k) = states[from];
            var (m2, k2) = states[to];
            var natural = m2 == m ? k2 == (k + 1) % m : k == m - 1 && k2 == 0;
            if (natural) return m2 == m ? 0 : -MeterChangeCost;
            return -IrregularBarCost - (m2 == m ? 0 : MeterChangeCost);
        }

        var trans = new double[s, s];
        for (var a = 0; a < s; a++)
            for (var b = 0; b < s; b++)
                trans[a, b] = Transition(a, b);

        var score = new double[s];
        var back = new int[n, s];
        // the song starts anywhere in a bar of its own meter (a pickup); other meters only later
        for (var a = 0; a < s; a++)
            score[a] = states[a].Meter == beatsPerMeasure ? Emission(0, states[a].Pos) : double.NegativeInfinity;
        var next = new double[s];
        for (var i = 1; i < n; i++)
        {
            for (var b = 0; b < s; b++)
            {
                if (!open[states[b].Meter][i])
                {
                    next[b] = double.NegativeInfinity;
                    back[i, b] = 0;
                    continue;
                }
                var best = 0;
                var bestScore = double.NegativeInfinity;
                for (var a = 0; a < s; a++)
                {
                    var v = score[a] + trans[a, b];
                    if (v > bestScore) { bestScore = v; best = a; }
                }
                next[b] = bestScore + Emission(i, states[b].Pos);
                back[i, b] = best;
            }
            (score, next) = (next, score);
        }

        var state = 0;
        for (var a = 1; a < s; a++) if (score[a] > score[state]) state = a;
        var position = new int[n];
        for (var i = n - 1; i >= 0; i--)
        {
            position[i] = states[state].Pos;
            if (i > 0) state = back[i, state];
        }
        return position;
    }

    /// <summary>What a beat costs that is a factor of two off the beat period (log2 of the ratio, squared).</summary>
    internal const double TempoDeviationCost = 1;

    /// <summary>The longest stretch of beats, in beats, that <see cref="RealignOffBeatStretches"/> moves.</summary>
    internal const int MaxOffBeatStretch = 16;

    /// <summary>
    /// Moves stretches the tracker followed on the off-beat back onto the beat: coming out of a
    /// double-time passage, beat_this sometimes carries on half a beat out of phase and comes back a
    /// few bars later, which leaves a gap of half a beat at one end of the stretch and one of one and
    /// a half at the other (Snap's The Power, 134.8 and 136.8 s), and those bars 12% shorter or longer
    /// than the ones around them. A stretch of at most <see cref="MaxOffBeatStretch"/> beats between
    /// such a pair of gaps, with regular beats inside, moves by half a beat so that both gaps become
    /// one beat. Runs after <see cref="FoldDoubleTime"/>, on its beats.
    /// </summary>
    internal static double[] RealignOffBeatStretches(double[] beats, out int moved)
    {
        moved = 0;
        var n = beats.Length;
        if (n < 4) return beats;
        var period = Median(Enumerable.Range(1, n - 1).Select(i => beats[i] - beats[i - 1]));
        if (period <= 0) return beats;
        var result = (double[])beats.Clone();
        bool Half(double gap) => gap >= 0.35 * period && gap <= 0.65 * period;
        bool OneAndAHalf(double gap) => gap >= 1.35 * period && gap <= 1.65 * period;
        bool Regular(double gap) => gap > 0.8 * period && gap < 1.25 * period;

        // gap g = result[g + 1] - result[g]
        for (var g = 0; g + 1 < n; g++)
        {
            var first = result[g + 1] - result[g];
            var half = Half(first);
            if (!half && !OneAndAHalf(first)) continue;
            for (var h = g + 1; h + 1 < n && h - g <= MaxOffBeatStretch; h++)
            {
                var gap = result[h + 1] - result[h];
                if (half ? OneAndAHalf(gap) : Half(gap))
                {
                    // beats g+1..h are the stretch: a half gap before it means it is half a beat early
                    var shift = (half ? 0.5 : -0.5) * period;
                    for (var k = g + 1; k <= h; k++) result[k] += shift;
                    moved += h - g;
                    g = h;
                    break;
                }
                if (!Regular(gap)) break;
            }
        }
        return result;
    }

    /// <summary>The score of each beat kept (so a regular stretch keeps all its beats).</summary>
    internal const double BeatReward = 1;

    /// <summary>The extra score of a beat the tracker marked as a downbeat (so the beats kept are on the bar).</summary>
    internal const double DownbeatReward = 0.5;

    /// <summary>
    /// Takes out beats the tracker added at double time: beat_this switches between the beat and
    /// twice the beat for some bars in many songs (Snap's The Power: 271 of 746 beats 0.28 s apart in
    /// a 0.54 s song, in stretches of a few bars), while its downbeats stay a bar apart; the bars of
    /// eight short beats were then split into two bars at double tempo. Dynamic programming chooses the
    /// beats that keep closest to the song's beat period: each beat kept scores
    /// <see cref="BeatReward"/> (and <see cref="DownbeatReward"/> more on a downbeat), each gap costs
    /// <see cref="TempoDeviationCost"/> times log2(gap / period) squared, so a regular stretch keeps
    /// all its beats (dropping one leaves a gap of two periods) and a double-time stretch keeps every
    /// other one. The period is the median gap, or twice it when the downbeats hold about eight of
    /// those (the tracker ran at double time for most of the song). A real change of tempo by less
    /// than a third keeps its beats.
    /// </summary>
    internal static double[] FoldDoubleTime(double[] beats, double[] downbeats, out int folded)
    {
        folded = 0;
        var n = beats.Length;
        if (n < 4) return beats;
        var period = Median(Enumerable.Range(1, n - 1).Select(i => beats[i] - beats[i - 1]));
        if (period <= 0) return beats;
        if (downbeats.Length >= 2)
        {
            var bar = Median(Enumerable.Range(1, downbeats.Length - 1).Select(i => downbeats[i] - downbeats[i - 1]));
            if (bar / period >= 6.5 && bar / (2 * period) <= 4.5) period *= 2;
        }

        var isDown = new bool[n];
        foreach (var d in downbeats)
        {
            var i = NearestIndex(beats, d);
            if (Math.Abs(beats[i] - d) < 0.25 * period) isDown[i] = true;
        }

        double Cost(double gap)
        {
            var r = Math.Log2(gap / period);
            return TempoDeviationCost * r * r;
        }

        var best = new double[n];
        var from = new int[n];
        for (var j = 0; j < n; j++)
        {
            var reward = BeatReward + (isDown[j] ? DownbeatReward : 0);
            // the path starts on one of the first beats (the first, or the one after it at double time)
            best[j] = beats[j] - beats[0] < 0.75 * period ? reward : double.NegativeInfinity;
            from[j] = -1;
            for (var i = j - 1; i >= 0; i--)
            {
                var gap = beats[j] - beats[i];
                if (gap > 2.6 * period && i < j - 1) break;
                if (double.IsNegativeInfinity(best[i])) continue;
                // across a break in the music (no beats for a while) the gap costs no more than a missed beat
                var v = best[i] + reward - Math.Min(Cost(gap), gap > 2.6 * period ? TempoDeviationCost : double.MaxValue);
                if (v > best[j]) { best[j] = v; from[j] = i; }
            }
        }

        var end = -1;
        for (var j = n - 1; j >= 0 && beats[n - 1] - beats[j] < 0.75 * period; j--)
            if (end < 0 || best[j] > best[end]) end = j;
        var kept = new List<double>();
        for (var j = end; j >= 0; j = from[j]) kept.Add(beats[j]);
        kept.Reverse();
        folded = n - kept.Count;
        return kept.ToArray();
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
