using Blooper.Tools;

namespace Blooper.Analyzer.Tests;

internal sealed class TestLogger : IConsoleLogger
{
    public List<string> Messages { get; } = new();
    public void Info(string message) => Messages.Add($"info: {message}");
    public void Warn(string message) => Messages.Add($"warn: {message}");
    public void Error(string message) => Messages.Add($"err:  {message}");
}
