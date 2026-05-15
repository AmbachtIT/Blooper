using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

public sealed record StemSet(
    string Model,
    IReadOnlyDictionary<string, WaveFile> Stems,
    bool FromCache)
{
    public WaveFile Drums => Stems.TryGetValue("drums", out var w)
        ? w
        : throw new InvalidOperationException($"Model '{Model}' did not produce a 'drums' stem.");

    public WaveFile? Bass => Stems.GetValueOrDefault("bass");
    public WaveFile? Vocals => Stems.GetValueOrDefault("vocals");
    public WaveFile? Other => Stems.GetValueOrDefault("other");
}
