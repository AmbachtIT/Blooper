using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using Blooper.Tools;
using Microsoft.Win32;

namespace Blooper.Player;

/// <summary>
/// Updating the installed player: at the start it looks for a newer release on GitHub and offers it in a bar under
/// the top bar. "Update" downloads the installer, and runs it without its pages; that closes the player (once
/// Windows has asked for permission), replaces it and starts it again (installer\blooper.iss, /UPDATE=1).
/// </summary>
public partial class MainWindow
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F0B3C1E-52B7-4C0B-9E0D-8A4D6E1F7B25}_is1";

    private static readonly HttpClient UpdateHttp = new() { Timeout = TimeSpan.FromMinutes(30) };
    private static string UpdateFolder => Path.Combine(PlayerSettings.Folder, "updates");

    private PlayerUpdate? _update;
    private string? _updateInstaller;  // downloaded
    private bool _downloadingUpdate;
    private bool _installingUpdate;    // the installer closes the window: it asks nothing any more

    /// <summary>Offers a newer release, if there is one. Being offline, or no answer from GitHub, is no reason to bother anyone.</summary>
    public async Task CheckForUpdateAsync()
    {
        // only a released player (1.0.0 is a build of one's own) that the installer put there
        var current = PlayerUpdate.ThreeParts(typeof(MainWindow).Assembly.GetName().Version!);
        if (!_settings.CheckForUpdates || current.Build == 0 || !File.Exists(Path.Combine(AppFolder, "unins000.exe"))) return;
        try
        {
            if (Directory.Exists(UpdateFolder)) Directory.Delete(UpdateFolder, recursive: true);  // the installer this version came from
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var url = Environment.GetEnvironmentVariable("BLOOPER_UPDATE_URL") is { Length: > 0 } other ? other : PlayerUpdate.LatestRelease;
            _update = await PlayerUpdate.CheckAsync(UpdateHttp, url, current, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException
                                      or KeyNotFoundException or UriFormatException) { return; }
        if (_update is null) return;
        ShowUpdate($"Blooper Player {_update.Version} is available. You have {current}.");
        UpdateBar.Visibility = Visibility.Visible;
    }

    private static string AppFolder => Path.GetDirectoryName(Environment.ProcessPath)!;

    private void ShowUpdate(string text)
    {
        UpdateText.Text = text;
        UpdateProgress.Visibility = _downloadingUpdate ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.Visibility = UpdateLater.Visibility = _downloadingUpdate || _installingUpdate ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnUpdateLater(object sender, RoutedEventArgs e) => UpdateBar.Visibility = Visibility.Collapsed;

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        if (_update is null || _downloadingUpdate || _installingUpdate) return;
        try
        {
            if (_updateInstaller is null)
            {
                _downloadingUpdate = true;
                UpdateProgress.Value = 0;
                ShowUpdate($"Downloading Blooper Player {_update.Version}…");
                try { _updateInstaller = await _update.DownloadAsync(UpdateHttp, UpdateFolder, new Progress<double>(p => UpdateProgress.Value = p)); }
                finally { _downloadingUpdate = false; }
            }
            await InstallUpdateAsync(_updateInstaller);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
                                       or OperationCanceledException or Win32Exception)
        {
            ShowUpdate($"The update did not work: {ex.Message}");
        }
    }

    private async Task InstallUpdateAsync(string installer)
    {
        if (IsBusy)  // started while the download ran
        {
            ShowUpdate("The update is ready. Install it when the song is done.");
            return;
        }
        if (OtherPlayers())
        {
            ShowUpdate("The update is ready. Close the other Blooper windows first.");
            return;
        }
        if (!ConfirmDiscard())
        {
            ShowUpdate("The update is ready.");
            return;
        }
        _engine?.Pause();
        _installingUpdate = true;
        TopBar.IsEnabled = GridArea.IsEnabled = false;
        ShowUpdate("Installing the update. Blooper starts again by itself.");
        try
        {
            // the same folder, and for this user alone or for everyone, as it was installed
            using var own = Registry.CurrentUser.OpenSubKey(UninstallKey);
            var forUser = own?.GetValue("InstallLocation") is string at
                && string.Equals(at.TrimEnd('\\'), AppFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo(installer)
            {
                UseShellExecute = true,
                Arguments = $"/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /UPDATE=1 {(forUser ? "/CURRENTUSER" : "/ALLUSERS")} /DIR=\"{AppFolder}\"",
            };
            using var setup = Process.Start(start)!;
            await setup.WaitForExitAsync();
            // still here: it was refused permission, or failed before it replaced the player
            ShowUpdateFailed();
        }
        catch (Win32Exception) { ShowUpdateFailed(); }

        void ShowUpdateFailed()
        {
            _installingUpdate = false;
            UpdateBusy();
            ShowUpdate("The update was not installed.");
        }
    }

    /// <summary>Another window of this player: the installer would close it too, unsaved changes and all.</summary>
    private static bool OtherPlayers()
    {
        var others = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath)!);
        try
        {
            return others.Any(p => p.Id != Environment.ProcessId
                && string.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return false; }  // it closed just now
        finally { foreach (var p in others) p.Dispose(); }
    }
}
