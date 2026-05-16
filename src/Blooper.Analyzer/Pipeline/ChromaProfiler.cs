namespace Blooper.Analyzer.Pipeline;

internal static class ChromaProfiler
{
    private const double MinFrequency = 27.5;     // A0
    private const double MaxFrequency = 5000.0;   // ~D#8; well within musical range
    private const double ReferenceFrequency = 440.0; // A4

    public static double[] Profile(
        float[] samples,
        int sampleRate,
        int fftSize = 4096,
        int hopSize = 1024)
    {
        if (samples.Length < fftSize) return new double[12];

        var window = HannWindow(fftSize);
        var real = new double[fftSize];
        var imag = new double[fftSize];
        var chroma = new double[12];
        var frameCount = 0;

        // Precompute pitch class for each FFT bin (k = 1 .. N/2-1).
        var binPc = new int[fftSize / 2];
        for (var k = 1; k < fftSize / 2; k++)
        {
            var freq = k * (double)sampleRate / fftSize;
            if (freq < MinFrequency || freq > MaxFrequency)
            {
                binPc[k] = -1;
                continue;
            }
            var midi = 69.0 + 12.0 * Math.Log2(freq / ReferenceFrequency);
            var pc = ((int)Math.Round(midi)) % 12;
            if (pc < 0) pc += 12;
            binPc[k] = pc;
        }

        for (var offset = 0; offset + fftSize <= samples.Length; offset += hopSize)
        {
            for (var i = 0; i < fftSize; i++)
            {
                real[i] = samples[offset + i] * window[i];
                imag[i] = 0.0;
            }
            Fft.Transform(real, imag);

            for (var k = 1; k < fftSize / 2; k++)
            {
                var pc = binPc[k];
                if (pc < 0) continue;
                var mag = Math.Sqrt(real[k] * real[k] + imag[k] * imag[k]);
                chroma[pc] += mag;
            }
            frameCount++;
        }

        if (frameCount > 0)
        {
            for (var i = 0; i < 12; i++) chroma[i] /= frameCount;
        }
        return chroma;
    }

    private static double[] HannWindow(int size)
    {
        var w = new double[size];
        var denom = size - 1;
        for (var i = 0; i < size; i++)
            w[i] = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / denom);
        return w;
    }
}
