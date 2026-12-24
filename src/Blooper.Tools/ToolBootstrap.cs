using System.ComponentModel;
using System.Text.Json;

namespace Blooper.Tools;

public sealed class ToolBootstrap
{
    // CUDA build of torch. The NVIDIA driver must support this CUDA version
    // (nvidia-smi shows the maximum). torchaudio/torchvision come from the same index.
    public const string TorchCudaIndex = "https://download.pytorch.org/whl/cu130";

    // beat_this is not on PyPI; the authors document installing from the archive. Pinned to a commit.
    public const string BeatThisPackage = "https://github.com/CPJKU/beat_this/archive/b95c8ab0c58c2d9fcfd40508ae8dffbc05ac4f5c.zip";

    /// <summary>pip, which installs the versions in python-constraints.txt.</summary>
    public const string PipPackage = "pip==26.3.1";

    private static readonly string[] BasePackages =
    [
        "librosa", "soundfile",
        // audio-separator imports audioread, which librosa >= 1.0 no longer pulls in.
        "audioread",
        // Lyrics transcription / alignment.
        "openai-whisper",
        // Melody: a neural pitch tracker (checked against librosa's pYIN).
        "torchcrepe",
        // Sound matching: CLAP audio embeddings (stems vs SoundFont presets).
        "transformers",
        // Instrument notes: basic-pitch's own dependencies (basic-pitch itself goes in without them,
        // see BasicPitchPackage).
        "pretty_midi", "mir_eval",
        BeatThisPackage,
    ];

    // basic-pitch (Spotify, Apache-2.0) transcribes instrument notes. Its package requires TensorFlow on
    // Python 3.11+, which has no wheel for 3.13; its code runs the bundled ONNX model with onnxruntime
    // (installed with audio-separator[gpu|cpu]), so it is installed without its dependencies.
    public const string BasicPitchPackage = "basic-pitch==0.4.0";

    private static readonly string[] RequiredDistributions =
        ["beat-this", "librosa", "soundfile", "audioread", "openai-whisper", "audio-separator", "torchcrepe", "transformers", "pretty_midi", "mir_eval", "basic-pitch"];

    private const string ProbeScript = """
        import json, importlib.metadata as md
        out = {}
        for dist in ["torch", "beat-this", "audio-separator", "librosa", "soundfile", "audioread", "openai-whisper", "torchcrepe", "transformers", "pretty_midi", "mir_eval", "basic-pitch"]:
            try: out[dist] = md.version(dist)
            except md.PackageNotFoundError: out[dist] = None
        try:
            import torch
            out["cuda"] = torch.cuda.is_available()
            out["gpu"] = torch.cuda.get_device_name(0) if out["cuda"] else None
        except Exception as e:
            out["cuda"] = False; out["gpu"] = None; out["torch_error"] = str(e)
        print(json.dumps(out))
        """;

    private readonly IConsoleLogger _log;

    public ToolBootstrap(IConsoleLogger log)
    {
        _log = log;
    }

    public async Task<IReadOnlyList<ToolReport>> EnsureAllAsync(CancellationToken ct = default)
    {
        var ffmpeg = await EnsureFfmpegAsync(ct);
        // Python is only needed to create Blooper's environment
        var python = File.Exists(PythonEnvironment.PythonExe)
            ? new ToolReport("python", ToolState.AlreadyInstalled, null, "Blooper's environment exists; no other Python needed.")
            : await EnsurePythonAsync(ct);
        if (!python.Ok)
            return [ffmpeg, python,
                new ToolReport("python env", ToolState.Missing, null, "Requires Python, which could not be installed.")];

        var venv = await EnsureVenvAsync(ct);
        if (!venv.Ok) return [ffmpeg, python, venv];

        var packages = await EnsurePackagesAsync(ct);
        var btc = await EnsureBtcAsync(ct);
        var soundFont = await EnsureSoundFontAsync(ct);
        return [ffmpeg, python, venv, .. packages, btc, soundFont];
    }

