namespace Blooper.Core;

public sealed record WaveFile(
    string Path,
    int SampleRate,
    int ChannelCount,
    TimeSpan Duration);
