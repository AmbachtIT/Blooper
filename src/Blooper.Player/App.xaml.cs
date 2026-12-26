using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Blooper.Player;

/// <summary>
/// BlooperPlayer [file.bloop] opens the player (with that song).
/// BlooperPlayer --snapshot out.txt file.bloop 0 --scroll-bench times full-screen scrolling instead.
/// BlooperPlayer --snapshot out.png file.bloop [seconds] [--edit] [--width=1000] renders the window (in edit mode) with the song at that
/// position to a PNG and exits (to check the layout without a screen); --sounds[=tag] [--roland|--gm] renders the sound browser.
/// </summary>
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Blooper.Tools.EnvironmentRefresh.AddBlooperTools();  // ffmpeg Blooper downloaded itself, if it did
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
            if (flags.FirstOrDefault(f => f.StartsWith("--width=", StringComparison.Ordinal)) is { } width)
                window.Width = double.Parse(width[8..], System.Globalization.CultureInfo.InvariantCulture);
            window.Show();
            await window.LoadAsync(args[2]);
            if (flags.Contains("--edit")) window.EditButton.IsChecked = true;
            if (args.Length >= 4 && double.TryParse(args[3], System.Globalization.CultureInfo.InvariantCulture, out var at))
                window.ShowPosition(at);
            if (flags.Contains("--demo-midi") && args.Length >= 4 && double.TryParse(args[3], System.Globalization.CultureInfo.InvariantCulture, out var from))
                window.DemoMidi(from - 10, from + 25);
            window.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (flags.Contains("--transpose-menu"))
            {
                // the transpose selector, rendered alone
                var menu = window.TransposePanel(_ => { });
                menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                menu.Arrange(new Rect(menu.DesiredSize));
                menu.UpdateLayout();
                var image = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth), (int)Math.Ceiling(menu.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                image.Render(menu);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                await using (var file = File.Create(args[1])) png.Save(file);
                Shutdown();
                return;
            }
            if (flags.FirstOrDefault(f => f.StartsWith("--sounds", StringComparison.Ordinal)) is { } sounds)
            {
                // the sound browser, rendered alone: --sounds, --sounds=pad (filtered by a tag); with --roland the FP-60X's, with --gm General MIDI's
                var browser = window.ShowSoundBrowser(flags.Contains("--roland") ? Blooper.Core.Sounds.InstrumentPreset.RolandFp60X
                    : flags.Contains("--gm") ? Blooper.Core.Sounds.InstrumentPreset.GeneralMidi : null);
                if (sounds.Length > 9) browser.ChooseTag(sounds[9..]);
                browser.UpdateLayout();
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var view = (FrameworkElement)browser.Content;
                var picture = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                picture.Render(view);
                var encoded = new PngBitmapEncoder();
                encoded.Frames.Add(BitmapFrame.Create(picture));
                await using (var file = File.Create(args[1])) encoded.Save(file);
                Shutdown();
                return;
            }
            if (flags.Contains("--scroll-bench"))
            {
                // full-screen scrolling, timed: what the UI thread spends per frame (args[1] gets the result)
                window.Width = 3840;
                window.Height = 2100;
                window.UpdateLayout();
                await File.WriteAllTextAsync(args[1], await window.ScrollBenchAsync());
                Shutdown();
                return;
            }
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
        FileAssociation.Register();
        _ = window.CheckForUpdateAsync();
        if (args.Length >= 1 && File.Exists(args[0]))
        {
            await window.OpenAsync(args[0]);  // a .bloop, or a song to analyze first
            if (Environment.GetEnvironmentVariable("BLOOPER_AUTOPLAY") is not null) window.StartPlayback();
        }
    }
}