    /// <summary>
    /// GeneralUser GS (S. Christian Collins; free to use, modify and include in software, see its
    /// documentation/LICENSE.txt): the General MIDI SoundFont the player plays and sounds are matched to.
    /// </summary>
    public const string SoundFontRepository = "https://github.com/mrbumpy409/GeneralUser-GS";
    public const string SoundFontCommit = "684543d5e5efaef08d02be50dcda8d552478fa60";  // v2.0.3

    public static string SoundFontDir => Path.Combine(PythonEnvironment.Root, "vendor", "soundfonts", "GeneralUser-GS");

    /// <summary>The default SoundFont: next to the program (when shipped with it), else the one bootstrap fetched.</summary>
    public static string DefaultSoundFont
    {
        get
        {
            var shipped = Path.Combine(AppContext.BaseDirectory, "soundfonts", "GeneralUser-GS.sf2");
            return File.Exists(shipped) ? shipped : Path.Combine(SoundFontDir, "GeneralUser-GS.sf2");
        }
    }

    public async Task<ToolReport> EnsureSoundFontAsync(CancellationToken ct = default)
    {
        var file = Path.Combine(SoundFontDir, "GeneralUser-GS.sf2");
        if (File.Exists(file)) return new ToolReport("soundfont", ToolState.AlreadyInstalled, "GeneralUser GS 2.0.3", file);
        _log.Info($"Fetching the GeneralUser GS SoundFont into {SoundFontDir}…");
        Directory.CreateDirectory(Path.GetDirectoryName(SoundFontDir)!);
        if (Directory.Exists(SoundFontDir)) Directory.Delete(SoundFontDir, recursive: true);
        await FetchRepositoryAsync(SoundFontRepository, SoundFontCommit, SoundFontDir, "the GeneralUser GS SoundFont", ct);
        return File.Exists(file)
            ? new ToolReport("soundfont", ToolState.Installed, "GeneralUser GS 2.0.3", file)
            : new ToolReport("soundfont", ToolState.Missing, null, "download failed: the player has no sounds and no sound suggestions are made.");
    }

    /// <summary>BTC chord model (MIT, github.com/jayg996/BTC-ISMIR19), pinned to a known commit.</summary>
    public const string BtcRepository = "https://github.com/jayg996/BTC-ISMIR19";
    public const string BtcCommit = "2682317be668032e6e4b269ded36adaa2ad57df0";

    public static string BtcDir => Path.Combine(PythonEnvironment.Root, "vendor", "btc");

    public static bool BtcAvailable => File.Exists(Path.Combine(BtcDir, "test", "btc_model_large_voca.pt"));

    public async Task<ToolReport> EnsureBtcAsync(CancellationToken ct = default)
    {
        if (BtcAvailable) return new ToolReport("btc", ToolState.AlreadyInstalled, BtcCommit[..7], BtcDir);
        _log.Info($"Fetching the BTC chord model into {BtcDir}…");
        Directory.CreateDirectory(Path.GetDirectoryName(BtcDir)!);
        if (Directory.Exists(BtcDir)) Directory.Delete(BtcDir, recursive: true);
        await FetchRepositoryAsync(BtcRepository, BtcCommit, BtcDir, "the BTC chord model", ct);
        return BtcAvailable
            ? new ToolReport("btc", ToolState.Installed, BtcCommit[..7], BtcDir)
            : new ToolReport("btc", ToolState.Missing, null, "download failed: chords stay major/minor triads (no 7ths or sus).");
    }

