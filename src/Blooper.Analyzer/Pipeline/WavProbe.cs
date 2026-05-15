using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public static class WavProbe
{
    public static async Task<WaveFile> ProbeAsync(string path, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(
            "ffprobe",
            [
                "-v", "error",
                "-select_streams", "a:0",
                "-show_entries", "stream=sample_rate,channels:format=duration",
                "-of", "json",
                path,
            ],
            ct: ct);

        if (!result.Succeeded)
            throw new InvalidOperationException(
                $"ffprobe failed for {path} (exit {result.ExitCode}):{Environment.NewLine}{result.Stderr}");

        var probe = JsonSerializer.Deserialize<FfprobeOutput>(result.Stdout)
            ?? throw new InvalidOperationException(
                $"Unparseable ffprobe output:{Environment.NewLine}{result.Stdout}");

        var stream = probe.Streams.FirstOrDefault()
            ?? throw new InvalidOperationException($"No audio stream found in {path}.");

        var sampleRate = int.Parse(stream.SampleRate, CultureInfo.InvariantCulture);
        var duration = TimeSpan.FromSeconds(
            double.Parse(probe.Format.Duration, CultureInfo.InvariantCulture));

        return new WaveFile(path, sampleRate, stream.Channels, duration);
    }

    private sealed record FfprobeOutput(
        [property: JsonPropertyName("streams")] List<FfprobeStream> Streams,
        [property: JsonPropertyName("format")] FfprobeFormat Format);

    private sealed record FfprobeStream(
        [property: JsonPropertyName("sample_rate")] string SampleRate,
        [property: JsonPropertyName("channels")] int Channels);

    private sealed record FfprobeFormat(
        [property: JsonPropertyName("duration")] string Duration);
}
