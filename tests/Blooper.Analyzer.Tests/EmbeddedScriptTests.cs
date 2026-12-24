using Blooper.Tools;

namespace Blooper.Analyzer.Tests;

/// <summary>A player published as one exe has no scripts folder: it unpacks the scripts embedded in it.</summary>
public class EmbeddedScriptTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "blooper-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void EveryShippedScriptIsEmbeddedUnchanged()
    {
        var shipped = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "scripts"), "*.py");
        Assert.NotEmpty(shipped);
        foreach (var script in shipped)
            Assert.Equal(File.ReadAllBytes(script), File.ReadAllBytes(PythonEnvironment.UnpackScript(Path.GetFileName(script), _folder)));
    }

    [Fact]
    public void ADamagedCopyIsReplaced()
    {
        var path = PythonEnvironment.UnpackScript("beats.py", _folder);
        var content = File.ReadAllText(path);
        File.WriteAllText(path, "");
        Assert.Equal(path, PythonEnvironment.UnpackScript("beats.py", _folder));
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public void AnUnknownScriptIsAnError()
        => Assert.Throws<InvalidOperationException>(() => PythonEnvironment.UnpackScript("no-such.py", _folder));
}
