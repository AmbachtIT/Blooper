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

        double bestScore = double.NegativeInfinity;
        var bestLag = minLag;
        for (var lag = minLag; lag <= maxLag; lag++)
        {
            double sum = 0;
            for (var i = 0; i + lag < onsetStrength.Length; i++)
                sum += onsetStrength[i] * onsetStrength[i + lag];
            if (sum > bestScore)
            {
                bestScore = sum;
                bestLag = lag;
            }
        }
        return 60.0 * onsetRate / bestLag;
    }

    internal static double EstimatePhase(float[] onsetStrength, double onsetRate, double beatPeriod)
    {
        var periodHops = (int)Math.Round(beatPeriod * onsetRate);
        if (periodHops <= 0) return 0.0;

        double bestScore = double.NegativeInfinity;
        var bestOffset = 0;
        for (var offset = 0; offset < periodHops; offset++)
        {
            double sum = 0;
            for (var i = offset; i < onsetStrength.Length; i += periodHops)
                sum += onsetStrength[i];
            if (sum > bestScore)
            {
                bestScore = sum;
                bestOffset = offset;
            }
        }
        return bestOffset / onsetRate;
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
