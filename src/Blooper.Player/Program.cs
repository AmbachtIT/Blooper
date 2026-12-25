using System.IO;
using System.Reflection;
using System.Text;
using Blooper.Player.Analysis;

namespace Blooper.Player;

/// <summary>
/// One exe, two programs: the player, and with <c>--analyzer</c> first the command line tool (Blooper.Cli, with
/// the arguments after it), which the player starts as a second process to analyze a song. So the player can be
/// published as a single file.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == AnalyzerRun.AnalyzerFlag) return RunAnalyzer(args[1..]);
        if (args is ["--unregister"])  // the uninstaller (installer\blooper.iss)
        {
            FileAssociation.Unregister();
            return 0;
        }
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    private static int RunAnalyzer(string[] args)
    {
        // a windowed program has no console to take an encoding from; the player reads UTF-8
        Console.SetOut(Utf8(Console.OpenStandardOutput()));
        Console.SetError(Utf8(Console.OpenStandardError()));
        try
        {
            var main = Assembly.Load("Blooper.Cli").EntryPoint!;
            return (int)main.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [args], null)!;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[err]  {e}");
            return 1;
        }
    }

    private static TextWriter Utf8(Stream stream)
        => TextWriter.Synchronized(new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true });
}