    /// <summary>
    /// A GitHub repository at a pinned commit into <paramref name="dir"/>: with git when it is there,
    /// else as GitHub's source archive (the same files; neither repository uses git LFS).
    /// </summary>
    private async Task FetchRepositoryAsync(string repository, string commit, string dir, string what, CancellationToken ct)
    {
        if (!Downloads.IgnoreSystemTools)
        {
            var clone = await TryRunAsync("git", ["clone", "--quiet", repository, dir], streamOutput: true, ct, _log);
            if (clone is { Succeeded: true }
                && await TryRunAsync("git", ["-C", dir, "checkout", "--quiet", commit], streamOutput: true, ct, _log) is { Succeeded: true })
                return;
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        try
        {
            await Downloads.DownloadZipAsync(Downloads.GitHubArchive(repository, commit), dir, what, stripTopFolder: true, _log, ct);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException)
        {
            _log.Warn($"Could not download {what}: {e.Message}");
        }
    }

    /// <summary>A portable ffmpeg build (BtbN's, from FFmpeg's own sources) for machines without one.</summary>
    public const string FfmpegDownload = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

    /// <summary>ffmpeg: the one on PATH, else one downloaded into Blooper's tools folder (no admin, nothing system-wide).</summary>
    public async Task<ToolReport> EnsureFfmpegAsync(CancellationToken ct = default)
    {
        EnvironmentRefresh.RefreshPath();
        var own = Path.Combine(Downloads.FfmpegBinDir, "ffmpeg.exe");
        var version = await ProbeFfmpegAsync(Downloads.IgnoreSystemTools ? own : "ffmpeg", ct);
        if (version is not null)
            return new ToolReport("ffmpeg", ToolState.AlreadyInstalled, version, File.Exists(own) ? own : "ffmpeg is on PATH.");

        try
        {
            await Downloads.DownloadZipAsync(FfmpegDownload, Path.Combine(Downloads.ToolsDir, "ffmpeg"), "ffmpeg", stripTopFolder: true, _log, ct);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException)
        {
            return new ToolReport("ffmpeg", ToolState.Missing, null, $"Could not download ffmpeg: {e.Message}");
        }
        EnvironmentRefresh.AddBlooperTools();
        version = await ProbeFfmpegAsync(own, ct);
        return version is not null
            ? new ToolReport("ffmpeg", ToolState.Installed, version, own)
            : new ToolReport("ffmpeg", ToolState.Missing, null, "ffmpeg was downloaded but does not run.");
    }

    /// <summary>uv (Astral, MIT/Apache-2.0): one exe that installs a standalone Python, for machines without one.</summary>
    public const string UvDownload = "https://github.com/astral-sh/uv/releases/latest/download/uv-x86_64-pc-windows-msvc.zip";

    /// <summary>The Python version Blooper's packages are pinned for (python-constraints.txt); installed where it is not there.</summary>
    public const string PythonVersion = "3.13";

    /// <summary>The Python that creates Blooper's environment: "python" on PATH, or the full path of one installed with uv.</summary>
    private string _python = "python";

    /// <summary>
    /// A Python 3.13 to create Blooper's environment with: the one on PATH, else a standalone
    /// Python installed with uv into Blooper's tools folder (no admin, not on PATH, nothing system-wide).
    /// </summary>
    public async Task<ToolReport> EnsurePythonAsync(CancellationToken ct = default)
    {
        if (!Downloads.IgnoreSystemTools && await ProbePythonAsync("python", ct) is { } version && IsSupported(version))
        {
            _python = "python";
            return new ToolReport("python", ToolState.AlreadyInstalled, version, "python is on PATH.");
        }

        var pythonDir = Path.Combine(Downloads.ToolsDir, "python");
        if (FindInstalledPython(pythonDir) is not { } installed)
        {
            var uvDir = Path.Combine(Downloads.ToolsDir, "uv");
            var uv = Path.Combine(uvDir, "uv.exe");
            try
            {
                if (!File.Exists(uv)) await Downloads.DownloadZipAsync(UvDownload, uvDir, "uv (to install Python)", stripTopFolder: true, _log, ct);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException)
            {
                return new ToolReport("python", ToolState.Missing, null, $"Could not download uv to install Python: {e.Message}");
            }
            _log.Info($"Installing Python {PythonVersion} into {pythonDir}…");
            var result = await TryRunAsync(uv,
                ["--cache-dir", Path.Combine(Downloads.ToolsDir, "uv-cache"), "python", "install", PythonVersion, "--install-dir", pythonDir],
                streamOutput: true, ct, _log);
            installed = FindInstalledPython(pythonDir);
            if (installed is null)
                return new ToolReport("python", ToolState.Missing, null,
                    $"uv could not install Python{(result is null ? "" : $" (exit {result.ExitCode}): {result.Stderr.Trim()}")}.");
        }
        _python = installed;
        return new ToolReport("python", ToolState.Installed, await ProbePythonAsync(installed, ct), installed);
    }

    private static bool IsSupported(string version)
        => Version.TryParse(version.Replace("Python", "").Trim().Split(' ', '+')[0], out var v) && $"{v.Major}.{v.Minor}" == PythonVersion;

    /// <summary>python.exe of a Python uv installed into <paramref name="dir"/> (cpython-3.13.x-windows-x86_64-none\python.exe).</summary>
    private static string? FindInstalledPython(string dir)
        => Directory.Exists(dir)
            ? Directory.GetDirectories(dir, $"cpython-{PythonVersion}*").Order(StringComparer.Ordinal)
                .Select(d => Path.Combine(d, "python.exe")).LastOrDefault(File.Exists)
            : null;

    public async Task<ToolReport> EnsureVenvAsync(CancellationToken ct = default)
    {
        if (File.Exists(PythonEnvironment.PythonExe))
            return new ToolReport("python env", ToolState.AlreadyInstalled, null, PythonEnvironment.VenvDir);

        _log.Info($"Creating Blooper's Python environment in {PythonEnvironment.VenvDir}…");
        Directory.CreateDirectory(PythonEnvironment.Root);
        var create = await TryRunAsync(_python, ["-m", "venv", PythonEnvironment.VenvDir], streamOutput: true, ct, _log);
        if (create is null || !create.Succeeded || !File.Exists(PythonEnvironment.PythonExe))
            return new ToolReport("python env", ToolState.Missing, null,
                $"`python -m venv` failed{(create is null ? "" : $" (exit {create.ExitCode})")}.");

        await PipAsync(["install", PipPackage], ct);
        return new ToolReport("python env", ToolState.Installed, null, PythonEnvironment.VenvDir);
    }

    public async Task<IReadOnlyList<ToolReport>> EnsurePackagesAsync(CancellationToken ct = default)
    {
        var hasGpu = await HasNvidiaGpuAsync(ct);
        var before = await ProbePackagesAsync(ct);
        var installedSomething = false;

        var constraints = await WriteConstraintsAsync(ct);
        var missingBase = before is null || RequiredDistributions.Any(d => before.Version(d) is null);
        if (missingBase)
        {
            _log.Info("Installing Python packages (beat_this, audio-separator, librosa, whisper). This can take a few minutes…");
            var separatorPackage = hasGpu ? "audio-separator[gpu]" : "audio-separator[cpu]";
            if (!await PipAsync(["install", "-c", constraints, .. BasePackages, separatorPackage], ct))
                return [new ToolReport("python packages", ToolState.Missing, null, "pip install failed. See output above.")];
            if (!await PipAsync(["install", "--no-deps", BasicPitchPackage], ct))
                _log.Warn("Installing basic-pitch failed: instrument notes are not transcribed.");
            installedSomething = true;
        }

        // audio-separator depends on plain `torch`, which pip resolves to a CPU build.
        // Put the CUDA build back afterwards when there is an NVIDIA GPU.
        var probe = await ProbePackagesAsync(ct);
        if (hasGpu && probe is not null && !probe.Cuda)
        {
            _log.Info("Installing CUDA build of torch (large download)…");
            if (!await PipAsync(
                    ["install", "--upgrade", "--force-reinstall", "--no-deps", "-c", constraints,
                     "torch", "torchaudio", "torchvision",
                     "--index-url", TorchCudaIndex], ct))
                _log.Warn("Installing CUDA torch failed; continuing on CPU.");
            installedSomething = true;
            probe = await ProbePackagesAsync(ct);
        }

        if (probe is null)
            return [new ToolReport("python packages", ToolState.Missing, null, "Could not probe Blooper's Python environment.")];

        var state = installedSomething ? ToolState.Installed : ToolState.AlreadyInstalled;
        ToolReport Package(string name, string dist) => probe.Version(dist) is { } v
            ? new ToolReport(name, state, $"{name} {v}", "installed.")
            : new ToolReport(name, ToolState.Missing, null, "not importable after install.");

        var device = probe.Cuda ? $"CUDA on {probe.Gpu}" : hasGpu ? "CPU (CUDA build missing!)" : "CPU (no NVIDIA GPU)";
        var torch = probe.Version("torch") is { } tv
            ? new ToolReport("torch", state, $"torch {tv}", device)
            : new ToolReport("torch", ToolState.Missing, null, probe.TorchError ?? "not installed.");

        return [torch, Package("beat_this", "beat-this"), Package("audio-separator", "audio-separator"),
            Package("librosa", "librosa"), Package("whisper", "openai-whisper"), Package("basic-pitch", "basic-pitch")];
    }

    /// <summary>The pinned package versions (embedded python-constraints.txt) as a file pip can read.</summary>
    private static async Task<string> WriteConstraintsAsync(CancellationToken ct)
    {
        var path = Path.Combine(PythonEnvironment.Root, "python-constraints.txt");
        Directory.CreateDirectory(PythonEnvironment.Root);
        await using var resource = typeof(ToolBootstrap).Assembly.GetManifestResourceStream("python-constraints.txt")!;
        await using var file = File.Create(path);
        await resource.CopyToAsync(file, ct);
        return path;
    }

    private sealed record PackageProbe(Dictionary<string, JsonElement> Raw)
    {
        public string? Version(string dist)
            => Raw.TryGetValue(dist, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        public bool Cuda => Raw.TryGetValue("cuda", out var v) && v.ValueKind == JsonValueKind.True;
        public string? Gpu => Raw.TryGetValue("gpu", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        public string? TorchError => Raw.TryGetValue("torch_error", out var v) ? v.GetString() : null;
    }

    private static async Task<PackageProbe?> ProbePackagesAsync(CancellationToken ct)
    {
        var r = await TryRunAsync(PythonEnvironment.PythonExe, ["-c", ProbeScript], streamOutput: false, ct);
        if (r is null || !r.Succeeded) return null;
        var json = r.Stdout.Split('\n').LastOrDefault(l => l.TrimStart().StartsWith('{'));
        if (json is null) return null;
        var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
        return raw is null ? null : new PackageProbe(raw);
    }

    private async Task<bool> PipAsync(IEnumerable<string> args, CancellationToken ct)
    {
        var r = await TryRunAsync(PythonEnvironment.PythonExe, ["-m", "pip", .. args], streamOutput: true, ct, _log);
        return r is not null && r.Succeeded;
    }

    private static async Task<bool> HasNvidiaGpuAsync(CancellationToken ct)
    {
        var r = await TryRunAsync("nvidia-smi", ["-L"], streamOutput: false, ct);
        return r is not null && r.Succeeded && r.Stdout.Contains("GPU", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> ProbeFfmpegAsync(string ffmpeg, CancellationToken ct)
    {
        var r = await TryRunAsync(ffmpeg, ["-version"], streamOutput: false, ct);
        if (r is null || !r.Succeeded) return null;
        var firstLine = r.Stdout.Split('\n').FirstOrDefault()?.Trim() ?? "";
        return firstLine.StartsWith("ffmpeg version", StringComparison.OrdinalIgnoreCase) ? firstLine : null;
    }

    private static async Task<string?> ProbePythonAsync(string python, CancellationToken ct)
    {
        var r = await TryRunAsync(python, ["--version"], streamOutput: false, ct);
        if (r is null || !r.Succeeded) return null;
        var combined = (r.Stdout + r.Stderr).Trim();
        return combined.StartsWith("Python ", StringComparison.OrdinalIgnoreCase) ? combined : null;
    }

    private static async Task<ProcessResult?> TryRunAsync(
        string fileName,
        IEnumerable<string> args,
        bool streamOutput,
        CancellationToken ct,
        IConsoleLogger? log = null)
    {
        try
        {
            return await ProcessRunner.RunAsync(fileName, args, log, streamOutput, ct);
        }
        catch (Win32Exception)
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }
}
