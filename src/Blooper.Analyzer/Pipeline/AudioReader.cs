using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

internal sealed record AudioBuffer(float[] Samples, int SampleRate)
{
    public double DurationSeconds => Samples.Length / (double)SampleRate;
}

internal static class AudioReader
{
    public static async Task<AudioBuffer> ReadMonoAsync(
        string path, int targetSampleRate, CancellationToken ct)
    {
        EnvironmentRefresh.RefreshPath();

        var psi = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v"); psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(path);
        psi.ArgumentList.Add("-ac"); psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-ar"); psi.ArgumentList.Add(targetSampleRate.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-f"); psi.ArgumentList.Add("f32le");
        psi.ArgumentList.Add("-");

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start ffmpeg.");

        using var pcm = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(pcm, ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await copy;
        await process.WaitForExitAsync(ct);
        var stderrText = await stderr;

        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"ffmpeg decode failed (exit {process.ExitCode}):{Environment.NewLine}{stderrText}");

        var bytes = pcm.ToArray();
        if (bytes.Length % 4 != 0)
            throw new InvalidOperationException(
                $"ffmpeg produced {bytes.Length} bytes, not a multiple of 4 (f32le).");

        var samples = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
        return new AudioBuffer(samples, targetSampleRate);
    }
}
