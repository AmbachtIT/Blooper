namespace Blooper.Core;

/// <summary>A chord held from Start to End. Label is e.g. "A", "F#m", or "N" (no chord).</summary>
public sealed record ChordSpan(TimeSpan Start, TimeSpan End, string Label);
