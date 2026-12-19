namespace Blooper.Core;

/// <summary>
/// A SoundFont preset that sounds like a stem in a chapter: its General MIDI bank and program, and
/// how close it sounds (cosine similarity of CLAP audio embeddings, -1..1; compare within a stem).
/// </summary>
public sealed record SoundSuggestion(string Stem, string Preset, int Bank, int Program, double Score);
