namespace Blooper.Core;

public sealed record Track(
    string Stem,
    WaveFile Wave)
{
    /// <summary>
    /// Loudest 50 ms window of this track relative to the loudest window of the mix over
    /// the same span, in dB (0 = as loud as the mix). Null for derived tracks.
    /// </summary>
    public double? LevelDb { get; init; }

    /// <summary>Seconds this track is within 30 dB of the mix's loudest window (null for derived tracks).</summary>
    public double? ActiveSeconds { get; init; }
}
