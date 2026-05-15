using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed class MeasureDetector
{
    public const int DefaultBeatsPerMeasure = 4;
    public const int AnalysisSampleRate = 44100;
    public const int FrameSize = 1024;
    public const int HopSize = 512;
    public const double MinBpm = 60.0;
    public const double MaxBpm = 200.0;

    // Tempo prior: log-normal centered at 120 BPM. Sigma in log-space; 0.7 gives ~50%
    // penalty at half/double tempo (60 or 240) while leaving 90-160 nearly unweighted.
    private const double TempoPriorCenter = 120.0;
    private const double TempoPriorLogSigma = 0.7;

    // Phase bias: how much weight to subtract per unit of phase offset within one beat
    // period. Small bias so it only breaks near-ties, doesn't override clearer alignments.
    private const double PhaseEarlyBias = 0.1;

    private readonly IConsoleLogger _log;

    public MeasureDetector(IConsoleLogger log)
    {
        _log = log;
        EnvironmentRefresh.RefreshPath();
    }

    public async Task<MeasureGrid> DetectAsync(
        WaveFile drumStem,
        int beatsPerMeasure = DefaultBeatsPerMeasure,
        CancellationToken ct = default)
    {
        if (beatsPerMeasure < 1) throw new ArgumentOutOfRangeException(nameof(beatsPerMeasure));

        _log.Info($"Detecting measures in {Path.GetFileName(drumStem.Path)}…");

        var audio = await AudioReader.ReadMonoAsync(drumStem.Path, AnalysisSampleRate, ct);
        var onset = ComputeOnsetStrength(audio.Samples);
        if (onset.Length < 4)
            throw new InvalidOperationException(
                "Drum stem is too short for measure detection.");

        var onsetRate = (double)AnalysisSampleRate / HopSize; // hops/sec
        var bpm = EstimateTempo(onset, onsetRate);
        var beatPeriod = 60.0 / bpm;
        var phase = EstimatePhase(onset, onsetRate, beatPeriod);

        var beats = BuildBeats(phase, beatPeriod, audio.DurationSeconds);
        var measures = BuildMeasures(beats, beatsPerMeasure, bpm, audio.DurationSeconds);

        _log.Info($"  tempo: {bpm:F2} BPM, {beats.Count} beats, {measures.Count} measures (phase {phase * 1000:F1} ms)");
        return new MeasureGrid(bpm, beatsPerMeasure, beats, measures);
    }

    internal static float[] ComputeOnsetStrength(float[] samples)
    {
        if (samples.Length < FrameSize + HopSize) return [];

        var frames = (samples.Length - FrameSize) / HopSize + 1;
        var logEnergy = new float[frames];
        for (var i = 0; i < frames; i++)
        {
            var start = i * HopSize;
            float sum = 0f;
            for (var j = 0; j < FrameSize; j++)
            {
                var s = samples[start + j];
                sum += s * s;
            }
            logEnergy[i] = MathF.Log(sum + 1e-9f);
        }

        // Half-wave rectified first difference: positive energy jumps mark onsets.
        var onset = new float[frames];
        for (var i = 1; i < frames; i++)
        {
            var diff = logEnergy[i] - logEnergy[i - 1];
            onset[i] = diff > 0 ? diff : 0;
        }
        return onset;
    }

    internal static double EstimateTempo(float[] onsetStrength, double onsetRate)
    {
        var minLag = (int)Math.Floor(60.0 / MaxBpm * onsetRate);
        var maxLag = (int)Math.Ceiling(60.0 / MinBpm * onsetRate);
        if (minLag < 1) minLag = 1;
        if (maxLag >= onsetStrength.Length) maxLag = onsetStrength.Length - 1;
        if (maxLag <= minLag)
            throw new InvalidOperationException("Onset envelope too short to estimate tempo.");

        var scoreCount = maxLag - minLag + 1;
        var scores = new double[scoreCount];
        for (var lag = minLag; lag <= maxLag; lag++)
        {
            double sum = 0;
            for (var i = 0; i + lag < onsetStrength.Length; i++)
                sum += onsetStrength[i] * onsetStrength[i + lag];

            scores[lag - minLag] = sum * TempoPrior(60.0 * onsetRate / lag);
        }

        var bestIdx = ArgMax(scores);
        var fractionalLag = (minLag + bestIdx) + ParabolicOffset(scores, bestIdx);
        return 60.0 * onsetRate / fractionalLag;
    }

    private static double TempoPrior(double bpm)
    {
        var logRatio = Math.Log(bpm / TempoPriorCenter);
        return Math.Exp(-0.5 * logRatio * logRatio / (TempoPriorLogSigma * TempoPriorLogSigma));
    }

    internal static double EstimatePhase(float[] onsetStrength, double onsetRate, double beatPeriod)
    {
        var periodHops = (int)Math.Round(beatPeriod * onsetRate);
        if (periodHops <= 0) return 0.0;

        var scores = new double[periodHops];
        for (var offset = 0; offset < periodHops; offset++)
        {
            double sum = 0;
            for (var i = offset; i < onsetStrength.Length; i += periodHops)
                sum += onsetStrength[i];

            var bias = 1.0 - PhaseEarlyBias * (offset / (double)periodHops);
            scores[offset] = sum * bias;
        }

        var bestOffset = ArgMax(scores);
        var fractionalOffset = bestOffset + ParabolicOffsetWrapped(scores, bestOffset);
        return fractionalOffset / onsetRate;
    }

    private static int ArgMax(double[] scores)
    {
        var bestIdx = 0;
        for (var i = 1; i < scores.Length; i++)
            if (scores[i] > scores[bestIdx]) bestIdx = i;
        return bestIdx;
    }

    // Parabolic interpolation through (idx-1, idx, idx+1). Returns 0 at array bounds.
    // The vertex of y = a x^2 + b x + c through (-1, y_), (0, y0), (+1, y+) is at
    //   x_vertex = (y_ - y+) / (2 (y_ - 2 y0 + y+))
    // which sits in [-0.5, 0.5] when y0 is a local maximum.
    private static double ParabolicOffset(double[] scores, int idx)
    {
        if (idx <= 0 || idx >= scores.Length - 1) return 0.0;
        return SafeVertex(scores[idx - 1], scores[idx], scores[idx + 1]);
    }

    private static double ParabolicOffsetWrapped(double[] scores, int idx)
    {
        if (scores.Length < 3) return 0.0;
        var prev = idx == 0 ? scores.Length - 1 : idx - 1;
        var next = (idx + 1) % scores.Length;
        return SafeVertex(scores[prev], scores[idx], scores[next]);
    }

    private static double SafeVertex(double yMinus, double y0, double yPlus)
    {
        var denom = yMinus - 2 * y0 + yPlus;
        if (Math.Abs(denom) < 1e-12) return 0.0;
        var offset = 0.5 * (yMinus - yPlus) / denom;
        return Math.Clamp(offset, -1.0, 1.0);
    }

    private static List<TimeSpan> BuildBeats(double phase, double beatPeriod, double durationSeconds)
    {
        var beats = new List<TimeSpan>();
        for (var t = phase; t < durationSeconds; t += beatPeriod)
            beats.Add(TimeSpan.FromSeconds(t));
        return beats;
    }

    private static List<Measure> BuildMeasures(
        IReadOnlyList<TimeSpan> beats, int beatsPerMeasure, double bpm, double durationSeconds)
    {
        var measures = new List<Measure>();
        for (var i = 0; i + beatsPerMeasure <= beats.Count; i += beatsPerMeasure)
        {
            var start = beats[i];
            var endIndex = i + beatsPerMeasure;
            var end = endIndex < beats.Count
                ? beats[endIndex]
                : TimeSpan.FromSeconds(durationSeconds);
            measures.Add(new Measure(measures.Count, start, end, bpm));
        }
        return measures;
    }
}
