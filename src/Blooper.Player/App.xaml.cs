using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Blooper.Player;

/// <summary>
/// BlooperPlayer [file.bloop] opens the player (with that song).
/// BlooperPlayer --snapshot out.png file.bloop [seconds] renders the window with the song at that
/// position to a PNG and exits (to check the layout without a screen).
/// </summary>
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        var snapshot = args.Length >= 3 && args[0] == "--snapshot";
        Blooper.Player.MainWindow.NoMidi = snapshot;
        var window = new MainWindow();
        MainWindow = window;
        if (snapshot)
        {
            var flags = args.Where(a => a.StartsWith("--", StringComparison.Ordinal)).ToHashSet();
            args = args.Where(a => !flags.Contains(a) || a == "--snapshot").ToArray();
            window.SetTranspose(flags.Contains("--in-c"));
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -30000;
            window.ShowInTaskbar = false;
            window.Show();
            await window.LoadAsync(args[2]);
            if (args.Length >= 4 && double.TryParse(args[3], System.Globalization.CultureInfo.InvariantCulture, out var at))
                window.ShowPosition(at);
            if (flags.Contains("--demo-midi") && args.Length >= 4 && double.TryParse(args[3], System.Globalization.CultureInfo.InvariantCulture, out var from))
                window.DemoMidi(from - 10, from + 25);
            window.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var content = (FrameworkElement)window.Content;
            var dpi = VisualTreeHelper.GetDpi(window);
            var bitmap = new RenderTargetBitmap((int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            await using (var file = File.Create(args[1])) encoder.Save(file);
            Shutdown();
            return;
        }
        window.Show();
        if (args.Length >= 1 && File.Exists(args[0]))
        {
            await window.LoadAsync(args[0]);
            if (Environment.GetEnvironmentVariable("BLOOPER_AUTOPLAY") is not null) window.StartPlayback();
        }
    }
}
