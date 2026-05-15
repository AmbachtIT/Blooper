namespace Blooper.Tools;

public interface IConsoleLogger
{
    void Info(string message);
    void Warn(string message);
    void Error(string message);
}
