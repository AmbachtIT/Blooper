using System.ComponentModel;
using System.Text.Json;

namespace Blooper.Tools;

public sealed class ToolBootstrap
{
    // CUDA build of torch. The NVIDIA driver must support this CUDA version
    // (nvidia-smi shows the maximum). torchaudio/torchvision come from the same index.
    public const string TorchCudaIndex = "https://download.pytorch.org/whl/cu130";
    public const string TorchCudaVersion = "2.14.1";

    // beat_this is not on PyPI; the authors document installing from the archive.
    public const string BeatThisPackage = "https://github.com/CPJKU/beat_this/archive/main.zip";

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
        BeatThisPackage,
    ];

    private static readonly string[] RequiredDistributions =
        ["beat-this", "librosa", "soundfile", "audioread", "openai-whisper", "audio-separator", "torchcrepe", "transformers"];

    private const string ProbeScript = """
        import json, importlib.metadata as md
        out = {}
        for dist in ["torch", "beat-this", "audio-separator", "librosa", "soundfile", "audioread", "openai-whisper", "torchcrepe", "transformers"]:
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
        var python = await EnsurePythonAsync(ct);
        if (!python.Ok)
            return [ffmpeg, python,
                new ToolReport("python env", ToolState.Missing, null, "Requires Python; install Python first.")];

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
        var clone = await TryRunAsync("git", ["clone", "--quiet", SoundFontRepository, SoundFontDir], streamOutput: true, ct, _log);
        var checkout = clone is { Succeeded: true }
            ? await TryRunAsync("git", ["-C", SoundFontDir, "checkout", "--quiet", SoundFontCommit], streamOutput: true, ct, _log)
            : null;
        return checkout is { Succeeded: true } && File.Exists(file)
            ? new ToolReport("soundfont", ToolState.Installed, "GeneralUser GS 2.0.3", file)
            : new ToolReport("soundfont", ToolState.Missing, null, "git clone failed: the player has no sounds and no sound suggestions are made.");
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
        var clone = await TryRunAsync("git", ["clone", "--quiet", BtcRepository, BtcDir], streamOutput: true, ct, _log);
        var checkout = clone is { Succeeded: true }
            ? await TryRunAsync("git", ["-C", BtcDir, "checkout", "--quiet", BtcCommit], streamOutput: true, ct, _log)
            : null;
        return checkout is { Succeeded: true } && BtcAvailable
            ? new ToolReport("btc", ToolState.Installed, BtcCommit[..7], BtcDir)
            : new ToolReport("btc", ToolState.Missing, null, "git clone failed: chords stay major/minor triads (no 7ths or sus).");
    }

    public async Task<ToolReport> EnsureFfmpegAsync(CancellationToken ct = default)
    {
        EnvironmentRefresh.RefreshPath();
        var version = await ProbeFfmpegAsync(ct);
        if (version is not null)
            return new ToolReport("ffmpeg", ToolState.AlreadyInstalled, version, "ffmpeg is on PATH.");

        _log.Info("ffmpeg not found. Installing via winget…");
        var install = await TryRunAsync(
            "winget",
            ["install", "--id=Gyan.FFmpeg", "-e",
             "--silent", "--accept-source-agreements", "--accept-package-agreements"],
            streamOutput: true,
            ct,
            _log);

        if (install is null)
            return new ToolReport("ffmpeg", ToolState.Missing, null,
                "winget not available. Install ffmpeg manually and ensure it is on PATH.");

        EnvironmentRefresh.RefreshPath();
        version = await ProbeFfmpegAsync(ct);
        if (version is not null)
            return new ToolReport("ffmpeg", ToolState.Installed, version, "ffmpeg installed and on PATH.");

        return new ToolReport("ffmpeg", ToolState.Missing, null,
            $"winget install completed (exit {install.ExitCode}) but ffmpeg is not callable. Restart your terminal and re-run.");
    }

    /// <summary>The system Python, only used to create Blooper's venv.</summary>
    public async Task<ToolReport> EnsurePythonAsync(CancellationToken ct = default)
    {
        var version = await ProbePythonAsync(ct);
        if (version is not null)
            return new ToolReport("python", ToolState.AlreadyInstalled, version, "python is on PATH.");

        return new ToolReport("python", ToolState.Missing, null,
            "Python not found. Install Python 3.10+ (e.g. `winget install --id=Python.Python.3.13`) and re-run.");
    }

    public async Task<ToolReport> EnsureVenvAsync(CancellationToken ct = default)
    {
        if (File.Exists(PythonEnvironment.PythonExe))
            return new ToolReport("python env", ToolState.AlreadyInstalled, null, PythonEnvironment.VenvDir);

        _log.Info($"Creating Blooper's Python environment in {PythonEnvironment.VenvDir}…");
        Directory.CreateDirectory(PythonEnvironment.Root);
        var create = await TryRunAsync("python", ["-m", "venv", PythonEnvironment.VenvDir], streamOutput: true, ct, _log);
        if (create is null || !create.Succeeded || !File.Exists(PythonEnvironment.PythonExe))
            return new ToolReport("python env", ToolState.Missing, null,
                $"`python -m venv` failed{(create is null ? "" : $" (exit {create.ExitCode})")}.");

        await PipAsync(["install", "--upgrade", "pip"], ct);
        return new ToolReport("python env", ToolState.Installed, null, PythonEnvironment.VenvDir);
    }

    public async Task<IReadOnlyList<ToolReport>> EnsurePackagesAsync(CancellationToken ct = default)
    {
        var hasGpu = await HasNvidiaGpuAsync(ct);
        var before = await ProbePackagesAsync(ct);
        var installedSomething = false;

        var missingBase = before is null || RequiredDistributions.Any(d => before.Version(d) is null);
        if (missingBase)
        {
            _log.Info("Installing Python packages (beat_this, audio-separator, librosa, whisper). This can take a few minutes…");
            var separatorPackage = hasGpu ? "audio-separator[gpu]" : "audio-separator[cpu]";
            if (!await PipAsync(["install", .. BasePackages, separatorPackage], ct))
                return [new ToolReport("python packages", ToolState.Missing, null, "pip install failed. See output above.")];
            installedSomething = true;
        }

        // audio-separator depends on plain `torch`, which pip resolves to a CPU build.
        // Put the CUDA build back afterwards when there is an NVIDIA GPU.
        var probe = await ProbePackagesAsync(ct);
        if (hasGpu && probe is not null && !probe.Cuda)
        {
            _log.Info($"Installing CUDA build of torch {TorchCudaVersion} (large download)…");
            if (!await PipAsync(
                    ["install", "--upgrade", "--force-reinstall", "--no-deps",
                     $"torch=={TorchCudaVersion}", "torchaudio", "torchvision",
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
            Package("librosa", "librosa"), Package("whisper", "openai-whisper")];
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

    private static async Task<string?> ProbeFfmpegAsync(CancellationToken ct)
    {
        var r = await TryRunAsync("ffmpeg", ["-version"], streamOutput: false, ct);
        if (r is null || !r.Succeeded) return null;
        var firstLine = r.Stdout.Split('\n').FirstOrDefault()?.Trim() ?? "";
        return firstLine.StartsWith("ffmpeg version", StringComparison.OrdinalIgnoreCase) ? firstLine : null;
    }

    private static async Task<string?> ProbePythonAsync(CancellationToken ct)
    {
        var r = await TryRunAsync("python", ["--version"], streamOutput: false, ct);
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
