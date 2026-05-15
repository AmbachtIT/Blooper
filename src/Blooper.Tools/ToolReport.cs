namespace Blooper.Tools;

public enum ToolState
{
    AlreadyInstalled,
    Installed,
    Missing,
}

public sealed record ToolReport(
    string Name,
    ToolState State,
    string? Version,
    string Message)
{
    public bool Ok => State is ToolState.AlreadyInstalled or ToolState.Installed;
}
