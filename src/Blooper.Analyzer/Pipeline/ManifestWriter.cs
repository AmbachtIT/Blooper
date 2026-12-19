using System.Text.Json;
using Blooper.Core;
using Blooper.Tools;

namespace Blooper.Analyzer.Pipeline;

public sealed class ManifestWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    private readonly IConsoleLogger _log;

    public ManifestWriter(IConsoleLogger log)
    {
        _log = log;
    }

    public async Task WriteAsync(AnalysisManifest manifest, string path, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, ct);

        _log.Info($"Wrote manifest: {path}");
    }

    /// <summary>Writes the manifest as JSON to a stream (as <see cref="WriteAsync"/> does to a file).</summary>
    public static Task SerializeAsync(AnalysisManifest manifest, Stream stream, CancellationToken ct = default)
        => JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, ct);

    /// <summary>Reads a manifest from a stream.</summary>
    public static async Task<AnalysisManifest> DeserializeAsync(Stream stream, CancellationToken ct = default)
        => await JsonSerializer.DeserializeAsync<AnalysisManifest>(stream, JsonOptions, ct)
           ?? throw new InvalidDataException("analysis deserialized to null");

    public static async Task<AnalysisManifest> ReadAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<AnalysisManifest>(stream, JsonOptions, ct)
            ?? throw new InvalidOperationException($"Manifest at {path} deserialized to null.");
    }
}
