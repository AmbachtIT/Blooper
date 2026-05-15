using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed class MeasureFingerprinter
{
    public const int FrameSize = 1024;
    public const int HopSize = 512;
    public const int NumMelBands = 13;
    public const double MinHz = 100.0;
    public const double MaxHz = 8000.0;

    // Feature vector: linear mel-band energies, L2-normalized. Linear (not log) so
    // bands sit on the same positive scale and cosine on the raw vector is meaningful
    // without z-score normalization (which amplifies tiny per-measure variations on
    // short songs and creates false chapter splits). Spectral centroid omitted in v1
    // because its kHz scale dominates the cosine; revisit when we have more features.
    public int FeatureCount => NumMelBands;

    private readonly IConsoleLogger _log;

    public MeasureFingerprinter(IConsoleLogger log)
    {
        _log = log;
        EnvironmentRefresh.RefreshPath();
    }

    public async Task<IReadOnlyList<MeasureFingerprint>> FingerprintAsync(
        WaveFile audio,
        IReadOnlyList<Measure> measures,
        CancellationToken ct = default)
    {
        if (measures.Count == 0) return [];

        _log.Info($"Fingerprinting {measures.Count} measures from {Path.GetFileName(audio.Path)}…");
        var buffer = await AudioReader.ReadMonoAsync(audio.Path, MeasureDetector.AnalysisSampleRate, ct);
        var window = HannWindow(FrameSize);
        var binEdges = ComputeMelBinEdges(NumMelBands + 2, MinHz, MaxHz, MeasureDetector.AnalysisSampleRate, FrameSize);

        var results = new List<MeasureFingerprint>(measures.Count);
        foreach (var measure in measures)
        {
            var start = (int)Math.Floor(measure.Start.TotalSeconds * MeasureDetector.AnalysisSampleRate);
            var end = (int)Math.Min(buffer.Samples.Length,
                Math.Ceiling(measure.End.TotalSeconds * MeasureDetector.AnalysisSampleRate));
            var features = ExtractFeatures(buffer.Samples, start, end, window, binEdges);
            results.Add(new MeasureFingerprint(measure.Index, features));
        }
        return results;
    }

    internal static double[] ExtractFeatures(
        float[] samples, int start, int end, double[] window, double[] binEdges)
    {
        var spectrum = new double[FrameSize / 2 + 1];
        var real = new double[FrameSize];
        var imag = new double[FrameSize];
        var frameCount = 0;

        for (var f = start; f + FrameSize <= end; f += HopSize)
        {
            for (var i = 0; i < FrameSize; i++)
            {
                real[i] = samples[f + i] * window[i];
                imag[i] = 0;
            }
            Fft.Transform(real, imag);
            for (var k = 0; k < spectrum.Length; k++)
                spectrum[k] += Math.Sqrt(real[k] * real[k] + imag[k] * imag[k]);
            frameCount++;
        }

        if (frameCount > 0)
            for (var k = 0; k < spectrum.Length; k++) spectrum[k] /= frameCount;

        var features = new double[NumMelBands];
        for (var b = 0; b < NumMelBands; b++)
        {
            var lo = binEdges[b];
            var mid = binEdges[b + 1];
            var hi = binEdges[b + 2];
            double bandEnergy = 0;
            for (var k = 0; k < spectrum.Length; k++)
            {
                if (k <= lo || k >= hi) continue;
                var weight = k <= mid ? (k - lo) / (mid - lo) : (hi - k) / (hi - mid);
                bandEnergy += spectrum[k] * weight;
            }
            features[b] = bandEnergy;
        }

        // L2-normalize so cosine distance reduces to a dot product and the absolute
        // gain of the measure doesn't affect similarity.
        double norm = 0;
        for (var b = 0; b < NumMelBands; b++) norm += features[b] * features[b];
        norm = Math.Sqrt(norm);
        if (norm > 1e-12)
            for (var b = 0; b < NumMelBands; b++) features[b] /= norm;

        return features;
    }

    internal static double[] HannWindow(int n)
    {
        var w = new double[n];
        for (var i = 0; i < n; i++)
            w[i] = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (n - 1)));
        return w;
    }

    internal static double[] ComputeMelBinEdges(int numEdges, double minHz, double maxHz, int sampleRate, int frameSize)
    {
        var minMel = HzToMel(minHz);
        var maxMel = HzToMel(maxHz);
        var edges = new double[numEdges];
        for (var i = 0; i < numEdges; i++)
        {
            var mel = minMel + (maxMel - minMel) * i / (numEdges - 1);
            var hz = MelToHz(mel);
            edges[i] = hz * frameSize / sampleRate;
        }
        return edges;
    }

    private static double HzToMel(double hz) => 2595.0 * Math.Log10(1.0 + hz / 700.0);
    private static double MelToHz(double mel) => 700.0 * (Math.Pow(10.0, mel / 2595.0) - 1.0);
}
