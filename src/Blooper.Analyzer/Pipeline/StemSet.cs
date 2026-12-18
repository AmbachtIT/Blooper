using Blooper.Core;

namespace Blooper.Analyzer.Pipeline;

public sealed record StemSet(
    string Model,
    IReadOnlyDictionary<string, WaveFile> Stems,
    bool FromCache)
{
    /// <summary>
    /// Share of the instrumental's power that the instrument model left unassigned
    /// (from separation.json); null for stems separated before this was measured.
    /// </summary>
    public double? UnassignedRatio { get; init; }

    /// <summary>Same for the drum parts relative to the drum stem; null without drum parts.</summary>
    public double? DrumUnassignedRatio { get; init; }

    /// <summary>Stems carrying pitched content (for key and chords): bass, other, guitar, piano.</summary>
    public static readonly string[] HarmonicStemNames = ["bass", "other", "guitar", "piano"];

    /// <summary>True for sub-splits of the drum stem (drums_kick, ...).</summary>
    public static bool IsDrumPart(string stem) => stem.StartsWith("drums_", StringComparison.OrdinalIgnoreCase);

    public WaveFile Drums => Stems.TryGetValue("drums", out var w)
        ? w
        : throw new InvalidOperationException($"Model '{Model}' did not produce a 'drums' stem.");

    public WaveFile? Bass => Stems.GetValueOrDefault("bass");
    public WaveFile? Vocals => Stems.GetValueOrDefault("vocals");
    public WaveFile? Other => Stems.GetValueOrDefault("other");
}
