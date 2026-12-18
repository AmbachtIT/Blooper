using System.Text.Json;
using System.Text.Json.Serialization;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed record TranscriptWord(
    [property: JsonPropertyName("word")] string Word,
    [property: JsonPropertyName("start")] double Start,
    [property: JsonPropertyName("end")] double End,
    [property: JsonPropertyName("probability")] double Probability);

public sealed record TranscriptSegment(
    [property: JsonPropertyName("start")] double Start,
    [property: JsonPropertyName("end")] double End,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("words")] IReadOnlyList<TranscriptWord> Words);

/// <summary>Output of scripts/transcribe.py.</summary>
public sealed record Transcript(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("language")] string? Language,
    [property: JsonPropertyName("segments")] IReadOnlyList<TranscriptSegment> Segments)
{
    public IReadOnlyList<TranscriptWord> Words => Segments.SelectMany(s => s.Words).ToList();
}

/// <summary>
/// Speech recognition (OpenAI Whisper) on the separated vocal stem: either the whole
/// lyrics with word timing, or just the timing for an untimed lyrics file
/// (see <see cref="LyricsAligner"/>).
/// </summary>
public sealed class LyricsTranscriber
{
    /// <summary>large-v3-turbo: near large-v3 accuracy at a fraction of the cost.</summary>
    public const string DefaultModel = "turbo";

    // Transcribed lines are split where the singer pauses at least this long.
    public const double LineGapSeconds = 1.0;

    private readonly IConsoleLogger _log;

    public LyricsTranscriber(IConsoleLogger log)
    {
        _log = log;
    }

    public async Task<Transcript> TranscribeAsync(
        WaveFile vocals, string sidecarDir, string model = DefaultModel, string? language = null,
        CancellationToken ct = default)
    {
        var path = Path.Combine(sidecarDir, $"transcript-{model}{(language is null ? "" : "-" + language)}.json");
        if (File.Exists(path) && File.GetLastWriteTimeUtc(path) >= File.GetLastWriteTimeUtc(vocals.Path))
        {
            _log.Info($"Using cached transcript: {path}");
        }
        else
        {
            _log.Info($"Recognizing lyrics in the vocal stem (whisper {model})…");
            List<string> args = [vocals.Path, path, "--model", model, "--model-dir", PythonEnvironment.ModelDir];
            if (language is not null) args.AddRange(["--language", language]);
            await PythonEnvironment.RunScriptAsync("transcribe.py", args, _log, streamOutput: false, ct);
        }

        return JsonSerializer.Deserialize<Transcript>(await File.ReadAllTextAsync(path, ct))
            ?? throw new InvalidOperationException($"Unreadable transcript: {path}");
    }

    /// <summary>
    /// Lyrics from a transcript: one line per run of words without a pause of
    /// <see cref="LineGapSeconds"/> or more, and never across Whisper segments.
    /// Null when nothing was recognized (e.g. an instrumental).
    /// </summary>
    public static Lyrics? ToLyrics(Transcript transcript, string sourcePath, double lineGapSeconds = LineGapSeconds)
    {
        var lines = new List<LyricLine>();
        foreach (var segment in transcript.Segments)
        {
            var current = new List<TranscriptWord>();
            foreach (var w in segment.Words)
            {
                if (current.Count > 0 && w.Start - current[^1].End >= lineGapSeconds)
                {
                    lines.Add(ToLine(current));
                    current = [];
                }
                current.Add(w);
            }
            if (current.Count > 0) lines.Add(ToLine(current));
        }

        if (lines.Count == 0) return null;
        return new Lyrics(sourcePath, lines)
        {
            Origin = LyricsOrigin.Transcribed,
            RecognitionModel = transcript.Model,
            Language = transcript.Language,
        };
    }

    private static LyricLine ToLine(List<TranscriptWord> words)
        => new(
            string.Join(" ", words.Select(w => w.Word)),
            TimeSpan.FromSeconds(words[0].Start),
            TimeSpan.FromSeconds(words[^1].End))
        {
            Words = words.Select(w => new LyricWord(w.Word, TimeSpan.FromSeconds(w.Start), TimeSpan.FromSeconds(w.End))
            {
                Probability = w.Probability,
            }).ToList(),
        };
}
