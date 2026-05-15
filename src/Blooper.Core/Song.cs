namespace Blooper.Core;

public sealed record Song(
    string SourcePath,
    TimeSpan Duration,
    int SampleRate,
    int ChannelCount);
