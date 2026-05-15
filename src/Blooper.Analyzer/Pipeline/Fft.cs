namespace Blooper.Analyzer.Pipeline;

// In-place radix-2 Cooley-Tukey FFT. Length must be a positive power of two.
internal static class Fft
{
    public static void Transform(double[] real, double[] imag)
    {
        var n = real.Length;
        if (n == 0 || (n & (n - 1)) != 0)
            throw new ArgumentException("FFT length must be a positive power of two.", nameof(real));
        if (imag.Length != n)
            throw new ArgumentException("Real and imaginary arrays must have the same length.", nameof(imag));

        // Bit-reversal permutation.
        var j = 0;
        for (var i = 1; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imag[i], imag[j]) = (imag[j], imag[i]);
            }
        }

        for (var len = 2; len <= n; len <<= 1)
        {
            var half = len >> 1;
            var angle = -2.0 * Math.PI / len;
            var wStepReal = Math.Cos(angle);
            var wStepImag = Math.Sin(angle);
            for (var i = 0; i < n; i += len)
            {
                var wReal = 1.0;
                var wImag = 0.0;
                for (var k = 0; k < half; k++)
                {
                    var idx1 = i + k;
                    var idx2 = idx1 + half;
                    var tReal = wReal * real[idx2] - wImag * imag[idx2];
                    var tImag = wReal * imag[idx2] + wImag * real[idx2];
                    real[idx2] = real[idx1] - tReal;
                    imag[idx2] = imag[idx1] - tImag;
                    real[idx1] += tReal;
                    imag[idx1] += tImag;
                    var nextReal = wReal * wStepReal - wImag * wStepImag;
                    var nextImag = wReal * wStepImag + wImag * wStepReal;
                    wReal = nextReal;
                    wImag = nextImag;
                }
            }
        }
    }
}
