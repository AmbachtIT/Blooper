namespace Blooper.Tools;

public sealed class ConsoleLogger : IConsoleLogger
{
    public void Info(string message) => Console.WriteLine($"[info] {message}");
    public void Warn(string message) => Console.WriteLine($"[warn] {message}");
    public void Error(string message) => Console.Error.WriteLine($"[err]  {message}");
}
