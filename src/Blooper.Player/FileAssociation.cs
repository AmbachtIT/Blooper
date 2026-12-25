using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Blooper.Player;

/// <summary>
/// Registers the player for .bloop files for the current user (HKCU\Software\Classes, no admin rights):
/// Explorer then shows them with Blooper's icon and opens them in this player on a double-click.
/// Done at every start, so the registration follows the player when it moves; only written when it
/// changed. Builds run from a source tree (…\src\Blooper.Player\bin\…) leave it alone, so a debug run
/// does not take the files over from the installed player.
/// </summary>
public static class FileAssociation
{
    public const string Extension = ".bloop";
    public const string ProgId = "Blooper.Song";
    private const string Classes = @"Software\Classes";

    public static void Register()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null || exe.Contains(@"\src\Blooper.Player\bin\", StringComparison.OrdinalIgnoreCase)) return;
            var command = $"\"{exe}\" \"%1\"";
            var icon = $"\"{exe}\",0";
            using var classes = Registry.CurrentUser.CreateSubKey(Classes);
            using (var open = classes.OpenSubKey($@"{ProgId}\shell\open\command"))
                if (open?.GetValue(null) as string == command
                    && classes.OpenSubKey(Extension)?.GetValue(null) as string == ProgId) return;

            using (var prog = classes.CreateSubKey(ProgId))
            {
                prog.SetValue(null, "Blooper song");
                prog.SetValue("FriendlyTypeName", "Blooper song");
                using (var defaultIcon = prog.CreateSubKey("DefaultIcon")) defaultIcon.SetValue(null, icon);
                using (var cmd = prog.CreateSubKey(@"shell\open\command")) cmd.SetValue(null, command);
            }
            using (var ext = classes.CreateSubKey(Extension))
            {
                ext.SetValue(null, ProgId);
                ext.SetValue("Content Type", "application/x-blooper-song");
                using var openWith = ext.CreateSubKey("OpenWithProgids");
                openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
            }
            // the "Open with" list: the player by its name, for .bloop and the song files it analyzes
            using (var app = classes.CreateSubKey($@"Applications\{Path.GetFileName(exe)}"))
            {
                app.SetValue("FriendlyAppName", "Blooper Player");
                using (var cmd = app.CreateSubKey(@"shell\open\command")) cmd.SetValue(null, command);
                using var types = app.CreateSubKey("SupportedTypes");
                foreach (var type in new[] { Extension, ".mp3", ".wav", ".flac" }) types.SetValue(type, "");
            }
            // Explorer re-reads icons and handlers
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0 /* SHCNF_IDLIST */, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            // no registration is no reason not to play
        }
    }

    /// <summary>Takes back what <see cref="Register"/> wrote, for the uninstaller; only when it points at this exe.</summary>
    public static void Unregister()
    {
        try
        {
            var command = $"\"{Environment.ProcessPath}\" \"%1\"";
            using var classes = Registry.CurrentUser.OpenSubKey(Classes, writable: true);
            if (classes is null) return;
            var app = $@"Applications\{Path.GetFileName(Environment.ProcessPath)}";
            if (Command(classes, app) == command) classes.DeleteSubKeyTree(app, throwOnMissingSubKey: false);
            if (Command(classes, ProgId) != command) return;
            classes.DeleteSubKeyTree(ProgId, throwOnMissingSubKey: false);
            using (var ext = classes.OpenSubKey(Extension, writable: true))
                if (ext is not null)
                {
                    if (ext.GetValue(null) as string == ProgId) ext.DeleteValue("", throwOnMissingValue: false);
                    using var openWith = ext.OpenSubKey("OpenWithProgids", writable: true);
                    openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
                }
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }

        static string? Command(RegistryKey classes, string name)
        {
            using var key = classes.OpenSubKey($@"{name}\shell\open\command");
            return key?.GetValue(null) as string;
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}
