using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Rectangle = System.Windows.Shapes.Rectangle;
using Path = System.IO.Path;
using Blooper.Analyzer.Library;
using Blooper.Core;
using System.Diagnostics;
using Blooper.Player.Analysis;
using Blooper.Player.Audio;
using Blooper.Player.Midi;
using Blooper.Player.Song;
using Blooper.Player.Views;
using Microsoft.Win32;

namespace Blooper.Player;

public partial class MainWindow : Window
{
    private const double RowHeaderWidth = 200;
    private const double AutoScrollAt = 0.2;  // the play position stays at 20% of the width

    // layers top to bottom; stems not listed come after "other", drums last
    private static readonly string[] StemOrder = ["vocals", "piano", "guitar", "bass", "other"];
    private static readonly Dictionary<string, Color> StemColors = new()
    {
        ["vocals"] = Color.FromRgb(0xE8, 0x7A, 0x6F), ["piano"] = Color.FromRgb(0x4F, 0xC1, 0xB0),
        ["guitar"] = Color.FromRgb(0xF0, 0xB4, 0x4C), ["bass"] = Color.FromRgb(0xA7, 0x8B, 0xE8),
        ["other"] = Color.FromRgb(0x7F, 0xA7, 0xD6), ["drums"] = Color.FromRgb(0x7C, 0xC6, 0x6B),
    };
    private static readonly Dictionary<string, string> DrumPartNames = new()
    {
        ["drums_kick"] = "Kick", ["drums_snare"] = "Snare", ["drums_toms"] = "Toms",
        ["drums_hh"] = "Hi-hat", ["drums_ride"] = "Ride", ["drums_crash"] = "Crash",
    };

    private LoadedSong? _song;
    private GridContext? _context;
    private PlaybackEngine? _engine;
    private readonly List<LaneView> _lanes = [];
    private readonly List<(int Section, Border Box)> _headers = [];
    private readonly HashSet<string> _mutedStems = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _mutedDrumParts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Rectangle _playhead = new() { Width = 2, Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x5A, 0x4F)), IsHitTestVisible = false };
    private readonly Rectangle _loopShade = new() { Fill = new SolidColorBrush(Color.FromArgb(0x30, 0x3D, 0x7B, 0xD9)), IsHitTestVisible = false };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false, ClipToBounds = true };
    private double _lastPosition = -1;
    private double _lastOffset = -1;
    private bool _dirty;
    private bool _loading;

    // MIDI keyboard: held keys; a change waits until the keys settle (a chord's notes arrive over
    // a few ms), then the chord is recognized and judged at the time the change began
    private const double SettleMs = 40;
    private readonly PlayerSettings _settings = PlayerSettings.Load();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly HashSet<int> _held = [];
    private MidiConnection? _midi;
    private volatile MidiOutput? _midiOut;  // set: the keyboard's notes are sent to it (transposed)
    private KeyboardSynth? _synth;
    private string? _synthError;
    private double? _changeAt;
    private double _lastNoteMs;
    private PlayedChord? _open;
    private TextBlock? _midiStatus;
    private LaneView? _midiLane;
    private int _shift;  // semitones the shown chords are moved from the song's (to C major / A minor)

    private bool _demoMidi;

    /// <summary>
    /// Screenshots: a MIDI row with the song's chords from <paramref name="from"/> to
    /// <paramref name="to"/> played as triads through the recognizer and the judge, every third
    /// one a wrong chord (major and minor swapped).
    /// </summary>
    public void DemoMidi(double from, double to)
    {
        if (_context is null) return;
        _demoMidi = true;
        MidiText.Text = "microKEY2 Air → loopMIDI Port";
        BuildGrid(keepOffset: true);
        string[] names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
        var i = 0;
        foreach (var span in _context.View.Chapters.SelectMany(c => c.Chords))
        {
            var start = span.Start.TotalSeconds;
            if (start < from || start > to || span.Label == "N") continue;
            var label = ChordLabel.Parse(span.Label).Chord;
            var n = label.Length > 1 && label[1] == '#' ? 2 : 1;
            var root = Array.IndexOf(names, label[..n]);
            var minor = label[n..].StartsWith('m') && !label[n..].StartsWith("maj");
            if (++i % 3 == 0) minor = !minor;
            int[] notes = [48 + root, 60 + root + (minor ? 3 : 4), 60 + root + 7];
            var played = PlayedChords.Recognize(notes)!;
            _context.Played.Add(new PlayedChord { Start = start + 0.05, End = span.End.TotalSeconds - 0.1, Label = played, Verdict = Judge(played, start + 0.05) });
        }
        UpdateMidiStatus("C");
        InvalidateLanes();
    }

    /// <summary>Set before the window is made, to leave the MIDI device alone (screenshots).</summary>
    public static bool NoMidi { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        _overlay.Children.Add(_loopShade);
        _overlay.Children.Add(_playhead);
        GridArea.SizeChanged += (_, _) => UpdateScrollBar();
        foreach (var part in new FrameworkElement[] { TopBar, FileGroup, LoopGroup, PlayGroup, TimeGroup, RightGroup })
            part.SizeChanged += (_, _) => LayoutTopBar();
        if (!NoMidi)  // on a small screen the window would open partly outside it
        {
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        }
        VolumeSlider.Value = _settings.SongVolume;
        UpdateSoundOutputButton();
        CompositionTarget.Rendering += OnFrame;
        if (!NoMidi && _settings.MidiDevice is { } device && MidiConnection.InputNames().Contains(device))
            Loaded += (_, _) => ConnectMidi(device, quiet: true);
        if (!NoMidi && _settings.MidiOutput is { } output && MidiOutput.Names().Contains(output))
            Loaded += (_, _) => ConnectOutput(output, quiet: true);
    }

    /// <summary>
    /// The top bar on one row where it fits with a readable title; else the loop buttons and the group with key,
    /// transpose, sound and MIDI move to a second row (which wraps too, on a very narrow window).
    /// </summary>
    private void LayoutTopBar()
    {
        const double title = 220;
        var room = TopBar.ActualWidth - TopBar.Padding.Left - TopBar.Padding.Right;
        var needed = title + new FrameworkElement[] { FileGroup, LoopGroup, PlayGroup, TimeGroup, RightGroup }.Sum(g => g.DesiredSize.Width);
        var twoRows = room < needed;
        if (twoRows == (SecondRow.Children.Count > 0)) return;
        SecondRow.Visibility = twoRows ? Visibility.Visible : Visibility.Collapsed;
        foreach (var group in new[] { LoopGroup, RightGroup })
        {
            (twoRows ? (Panel)TopGrid : SecondRow).Children.Remove(group);
            (twoRows ? (Panel)SecondRow : TopGrid).Children.Add(group);
        }
    }

    // ------------------------------------------------------------------ loading and saving

    public async Task LoadAsync(string path)
    {
        if (IsBusy || _installingUpdate || !ConfirmDiscard()) return;
        _loading = true;
        using var cancel = _loadCancel = new CancellationTokenSource();
        try
        {
            // the open song stays until the new one is there: cancelling goes back to it
            _engine?.Pause();
            ArtistText.Text = Path.GetFileName(path);
            TitleText.Text = "Loading…";
            _loadStep = new LoadProgress("Opening the file", 0);
            UpdateBusy();
            var progress = new Progress<LoadProgress>(p => { _loadStep = p; UpdateBusy(); });
            var song = await LoadedSong.LoadAsync(path, progress, cancel.Token);
            var context = new GridContext { Song = song, Timeline = new BarTimeline(song.Manifest, song.Duration), View = song.Manifest };
            _engine?.Dispose();
            _engine = null;
            _song = song;
            _context = context;
            _open = null;
            if (_settings.Transpositions.TryGetValue(SongKey, out var chosen)) song.Transpose ??= chosen;  // chosen before the .bloop held it
            ApplyTranspose();
            _engine = new PlaybackEngine(song, _context.Timeline, _settings.SoundDevice) { Volume = _settings.SongVolume };
            _engine.Speed = _settings.Speeds.TryGetValue(SongKey, out var speed) ? speed : 1;
            UpdateSpeedButton();
            _mutedStems.Clear();
            _mutedDrumParts.Clear();
            LoopOff.IsChecked = true;
            _dirty = false;
            BuildGrid();
            ApplyGains();  // drum parts start at 0: the full drum stem already holds them
            UpdateTitle();
            EmptyHint.Visibility = Visibility.Collapsed;
            PlayButton.IsEnabled = StopButton.IsEnabled = SaveButton.IsEnabled = SpeedButton.IsEnabled = EditButton.IsEnabled = true;
            _context.EditMode = EditButton.IsChecked == true;
            _undo.Clear();
            _lastPosition = _lastOffset = -1;
        }
        catch (OperationCanceledException) { UpdateTitle(); }
        catch (Exception e)
        {
            TitleText.Text = "Could not load the song";
            ArtistText.Text = e.Message;
            if (_engine is not null)  // the song that was open still is
            {
                MessageBox.Show(this, $"{Path.GetFileName(path)} could not be loaded.{Environment.NewLine}{Environment.NewLine}{e.Message}",
                    "Blooper Player", MessageBoxButton.OK, MessageBoxImage.Warning);
                UpdateTitle();
            }
        }
        finally
        {
            _loading = false;
            _loadCancel = null;
            UpdateBusy();
        }
    }

    private CancellationTokenSource? _loadCancel;
    private LoadProgress _loadStep = new("", 0);

    /// <summary>
    /// While a song loads or is analyzed, a panel over the grid says what the player is doing (with a Cancel
    /// button) and every other control is disabled.
    /// </summary>
    private bool IsBusy => _loading || _analysisCancel is not null;

    private void UpdateBusy()
    {
        TopBar.IsEnabled = GridArea.IsEnabled = UpdateButton.IsEnabled = !IsBusy;
        BusyPanel.Visibility = IsBusy ? Visibility.Visible : Visibility.Collapsed;
        if (!IsBusy) return;
        var cancelling = (_loading ? _loadCancel : _analysisCancel)?.IsCancellationRequested == true;
        BusyTitle.Text = _loading ? $"Loading {ArtistText.Text}" : _analysisTitle;
        BusyStep.Text = cancelling ? "Cancelling…" : _loading ? _loadStep.Step : _analysisStep;
        BusyElapsed.Text = _loading ? "" : (DateTime.Now - _analysisStarted).ToString(@"m\:ss");
        BusyProgress.IsIndeterminate = !_loading;  // the analyzer does not say how far it is
        BusyProgress.Value = _loadStep.Fraction;
        BusyCancel.IsEnabled = !cancelling;
        BusyCancel.ToolTip = _loading ? "Stop loading this song" : $"Stop analyzing into {LibraryFolder} (songs waiting are dropped too)";
    }

    private void OnCancelBusy(object sender, RoutedEventArgs e)
    {
        (_loading ? _loadCancel : _analysisCancel)?.Cancel();
        UpdateBusy();
    }

    private void UpdateTitle()
    {
        if (_song is null)
        {
            ArtistText.Text = "Drag a song or a .bloop file here";
            TitleText.Text = "No song loaded";
            return;
        }
        ArtistText.Text = _song.Info.Artist;
        TitleText.Text = _song.Info.Title + (_dirty ? " •" : "");
        Title = $"{_song.Info.Artist} - {_song.Info.Title}{(_dirty ? " (changed)" : "")} - Blooper Player";
    }

    private async void OnLoad(object sender, RoutedEventArgs e)
    {
        var audio = string.Join(";", AnalyzerRun.AudioExtensions.Select(x => "*" + x));
        var dialog = new OpenFileDialog
        {
            Filter = $"Songs and Blooper bundles|*.bloop;{audio}|Blooper song (*.bloop)|*.bloop|Songs to analyze|{audio}",
            Title = "Load a song",
        };
        if (dialog.ShowDialog(this) == true) await OpenAsync(dialog.FileName);
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (_song is null) return;
        var dialog = new SaveFileDialog
        {
            Filter = "Blooper song (*.bloop)|*.bloop", Title = "Save the song",
            InitialDirectory = Path.GetDirectoryName(_song.BundlePath), FileName = Path.GetFileName(_song.BundlePath),
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await SaveAsync(dialog.FileName);
            KeySaved(_song);
            _song.BundlePath = dialog.FileName;
            _dirty = false;
            UpdateTitle();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not save", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Saves the song's analysis into a bundle. A bundle saved over itself in a song folder (next to the
    /// folder's analysis.json) updates that analysis.json first: refreshing the library repacks bundles from
    /// it, and analyzing the song again keeps the names and edited chords it holds.
    /// </summary>
    private async Task SaveAsync(string target)
    {
        var song = _song!;
        var manifest = song.Manifest with { Transpose = song.Transpose };
        var folderAnalysis = Path.Combine(Path.GetDirectoryName(song.BundlePath)!, SongExporter.AnalysisFile);
        if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(song.BundlePath), StringComparison.OrdinalIgnoreCase)
            && File.Exists(folderAnalysis))
        {
            var partial = folderAnalysis + ".partial";
            await using (var stream = File.Create(partial))
                await Blooper.Analyzer.Pipeline.ManifestWriter.SerializeAsync(manifest, stream);
            File.Move(partial, folderAnalysis, overwrite: true);
        }
        await SongBundle.SaveAnalysisAsync(song.BundlePath, manifest, target);
    }

    /// <summary>The .bloop holds the song's key now: the settings need not (<see cref="PlayerSettings.Transpositions"/>), and songs without one open like it.</summary>
    private void KeySaved(LoadedSong song)
    {
        if (song.Transpose is not { } shift) return;
        _settings.Transpositions.Remove($"{song.Info.Artist} - {song.Info.Title}");
        _settings.Transpose = shift != 0 && shift == ChordSheet.WhiteKeyShift(song.Manifest);
        _settings.Save();
    }

    /// <summary>
    /// True when there are no unsaved changes, or the user saves or drops them. Dropped changes still count as
    /// unsaved until another song has replaced this one: loading that can be cancelled.
    /// </summary>
    private bool ConfirmDiscard()
    {
        if (!_dirty || _song is null) return true;
        var answer = MessageBox.Show(this, "The song has changed (key, section names or chords). Save it first?", "Blooper Player",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.Yes)
        {
            // on the thread pool: waiting here for awaits that resume on this thread would hang
            try { Task.Run(() => SaveAsync(_song.BundlePath)).GetAwaiter().GetResult(); KeySaved(_song); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save"); return false; }
            _dirty = false;
        }
        return true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_installingUpdate && _analysisCancel is not null && MessageBox.Show(this, "A song is still being analyzed. Stop it and close?", "Blooper Player",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) { e.Cancel = true; return; }
        if (!_installingUpdate && !ConfirmDiscard()) { e.Cancel = true; return; }
        _analysisCancel?.Cancel();
        _loadCancel?.Cancel();
        _engine?.Dispose();
        _midi?.Dispose();
        _midiOut?.Dispose();
        _synth?.Dispose();
    }

    // ------------------------------------------------------------------ transposing

    /// <summary>Moves the chords to C major / A minor, or back, without remembering it (screenshots).</summary>
    public void SetTranspose(bool on)
    {
        if (_song is null) { _forcedShift = on ? int.MaxValue : 0; return; }
        _forcedShift = null;
        ApplyTranspose(on ? ChordSheet.WhiteKeyShift(_song.Manifest) : 0);
    }

    private int? _forcedShift;  // set before a song is loaded: int.MaxValue = to the white keys

    private string SongKey => $"{_song!.Info.Artist} - {_song.Info.Title}";

    /// <summary>The shift a song opens with: as last chosen for it, else on the white keys if the last song was played there.</summary>
    private int InitialShift()
    {
        var white = ChordSheet.WhiteKeyShift(_song!.Manifest);
        if (_forcedShift is { } forced) return forced == int.MaxValue ? white : forced;
        if (_song.Transpose is { } shift) return Math.Clamp(shift, -6, 6);
        return _settings.Transpose ? white : 0;
    }

    private void ChooseShift(int shift)
    {
        if (_song is null || shift == _shift) return;
        _song.Transpose = shift;  // saved with the song, as its other changes
        _dirty = true;
        UpdateTitle();
        ApplyTranspose(shift);
    }

    /// <summary>
    /// Shows the chords moved by some semitones (-6..+6; as tabs-in-c.pdf for C major / A minor)
    /// and shifts what the keyboard sounds (the player's SoundFont and the MIDI output) that many semitones the
    /// other way, so playing the shown chords sounds the song's key. The song's audio is not changed.
    /// </summary>
    private void ApplyTranspose(int? shift = null)
    {
        if (_context is null || _song is null) return;
        _shift = Math.Clamp(shift ?? InitialShift(), -6, 6);
        var original = ChordSheet.KeyName(_song.Manifest);
        _context.View = _shift == 0 ? _song.Manifest : ChordSheet.Transpose(_song.Manifest, _shift);
        var key = ChordSheet.KeyName(_context.View);
        KeyText.Text = key.Length > 0 ? key : "?";
        KeyCaption.Text = _shift == 0 ? "Key" : $"Key · {Signed(_shift)} from {original}";
        TransposeText.Text = _shift == 0 ? "Transpose" : Signed(_shift);
        TransposeButton.ToolTip = _shift == 0
            ? "Transpose: show the chords in another key (-6 to +6 semitones), with the chords you would play there"
            : $"Chords shown {Math.Abs(_shift)} semitone{(Math.Abs(_shift) == 1 ? "" : "s")} {(_shift > 0 ? "up" : "down")}, in {key}; "
              + $"the keyboard sounds {Math.Abs(_shift)} {(_shift > 0 ? "down" : "up")}, in the song's key. Click to choose another key.";
        _context.Played.Clear();  // judged in the other frame
        _open = null;
        if (_synth is not null) _synth.Transpose = -_shift;
        if (_midiOut is { } output) output.Transpose = -_shift;
        UpdateMidiStatus(null);
        InvalidateLanes();
    }

    private static string Signed(int shift) => shift == 0 ? "0" : shift > 0 ? $"+{shift}" : $"\u2212{-shift}";

    private void OnTransposeButton(object sender, RoutedEventArgs e)
    {
        if (_song is null) return;
        var popup = new Popup
        {
            PlacementTarget = TransposeButton, Placement = PlacementMode.Bottom, StaysOpen = false,
            AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade,
        };
        popup.Child = TransposePanel(shift => { popup.IsOpen = false; ChooseShift(shift); });
        popup.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // right edge under the button's right edge, so it stays on screen
        popup.HorizontalOffset = TransposeButton.ActualWidth - popup.Child.DesiredSize.Width;
        popup.IsOpen = true;
    }

    /// <summary>
    /// The transpose selector: a column per shift from -6 to +6 semitones, headed by the key the song
    /// is in there, listing the song's most played chords (longest first, at most 10) as played in
    /// that key. The current column is marked, and so is the one on the white keys (C major / A minor).
    /// </summary>
    private static readonly Brush BlackKeyBrush = Frozen(Color.FromRgb(0x10, 0x11, 0x14));
    private static readonly Brush BlackKeyEdge = Frozen(Color.FromRgb(0x4A, 0x4E, 0x58));

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Whether a chord's root is a black key (C#, D#, F#, G#, A#).</summary>
    private static bool IsBlackKeyRoot(string label)
        => ChordLabel.RootOf(label) is { Root: 1 or 3 or 6 or 8 or 10 };

    public FrameworkElement TransposePanel(Action<int> choose)
    {
        var manifest = _song!.Manifest;
        var chords = ChordSheet.MostPlayedChords(manifest);
        var white = ChordSheet.WhiteKeyShift(manifest);
        var text = (Brush)FindResource("Text");
        var dim = (Brush)FindResource("Dim");
        var accent = (Brush)FindResource("Accent");
        var grid = new Grid { Margin = new Thickness(8) };
        for (var shift = -6; shift <= 6; shift++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var moved = shift == 0 ? manifest : ChordSheet.Transpose(manifest, shift);
            var key = moved.Scales.FirstOrDefault()?.Scale;
            var current = shift == _shift;
            var column = new StackPanel { Margin = new Thickness(6, 6, 6, 8) };
            column.Children.Add(new TextBlock
            {
                Text = shift == 0 ? "as is" : Signed(shift), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = current ? Brushes.White : dim,
            });
            column.Children.Add(new TextBlock
            {
                Text = ChordSheet.KeyName(moved) is { Length: > 0 } name ? name : "?", FontSize = 14, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, Foreground = current ? Brushes.White : text, Margin = new Thickness(0, 2, 0, 0),
            });
            column.Children.Add(new TextBlock
            {
                Text = shift == white ? "white keys" : " ", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = current ? Brushes.White : dim, Margin = new Thickness(0, 0, 0, 4),
            });
            column.Children.Add(new Border { Height = 1, Background = current ? Brushes.White : (Brush)FindResource("Line"), Opacity = 0.5, Margin = new Thickness(0, 0, 0, 4) });
            foreach (var label in chords)
            {
                var played = ChordSheet.Transpose(label, shift);
                var black = IsBlackKeyRoot(played);
                // a chord on a black key's root sits on a dark chip, like the key itself
                column.Children.Add(new Border
                {
                    Child = new TextBlock
                    {
                        Text = ChordSheet.ChordName(played, key, false), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center,
                        Foreground = current ? Brushes.White : text,
                    },
                    Background = black ? BlackKeyBrush : Brushes.Transparent, BorderBrush = black ? BlackKeyEdge : Brushes.Transparent,
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(0, 1, 0, 1),
                    ToolTip = black ? "Its root is a black key" : null,
                });
            }
            var normal = current ? accent : Brushes.Transparent;
            var hover = new SolidColorBrush(Color.FromRgb(0x43, 0x48, 0x56));
            var cell = new Border
            {
                Child = column, CornerRadius = new CornerRadius(4), Background = normal, Cursor = Cursors.Hand, MinWidth = 86,
                ToolTip = shift == 0 ? "The chords as the song is played" : $"Chords shown {Math.Abs(shift)} semitone{(Math.Abs(shift) == 1 ? "" : "s")} {(shift > 0 ? "up" : "down")}; the keyboard sounds the song's key",
            };
            var chosen = shift;
            cell.MouseEnter += (_, _) => { if (!current) cell.Background = hover; };
            cell.MouseLeave += (_, _) => cell.Background = normal;
            cell.MouseLeftButtonUp += (_, _) => choose(chosen);
            Grid.SetColumn(cell, shift + 6);
            grid.Children.Add(cell);
        }
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = chords.Count > 0 ? "Transpose: the key, and the song's most played chords there (dark: the root is a black key)" : "Transpose: the key (no chords detected)",
            Foreground = dim, FontSize = 11, Margin = new Thickness(14, 10, 14, 0),
        });
        panel.Children.Add(grid);
        return new Border
        {
            Child = panel, Background = (Brush)FindResource("Panel"), BorderBrush = (Brush)FindResource("Line"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
        };
    }

    // ------------------------------------------------------------------ MIDI keyboard

    /// <summary>
    /// The MIDI menu: the input (the keyboard played along with) and the MIDI port its notes are sent
    /// to (a synth, or a virtual port a software synth listens to), if any. Whether the player sounds
    /// the keyboard itself is apart from that (the Sound menu). A keyboard with its own sound can be
    /// both; a loopback, which would feed itself, is found by a test when connecting.
    /// </summary>
    private void OnMidiButton(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MidiButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "MIDI input (keyboard)", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        var inputs = MidiConnection.InputNames();
        if (inputs.Count == 0) menu.Items.Add(new MenuItem { Header = "No MIDI keyboard found", IsEnabled = false });
        foreach (var name in inputs)
        {
            var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = _midi?.Name == name };
            item.Click += (_, _) => ConnectMidi(name, quiet: false);
            menu.Items.Add(item);
        }
        var none = new MenuItem { Header = "None", IsCheckable = true, IsChecked = _midi is null };
        none.Click += (_, _) => DisconnectMidi();
        menu.Items.Add(none);

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "MIDI output (send what you play to)", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        AddOutputItems(menu);
        menu.Items.Add(new Separator());
        menu.Items.Add(SoundBrowserItem());
        menu.IsOpen = true;
    }

    /// <summary>The MIDI outputs to choose from (the MIDI menu and the sound browser).</summary>
    internal void AddOutputItems(ContextMenu menu)
    {
        var noOutput = new MenuItem { Header = "None", IsCheckable = true, IsChecked = _midiOut is null };
        noOutput.Click += (_, _) => DisconnectOutput();
        menu.Items.Add(noOutput);
        foreach (var name in MidiOutput.Names())
        {
            var item = new MenuItem
            {
                Header = name, IsCheckable = true, IsChecked = _midiOut?.Name == name,
                ToolTip = "Send the keyboard's notes to this port, moved back to the song's key when transposing"
                          + (_midi?.Name == name
                              ? ".\nThis is the keyboard you play on: its Local Control is switched off while it is connected, so a key sounds once.\nIf keys still sound twice, it ignores that (the Roland FP-60X does): turn Local Control off in its settings."
                              : ""),
            };
            item.Click += (_, _) => ConnectOutput(name, quiet: false);
            menu.Items.Add(item);
        }
    }

    private void ConnectOutput(string name, bool quiet)
    {
        if (_midiOut?.Name == name) return;
        MidiOutput output;
        try
        {
            output = new MidiOutput(name) { Transpose = -_shift };
        }
        catch (Exception ex)
        {
            if (!quiet)
                MessageBox.Show(this, $"Could not open {name}: {ex.Message}\n\nIs another program using it?", "MIDI",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_midi?.HearsItself(output) == true)
        {
            output.Dispose();
            if (!quiet) ShowLoopMessage(_midi.Name, name);
            return;
        }
        var old = _midiOut;
        _midiOut = output;
        old?.Dispose();
        UpdateLocalControl();
        ApplyOutputTone();
        _settings.MidiOutput = name;
        _settings.Save();
        UpdateMidiButton();
    }

    /// <summary>The keyboard's keys go through the player when it is also the output; otherwise it sounds them itself.</summary>
    private void UpdateLocalControl() => _midiOut?.SetLocalControl(!OutputIsKeyboard);

    private void ShowLoopMessage(string input, string output)
        => MessageBox.Show(this, $"What is sent to {output} comes straight back on {input}, so every key would repeat for ever. "
                                 + "The MIDI output is off; choose another port for it.", "MIDI", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void DisconnectOutput()
    {
        var old = _midiOut;
        _midiOut = null;
        old?.Dispose();
        ApplyOutputTone();
        _settings.MidiOutput = null;
        _settings.Save();
        UpdateMidiButton();
    }

    private void UpdateMidiButton()
    {
        var input = _midi?.Name;
        var output = _midiOut?.Name;
        MidiText.Text = (input, output) switch
        {
            (null, null) => "MIDI",
            (_, null) => input!,
            (null, _) => $"→ {output}",
            _ => $"{input} → {output}",
        };
        MidiButton.ToolTip = (input is null ? "Choose a MIDI keyboard to play along with" : $"Playing along on {input}")
                             + (output is null ? "" : $", sending to {output}");
        UpdateSoundButton();
        _soundBrowser?.Refresh();
    }

    private void ConnectMidi(string name, bool quiet)
    {
        if (_midi?.Name == name) return;
        CloseMidi();
        try
        {
            _midi = new MidiConnection(name);
        }
        catch (Exception ex)
        {
            if (!quiet)
                MessageBox.Show(this, $"Could not open {name}: {ex.Message}\n\nIs another program using it?", "MIDI",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_midiOut is { } output && _midi.HearsItself(output))  // before any key is passed on
        {
            DisconnectOutput();
            if (!quiet) ShowLoopMessage(name, output.Name);
        }
        UpdateLocalControl();
        if (_settings.KeyboardSound == true) EnsureSynth();
        _midi.Note += (note, velocity) =>
        {
            // straight from the MIDI thread: no wait for the UI
            _midiOut?.Note(note, velocity);
            if (_settings.KeyboardSound == true) _synth?.Note(note, velocity);
            var at = _engine?.Position ?? 0;  // song time when the key moved
            Dispatcher.BeginInvoke(() => OnMidiNote(note, velocity, at));
        };
        _midi.Control += (command, data1, data2) =>
        {
            _midiOut?.Control(command, data1, data2);
            _synth?.Control(command, data1, data2);  // also when it is off: a pedal let go meanwhile must not stick
        };
        UpdateMidiButton();
        _settings.MidiDevice = name;
        _settings.Save();
        if (_song is not null) BuildGrid(keepOffset: true);
    }

    // ------------------------------------------------------------------ sound output

    /// <summary>
    /// The Sound menu: the device the song and the player's keyboard sound play through, and whether the
    /// player sounds the keyboard at all (off: only the MIDI output does, if there is one).
    /// </summary>
    private void OnSoundOutputButton(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SoundOutputButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Sound output", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        var chosen = _settings.SoundDevice;
        void Add(string header, SoundDevice? device, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = chosen == device?.Id, IsEnabled = enabled };
            item.Click += (_, _) => ChooseSoundDevice(device);
            menu.Items.Add(item);
        }
        Add("Windows default", null);
        IReadOnlyList<SoundDevice> devices = [];
        try { devices = SoundOutput.Devices(); }
        catch (Exception) { }  // the audio service is not running: only the default is offered
        foreach (var device in devices) Add(device.Name, device);
        if (chosen is not null && devices.All(d => d.Id != chosen))
            Add($"{_settings.SoundDeviceName} (not connected: Windows default is used)", new SoundDevice(chosen, _settings.SoundDeviceName ?? ""), enabled: false);
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "MIDI keyboard", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        menu.Items.Add(KeyboardSoundItem());
        menu.Items.Add(SoundBrowserItem());
        menu.IsOpen = true;
    }

    private void ChooseSoundDevice(SoundDevice? device)
    {
        _settings.SoundDevice = device?.Id;
        _settings.SoundDeviceName = device?.Name;
        _settings.Save();
        UpdateSoundOutputButton();
        try
        {
            _engine?.SetDevice(device?.Id);
            _synth?.Start(device?.Id);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open {device?.Name ?? "the sound output"}: {ex.Message}", "Sound output", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        UpdatePlayGlyph();
    }

    private void UpdateSoundOutputButton()
        => SoundOutputButton.ToolTip = $"Sound output: {_settings.SoundDeviceName ?? "Windows default"}. Click to choose where the song and the keyboard's sound play.";

    /// <summary>On/off for the player sounding the keyboard itself (in the Sound menu and on the MIDI row).</summary>
    private MenuItem KeyboardSoundItem()
    {
        var item = new MenuItem
        {
            Header = "Play the keyboard with the player's sound", IsCheckable = true, IsChecked = _settings.KeyboardSound == true,
            ToolTip = "Turn off when a synth on the MIDI output makes the sound, or to only have your chords judged",
        };
        item.Click += (_, _) => SetKeyboardSound(!KeyboardSoundOn);
        return item;
    }

    // ------------------------------------------------------------------ keyboard sound (SoundFont)

    /// <summary>Opens the SoundFont and the keyboard's audio output, once; a missing font leaves the keyboard silent.</summary>
    private void EnsureSynth()
    {
        if (_synth is not null) return;
        var font = _settings.SoundFont is { } chosen && File.Exists(chosen) ? chosen : Blooper.Tools.ToolBootstrap.DefaultSoundFont;
        if (!File.Exists(font))
        {
            _synthError = "No SoundFont found: run blooper bootstrap, or choose an .sf2 file";
            return;
        }
        try
        {
            _synth = new KeyboardSynth(font);
            _synth.Volume = (float)_settings.SoundVolume;
            _synth.Transpose = -_shift;
            var preset = _synth.Presets.FirstOrDefault(p => p.Bank == _settings.SoundBank && p.Program == _settings.SoundProgram)
                         ?? _synth.Presets.First();
            _synth.Select(preset);
            _synth.Start(_settings.SoundDevice);
            _synthError = null;
        }
        catch (Exception e)
        {
            _synth?.Dispose();
            _synth = null;
            _synthError = $"Could not open the SoundFont or audio output: {e.Message}";
        }
    }

    private Button? _soundButton;
    private string? _followStem;
    private int _followSection = -1;
    private readonly List<ToggleButton> _followButtons = [];

    /// <summary>A section's sound suggestions for a stem; picking one makes it the keyboard's sound and plays the section's first chord with it.</summary>
    private void ShowSuggestions(LaneView lane, int section, Point at)
    {
        var sounds = lane.SoundsIn(section);
        if (sounds.Count == 0 || _song is null) return;
        EnsureSynth();
        var menu = new ContextMenu { PlacementTarget = lane, Placement = PlacementMode.Relative, HorizontalOffset = at.X, VerticalOffset = at.Y };
        menu.Items.Add(new MenuItem
        {
            Header = $"Sounds like the {lane.Stem!.Name} in {_song.Manifest.Chapters[section].DisplayName} ({_song.Manifest.SoundFont})",
            IsEnabled = false,
        });
        foreach (var sound in sounds)
        {
            var preset = _synth?.Presets.FirstOrDefault(p => p.Bank == sound.Bank && p.Program == sound.Program);
            var item = new MenuItem
            {
                Header = $"{sound.Preset}   ·   {preset?.Family ?? ""}",
                IsCheckable = true, IsChecked = preset is not null && preset == _synth?.Preset, IsEnabled = preset is not null,
                ToolTip = $"Match {sound.Score:F2} (closest sounds score 0.6-0.8). Click: play it on the keyboard, and hear the section's first chord with it.",
            };
            item.Click += async (_, _) =>
            {
                if (preset is null || _synth is null) return;
                SelectSound(preset);
                await _synth.AuditionAsync(ChordKeys(FirstChord(section), lane.Stem.Name.Equals("bass", StringComparison.OrdinalIgnoreCase)));
            };
            menu.Items.Add(item);
        }
        if (_synth is null)
            menu.Items.Add(new MenuItem { Header = _synthError ?? "The keyboard sound is off", IsEnabled = false });
        menu.IsOpen = true;
    }

    private (LaneView Lane, int Section, DateTime Until)? _riffPlaying;

    /// <summary>
    /// Plays a section's riff twice on the keyboard sound, at the section's tempo, as it sounds in
    /// the song (not moved to C); a second click stops it.
    /// </summary>
    private void PlayRiff(LaneView lane, int section)
    {
        if (_song is null || lane.RiffIn(section) is not { } riff) return;
        EnsureSynth();
        if (_synth is null) { MessageBox.Show(this, _synthError ?? "The keyboard sound is off.", "Blooper Player"); return; }
        if (_riffPlaying is { } p && p.Lane == lane && p.Section == section && DateTime.Now < p.Until)
        {
            _synth.StopNotes();
            _riffPlaying = null;
            return;
        }
        var chapter = _song.Manifest.Chapters[section];
        var bar = chapter.Measures[Math.Clamp(riff.FirstBar, 0, chapter.Measures.Count - 1)];
        var beat = 60.0 / bar.Bpm;
        var beatsPerBar = Math.Max(bar.Beats.Count, 1);
        var length = riff.Bars * beatsPerBar * beat;
        const int times = 2;
        _synth.PlayNotes(Enumerable.Range(0, times).SelectMany(i =>
            riff.Notes.Select(n => (i * length + n.Beat * beat, n.Beats * beat, n.Midi, 96))));
        _riffPlaying = (lane, section, DateTime.Now.AddSeconds(times * length + 0.5));
    }

    /// <summary>The song's first chord in a section (as it sounds, not as shown in C), or null.</summary>
    private string? FirstChord(int section)
        => _song!.Manifest.Chapters[section].Chords.FirstOrDefault(c => c.Label != "N")?.Label;

    /// <summary>A chord's triad around middle C (a bass: its root, two octaves down); C major when there is none.</summary>
    internal static int[] ChordKeys(string? label, bool bass)
    {
        string[] names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
        var root = 0;
        var minor = false;
        if (label is { Length: > 0 } && label[0] is >= 'A' and <= 'G')
        {
            var n = label.Length > 1 && label[1] is '#' or 'b' ? 2 : 1;
            root = Array.IndexOf(names, label[..1]);
            if (n == 2) root = (root + (label[1] == '#' ? 1 : 11)) % 12;
            var suffix = ChordLabel.Parse(label).Chord[n..];
            minor = suffix.StartsWith('m') && !suffix.StartsWith("maj");
        }
        if (bass) return [36 + root];
        var key = 60 + root;
        if (key > 66) key -= 12;
        return [key, key + (minor ? 3 : 4), key + 7];
    }

    /// <summary>Follow mode: the keyboard takes the followed stem's best match whenever playback enters another section.</summary>
    private void FollowSections(double position)
    {
        if (_followStem is null || _synth is null || _context is null || _engine is not { IsPlaying: true }) return;
        var section = _context.Timeline.SectionAt(position);
        if (section < 0 || section == _followSection) return;
        _followSection = section;
        var best = _song!.Manifest.Chapters[section].Sounds.FirstOrDefault(x => x.Stem.Equals(_followStem, StringComparison.OrdinalIgnoreCase));
        if (best is not null && _synth.Presets.FirstOrDefault(p => p.Bank == best.Bank && p.Program == best.Program) is { } preset && preset != _synth.Preset)
            SelectSound(preset);
    }

    private FrameworkElement SoundButton()
    {
        _soundButton = new Button { Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Top, MaxWidth = 118 };
        _soundButton.Click += (_, _) => ShowSoundBrowser();
        UpdateSoundButton();
        return _soundButton;
    }

    private void UpdateSoundButton()
    {
        if (_soundButton is null) return;
        var on = _settings.KeyboardSound == true;
        var text = on ? _synth?.Preset?.Name ?? "No SoundFont" : OutputTone is { } tone ? $"→ {tone.Name}" : _midiOut is { } port ? $"→ {port.Name}" : "No sound";
        _soundButton.Content = new TextBlock { Text = text, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        _soundButton.ToolTip = !on && OutputTone is { } sent ? $"Keyboard sound: {sent.Name} on {_midiOut?.Name}. Click to change."
            : !on ? "The player does not sound the keyboard (chords are still judged). Click to change."
            : _synthError ?? (_synth is null ? "The keyboard makes no sound here (chords are still judged)" : $"Keyboard sound: {_synth.Preset?.Name} ({_synth.FontName}). Click to change.");
    }

    /// <summary>Makes a preset the keyboard's sound (from the menu, or a section's suggestion).</summary>
    public void SelectSound(SoundPreset preset)
    {
        if (_synth is null) return;
        _synth.Select(preset);
        _settings.SoundBank = preset.Bank;
        _settings.SoundProgram = preset.Program;
        _settings.Save();
        UpdateSoundButton();
        _soundBrowser?.Refresh();
    }

    internal void ChooseSoundFont()
    {
        var dialog = new OpenFileDialog { Filter = "SoundFont (*.sf2)|*.sf2", Title = "Choose a SoundFont" };
        if (dialog.ShowDialog(this) != true) return;
        _settings.SoundFont = dialog.FileName;
        _settings.KeyboardSound = true;
        _settings.Save();
        _synth?.Dispose();
        _synth = null;
        EnsureSynth();
        UpdateSoundButton();
        _soundBrowser?.Refresh();
        if (_song is not null) InvalidateLanes();
    }

    private void DisconnectMidi()
    {
        CloseMidi();
        _settings.MidiDevice = null;
        _settings.Save();
        UpdateMidiButton();
        if (_song is not null) BuildGrid(keepOffset: true);
    }

    private void CloseMidi()
    {
        _midi?.Dispose();
        _midi = null;
        _synth?.AllNotesOff();
        _midiOut?.AllNotesOff();
        UpdateLocalControl();
        _held.Clear();
        _changeAt = null;
        if (_open is not null && _engine is not null) _open.End = _engine.Position;
        _open = null;
    }

    private void OnMidiNote(int note, int velocity, double at)
    {
        if (_midi is null) return;
        if (velocity > 0) _held.Add(note); else _held.Remove(note);
        _lastNoteMs = _clock.Elapsed.TotalMilliseconds;
        _changeAt ??= at;
    }

    /// <summary>Once the keys have settled: the chord now held, judged against the song where the change began.</summary>
    private void ProcessMidi()
    {
        if (_changeAt is not { } at || _clock.Elapsed.TotalMilliseconds - _lastNoteMs < SettleMs) return;
        _changeAt = null;
        var label = PlayedChords.Recognize(_held);
        UpdateMidiStatus(label);
        if (label == _open?.Label) return;
        if (_open is not null) _open.End = Math.Max(_open.Start, at);
        _open = null;
        if (label is not null && _context is not null && _engine is { IsPlaying: true })
        {
            _context.Played.RemoveAll(c => c.Start >= at);  // an earlier pass over this part (loop, seek back)
            _open = new PlayedChord { Start = at, Label = label, Verdict = Judge(label, at) };
            _context.Played.Add(_open);
        }
        _midiLane?.InvalidateVisual();
    }

    /// <summary>
    /// Right when the chord shown at that time (or just before or after it: a change played a
    /// little early or late) is the one played; no verdict where the song has no chord.
    /// </summary>
    private ChordVerdict Judge(string label, double at)
    {
        var verdicts = new[] { at, at + 0.3, at - 0.15 }.Select(t => PlayedChords.Judge(label, ChordAt(t))).ToList();
        if (verdicts.Contains(ChordVerdict.Correct)) return ChordVerdict.Correct;
        return verdicts[0];
    }

    private string? ChordAt(double t)
    {
        foreach (var chapter in _context!.View.Chapters)
            foreach (var span in chapter.Chords)
                if (span.Start.TotalSeconds <= t && t < span.End.TotalSeconds) return span.Label;
        return null;
    }

    private void UpdateMidiStatus(string? held)
    {
        if (_midiStatus is null || _context is null) return;
        var judged = _context.Played.Where(c => c.Verdict != ChordVerdict.NoChordExpected).ToList();
        var key = _context.View.Scales.FirstOrDefault()?.Scale;
        var now = held is null ? "" : ChordSheet.ChordName(held, key, _context.RomanChords);
        var score = judged.Count == 0 ? "" : $"{judged.Count(c => c.Verdict == ChordVerdict.Correct)}/{judged.Count} right";
        _midiStatus.Text = string.Join("  ·  ", new[] { now, score }.Where(x => x.Length > 0));
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !IsBusy && DroppedFiles(e).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        TitleArea.BorderBrush = (Brush)FindResource("Accent");
        TitleArea.BorderThickness = new Thickness(e.Effects == DragDropEffects.Copy ? 2 : 0);
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        TitleArea.BorderThickness = new Thickness(0);
        if (IsBusy) return;
        var files = DroppedFiles(e);
        // a bundle opens at once; songs are analyzed one after another, and the last one done opens
        if (files.FirstOrDefault(f => f.EndsWith(SongBundle.Extension, StringComparison.OrdinalIgnoreCase)) is { } bundle) await LoadAsync(bundle);
        if (files.Where(AnalyzerRun.IsAudio).ToList() is { Count: > 0 } songs) await AnalyzeAsync(songs);
    }

    private static List<string> DroppedFiles(DragEventArgs e)
        => e.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(f => f.EndsWith(SongBundle.Extension, StringComparison.OrdinalIgnoreCase) || AnalyzerRun.IsAudio(f)).ToList()
            : [];

    // ------------------------------------------------------------------ analyzing dropped songs

    private CancellationTokenSource? _analysisCancel;
    private string _analysisTitle = "";
    private string _analysisStep = "";
    private readonly System.Windows.Threading.DispatcherTimer _analysisClock = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _analysisStarted;

    /// <summary>The library dropped songs are analyzed into.</summary>
    private string LibraryFolder => _settings.LibraryFolder
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Blooper");

    /// <summary>Opens a bundle, or analyzes a song file first.</summary>
    public Task OpenAsync(string path)
        => path.EndsWith(SongBundle.Extension, StringComparison.OrdinalIgnoreCase) ? LoadAsync(path) : AnalyzeAsync([path]);

    /// <summary>Analyzes songs one after another, then opens the last one that worked. Cancelling drops the rest.</summary>
    private async Task AnalyzeAsync(IReadOnlyList<string> songs)
    {
        if (IsBusy || _installingUpdate) return;
        string? bundle = null;
        _engine?.Pause();
        if (_song is null) UpdateTitle();  // not an earlier song's error
        using var cancel = _analysisCancel = new CancellationTokenSource();
        _analysisClock.Tick += OnAnalysisClock;
        _analysisClock.Start();
        try
        {
            for (var i = 0; i < songs.Count; i++)
            {
                var waiting = songs.Count - i - 1;
                _analysisTitle = $"Analyzing {Path.GetFileNameWithoutExtension(songs[i])}" + (waiting > 0 ? $"  (then {waiting} more)" : "");
                _analysisStep = "Starting the analyzer";
                _analysisStarted = DateTime.Now;
                UpdateBusy();
                var run = new AnalyzerRun();
                run.Step += step => Dispatcher.BeginInvoke(() => { _analysisStep = step; UpdateBusy(); });
                try { bundle = await run.RunAsync(songs[i], LibraryFolder, cancel.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    MessageBox.Show(this, $"{Path.GetFileName(songs[i])} could not be analyzed.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                        "Blooper Player", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }
        catch (OperationCanceledException) { bundle = null; }
        finally
        {
            _analysisClock.Stop();
            _analysisClock.Tick -= OnAnalysisClock;
            _analysisCancel = null;
            UpdateBusy();
        }
        if (bundle is not null) await LoadAsync(bundle);
    }

    private void OnAnalysisClock(object? sender, EventArgs e) => UpdateBusy();

    // ------------------------------------------------------------------ the grid

    private void BuildGrid(bool keepOffset = false)
    {
        var song = _song!;
        var ctx = _context!;
        LanesGrid.Children.Clear();
        LanesGrid.RowDefinitions.Clear();
        _lanes.Clear();
        _followButtons.Clear();

        var stems = song.Stems.Where(s => !s.IsDrumPart).ToList();
        var ordered = StemOrder.Select(n => stems.FirstOrDefault(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).OfType<StemAudio>()
            .Concat(stems.Where(s => !StemOrder.Contains(s.Name, StringComparer.OrdinalIgnoreCase) && !s.Name.Equals("drums", StringComparison.OrdinalIgnoreCase)))
            .Concat(stems.Where(s => s.Name.Equals("drums", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (song.Manifest.Lyrics?.IsTimed == true) AddRow("Lyrics", LaneKind.Lyrics, null, 46, null);
        AddRow("Chords", LaneKind.Chords, null, 46, ChordTrackButtons());
        _midiLane = null;
        _midiStatus = null;
        if (_midi is not null || _demoMidi)
        {
            _midiStatus = new TextBlock { FontSize = 11, Foreground = (Brush)FindResource("Dim"), TextTrimming = TextTrimming.CharacterEllipsis };
            _midiLane = AddRow("MIDI", LaneKind.Midi, null, 58, SoundButton(), _midiStatus);
            UpdateMidiStatus(null);
        }
        foreach (var stem in ordered)
        {
            var drums = stem.Name.Equals("drums", StringComparison.OrdinalIgnoreCase);
            AddRow(Capitalize(stem.Name), LaneKind.Stem, stem, drums ? 92 : 74, drums ? DrumPartButtons() : null);
        }

        Grid.SetColumn(_overlay, 1);
        Grid.SetRow(_overlay, 0);
        Grid.SetRowSpan(_overlay, Math.Max(1, LanesGrid.RowDefinitions.Count));
        Panel.SetZIndex(_overlay, 10);
        LanesGrid.Children.Add(_overlay);

        BuildHeaders();
        if (!keepOffset)
        {
            ctx.Offset = 0;
            HScroll.Value = 0;
        }
        UpdateScrollBar();
        UpdateTimeSignature(_engine?.Position ?? 0);
    }

    private LaneView AddRow(string name, LaneKind kind, StemAudio? stem, double height, FrameworkElement? extra, FrameworkElement? below = null)
    {
        var row = LanesGrid.RowDefinitions.Count;
        LanesGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });

        var lane = new LaneView
        {
            Context = _context!, Kind = kind, Stem = stem, Alternate = row % 2 == 1,
            WaveBrush = new SolidColorBrush(stem is not null && StemColors.TryGetValue(stem.Name.ToLowerInvariant(), out var c) ? c : Color.FromRgb(0x9A, 0xA0, 0xAD)),
        };
        lane.Seek += OnLaneSeek;
        if (kind == LaneKind.Chords)
        {
            lane.ChordMoved += OnChordMoved;
            lane.ChordMenu += (time, at) => OnChordTrackMenu(lane, time, at);
        }
        if (stem is not null) lane.SoundsClicked += (section, at) => ShowSuggestions(lane, section, at);
        if (stem is not null) lane.RiffClicked += section => PlayRiff(lane, section);
        Grid.SetRow(lane, row);
        Grid.SetColumn(lane, 1);
        LanesGrid.Children.Add(lane);
        _lanes.Add(lane);

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(10, 6, 8, 6) };
        if (kind == LaneKind.Chords)
        {
            // the bulk actions (replace every chord of a name) on the track's header
            header.Background = Brushes.Transparent;  // so all of it takes the click
            header.ToolTip = "Right-click: replace chords in bulk";
            header.MouseRightButtonUp += (_, e) =>
            {
                ShowBulkMenu(header, _engine is { } engine ? SectionAt(engine.Position) : null, e.GetPosition(header));
                e.Handled = true;
            };
        }
        if (stem is not null && _song!.Manifest.Chapters.Any(c => c.Sounds.Any(x => x.Stem.Equals(stem.Name, StringComparison.OrdinalIgnoreCase))))
        {
            var follow = new ToggleButton
            {
                Content = new TextBlock { Text = "\u266A", FontSize = 13 }, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Top, IsChecked = _followStem == stem.Name,
                ToolTip = $"Follow: at each section, switch the keyboard to the sound that best matches the {name.ToLowerInvariant()} there",
            };
            follow.Checked += (_, _) =>
            {
                foreach (var other in _followButtons.Where(b => b != follow)) other.IsChecked = false;
                _followStem = stem.Name;
                _followSection = -1;  // switch at once
            };
            follow.Unchecked += (_, _) => { if (_followStem == stem.Name) _followStem = null; };
            _followButtons.Add(follow);
            DockPanel.SetDock(follow, Dock.Right);
            header.Children.Add(follow);
        }
        if (stem is not null)
        {
            var mute = new ToggleButton { ToolTip = $"Mute {name.ToLowerInvariant()}", Padding = new Thickness(6, 3, 6, 3), VerticalAlignment = VerticalAlignment.Top };
            var glyph = new TextBlock { Style = (Style)FindResource("Glyph"), Text = "\uE767" };
            mute.Content = glyph;
            mute.Checked += (_, _) => { glyph.Text = "\uE74F"; SetMuted(stem.Name, lane, true); };
            mute.Unchecked += (_, _) => { glyph.Text = "\uE767"; SetMuted(stem.Name, lane, false); };
            DockPanel.SetDock(mute, Dock.Right);
            header.Children.Add(mute);
        }
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        if (extra is not null && stem is null)
        {
            // a short row (chords): its control goes to the right of the name
            extra.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(extra, Dock.Right);
            header.Children.Add(extra);
        }
        else if (extra is not null) stack.Children.Add(extra);
        if (below is not null) stack.Children.Add(below);
        header.Children.Add(stack);

        var border = new Border
        {
            Child = header, Background = (Brush)FindResource("Panel"), BorderBrush = (Brush)FindResource("Line"),
            BorderThickness = new Thickness(0, 0, 1, 1),
        };
        Grid.SetRow(border, row);
        Grid.SetColumn(border, 0);
        LanesGrid.Children.Add(border);
        return lane;
    }

    // ------------------------------------------------------------------ chord playback

    private ChordPlayer? _chordPlayer;

    private ChordPattern CurrentChordPattern() => new(
        Enum.TryParse<ChordStyle>(_settings.ChordStyle, out var style) ? style : ChordStyle.Block,
        Math.Clamp(_settings.ChordOctave, ChordPattern.MinOctave, ChordPattern.MaxOctave),
        _settings.ChordNotesPerBeat is 1 or 2 or 4 ? _settings.ChordNotesPerBeat : 2);

    /// <summary>The chord track's header buttons: play the chords (on/off), how to play them, names or numerals.</summary>
    private FrameworkElement ChordTrackButtons()
    {
        var play = new ToggleButton
        {
            Content = new TextBlock { Text = "\u266B", FontSize = 13 }, Style = (Style)FindResource("Small"),
            Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 3, 0), IsChecked = _settings.PlayChords,
            ToolTip = "Play the chords along with the song, to check them by ear (the keyboard's sound)",
        };
        play.Checked += (_, _) => { _settings.PlayChords = true; _settings.Save(); UpdateChordPlayback(tell: true); };
        play.Unchecked += (_, _) => { _settings.PlayChords = false; _settings.Save(); UpdateChordPlayback(tell: false); };
        if (_settings.PlayChords && !UpdateChordPlayback(tell: false)) play.IsChecked = false;
        var pattern = new Button
        {
            Content = new TextBlock { Style = (Style)FindResource("Glyph"), Text = "\uE70D", FontSize = 10 },
            Padding = new Thickness(4, 3, 4, 3), Margin = new Thickness(0, 0, 3, 0), Focusable = false,
            ToolTip = "How the chords are played: held or as an arpeggio, and in which octave",
        };
        pattern.Click += (_, _) => ShowChordPatternMenu(pattern);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        panel.Children.Add(play);
        panel.Children.Add(pattern);
        panel.Children.Add(ChordModeButton());
        _chordPlayButton = play;
        return panel;
    }

    private ToggleButton? _chordPlayButton;

    /// <summary>
    /// Starts or stops playing the chords as the settings say, with the song's chords now (in its own key).
    /// False when they cannot be heard (no keyboard sound); with <paramref name="tell"/> the user is told why.
    /// </summary>
    private bool UpdateChordPlayback(bool tell)
    {
        if (!_settings.PlayChords || _song is null || NoMidi)  // NoMidi: a snapshot, no sound
        {
            _chordPlayer?.Silence();
            _chordPlayer = null;
            return true;
        }
        EnsureSynth();
        if (_synth is null)
        {
            if (tell)
            {
                MessageBox.Show(this, _synthError ?? "The keyboard sound is not available.", "Blooper Player");
                _chordPlayButton!.IsChecked = false;
            }
            return false;
        }
        if (_chordPlayer?.Synth != _synth) { _chordPlayer?.Silence(); _chordPlayer = new ChordPlayer(_synth); }
        _chordPlayer.SetNotes(CurrentChordPattern().Notes(_song.Manifest));
        return true;
    }

    private void ShowChordPatternMenu(FrameworkElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        var current = CurrentChordPattern();
        void Set(Action change)
        {
            change();
            _settings.Save();
            UpdateChordPlayback(tell: false);
        }
        MenuItem Item(string header, bool on, Action change, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = on, IsEnabled = enabled };
            item.Click += (_, _) => Set(change);
            return item;
        }
        menu.Items.Add(new MenuItem { Header = "Play the chords as", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        foreach (var (style, name) in new[]
                 {
                     (ChordStyle.Block, "A chord, held"), (ChordStyle.ArpeggioUp, "Arpeggio up"),
                     (ChordStyle.ArpeggioDown, "Arpeggio down"), (ChordStyle.ArpeggioUpDown, "Arpeggio up and down"),
                 })
            menu.Items.Add(Item(name, current.Style == style, () => _settings.ChordStyle = style.ToString()));
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Arpeggio notes", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        foreach (var (per, name) in new[] { (1, "One a beat"), (2, "Two a beat (eighths)"), (4, "Four a beat (sixteenths)") })
            menu.Items.Add(Item(name, current.NotesPerBeat == per, () => _settings.ChordNotesPerBeat = per, current.Style != ChordStyle.Block));
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Octave", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        for (var octave = ChordPattern.MaxOctave; octave >= ChordPattern.MinOctave; octave--)
        {
            var o = octave;
            var name = o == 0 ? "As written (from C3)" : $"{(o > 0 ? "+" : "\u2212")}{Math.Abs(o)} octave{(Math.Abs(o) > 1 ? "s" : "")} {(o > 0 ? "up" : "down")}";
            menu.Items.Add(Item(name, current.Octave == o, () => _settings.ChordOctave = o));
        }
        menu.IsOpen = true;
    }

    private FrameworkElement ChordModeButton()
    {
        // shows the current view: chord names (C#) or Roman numerals (IV)
        var button = new ToggleButton { Content = "C#", Style = (Style)FindResource("Small"), Padding = new Thickness(6, 3, 6, 3), FontSize = 12, Margin = new Thickness(0),
            ToolTip = "Chord names (C#) or Roman numerals in the key (IV)", MinWidth = 34 };
        button.Checked += (_, _) => { button.Content = "IV"; _context!.RomanChords = true; InvalidateLanes(); UpdateMidiStatus(PlayedChords.Recognize(_held)); };
        button.Unchecked += (_, _) => { button.Content = "C#"; _context!.RomanChords = false; InvalidateLanes(); UpdateMidiStatus(PlayedChords.Recognize(_held)); };
        return button;
    }

    private FrameworkElement? DrumPartButtons()
    {
        var parts = _song!.Stems.Where(s => s.IsDrumPart).ToList();
        if (parts.Count == 0) return null;
        var panel = new WrapPanel();
        foreach (var part in parts)
        {
            var button = new ToggleButton
            {
                Content = DrumPartNames.GetValueOrDefault(part.Name.ToLowerInvariant(), Capitalize(part.Name[6..])),
                Style = (Style)FindResource("Small"), IsChecked = true, ToolTip = "Click to mute or unmute this drum",
            };
            button.Checked += (_, _) => { _mutedDrumParts.Remove(part.Name); ApplyGains(); };
            button.Unchecked += (_, _) => { _mutedDrumParts.Add(part.Name); ApplyGains(); };
            panel.Children.Add(button);
        }
        return panel;
    }

    private void SetMuted(string stem, LaneView lane, bool muted)
    {
        if (muted) _mutedStems.Add(stem); else _mutedStems.Remove(stem);
        lane.Muted = muted;
        ApplyGains();
    }

    /// <summary>
    /// Stem gains: muted stems 0. Drums: the full drum stem plays; a muted part is subtracted from
    /// it (gain -1), so what the parts do not cover stays; a muted drums row silences all of it.
    /// </summary>
    private void ApplyGains()
    {
        if (_engine is null || _song is null) return;
        var drumsMuted = _mutedStems.Contains("drums");
        foreach (var stem in _song.Stems)
        {
            float gain = stem.IsDrumPart
                ? (drumsMuted || !_mutedDrumParts.Contains(stem.Name) ? 0 : -1)
                : _mutedStems.Contains(stem.Name) ? 0 : 1;
            _engine.SetGain(stem.Name, gain);
        }
    }

    private void BuildHeaders()
    {
        ColumnHeaders.Children.Clear();
        _headers.Clear();
        var t = _context!.Timeline;
        for (var s = 0; s < t.Sections.Count; s++)
        {
            var section = s;
            var play = new Button { Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(0, 0, 6, 0), ToolTip = "Play from this section" };
            play.Content = new TextBlock { Style = (Style)FindResource("Glyph"), Text = "\uE768", FontSize = 11 };
            play.Click += (_, _) => PlaySection(section);

            var name = new TextBlock
            {
                Text = _song!.Manifest.Chapters[section].DisplayName, FontSize = 13, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                Cursor = Cursors.IBeam, ToolTip = "Click to rename this section",
            };
            var bars = new TextBlock
            {
                Text = $"{t.Sections[section].Measures.Count(m => !m.Pickup)}", Foreground = (Brush)FindResource("Dim"), FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), ToolTip = "bars",
            };
            var panel = new DockPanel { Margin = new Thickness(6, 0, 4, 0) };
            DockPanel.SetDock(play, Dock.Left);
            DockPanel.SetDock(bars, Dock.Right);
            panel.Children.Add(play);
            panel.Children.Add(bars);
            panel.Children.Add(name);
            name.MouseLeftButtonUp += (_, _) => BeginRename(section, panel, name);

            var box = new Border
            {
                Child = panel, Height = 38, BorderBrush = new SolidColorBrush(Color.FromRgb(0x8A, 0x8F, 0x9C)),
                BorderThickness = new Thickness(2, 0, 0, 1),
                Background = new SolidColorBrush(section % 2 == 0 ? Color.FromRgb(0x30, 0x33, 0x3B) : Color.FromRgb(0x2B, 0x2E, 0x35)),
            };
            ColumnHeaders.Children.Add(box);
            _headers.Add((section, box));
        }
        if (t.HasIntro) AddEdgeHeader(IntroHeader, "Intro", t.Span(TimelinePart.Intro).Start);
        if (t.HasOutro) AddEdgeHeader(OutroHeader, "Outro", t.Span(TimelinePart.Outro).Start);
        PositionHeaders();
    }

    // header ids of the intro and outro (sections have their index)
    private const int IntroHeader = -1;
    private const int OutroHeader = -2;

    /// <summary>The header of the intro or outro: sound without a beat before the first bar or after the last, not a section.</summary>
    private void AddEdgeHeader(int id, string text, double start)
    {
        var play = new Button { Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(0, 0, 6, 0), ToolTip = $"Play from the {text.ToLowerInvariant()}" };
        play.Content = new TextBlock { Style = (Style)FindResource("Glyph"), Text = "\uE768", FontSize = 11 };
        play.Click += (_, _) =>
        {
            if (_engine is null) return;
            _engine.PlayFrom(start);
            UpdatePlayGlyph();
        };
        var name = new TextBlock
        {
            Text = text, FontSize = 13, FontStyle = FontStyles.Italic, Foreground = (Brush)FindResource("Dim"),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = "No beat was found here, so it has no bars",
        };
        var note = new TextBlock
        {
            Text = "no beat", Foreground = (Brush)FindResource("Dim"), FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
        };
        var panel = new DockPanel { Margin = new Thickness(6, 0, 4, 0) };
        DockPanel.SetDock(play, Dock.Left);
        DockPanel.SetDock(note, Dock.Right);
        panel.Children.Add(play);
        panel.Children.Add(note);
        panel.Children.Add(name);
        var box = new Border
        {
            Child = panel, Height = 38, BorderBrush = new SolidColorBrush(Color.FromRgb(0x8A, 0x8F, 0x9C)),
            BorderThickness = new Thickness(id == IntroHeader ? 0 : 2, 0, 0, 1),
            Background = new SolidColorBrush(Color.FromRgb(0x25, 0x27, 0x2D)),
        };
        ColumnHeaders.Children.Add(box);
        _headers.Add((id, box));
    }

    private void BeginRename(int section, DockPanel panel, TextBlock name)
    {
        var box = new TextBox
        {
            Text = name.Text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 0, 2, 0),
            Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1E, 0x22)), Foreground = (Brush)FindResource("Text"),
            CaretBrush = Brushes.White, BorderBrush = (Brush)FindResource("Accent"),
        };
        var index = panel.Children.IndexOf(name);
        panel.Children.RemoveAt(index);
        panel.Children.Insert(index, box);
        box.Focus();
        box.SelectAll();
        var done = false;
        void Finish(bool commit)
        {
            if (done) return;
            done = true;
            if (commit) Rename(section, box.Text);
            name.Text = _song!.Manifest.Chapters[section].DisplayName;
            var at = panel.Children.IndexOf(box);
            panel.Children.RemoveAt(at);
            panel.Children.Insert(at, name);
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Finish(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { Finish(false); e.Handled = true; }
        };
        box.LostKeyboardFocus += (_, _) => Finish(true);
    }

    private void Rename(int section, string text)
    {
        var song = _song!;
        var chapters = song.Manifest.Chapters.ToList();
        // the letter or the analyzer's name typed back is no name of the user's
        var name = string.IsNullOrWhiteSpace(text) || text.Trim() == chapters[section].Label
            || text.Trim() == chapters[section].AutoName ? null : text.Trim();
        if (chapters[section].Name == name) return;
        chapters[section] = chapters[section] with { Name = name };
        song.Manifest = song.Manifest with { Chapters = chapters };
        _dirty = true;
        UpdateTitle();
    }

    private void PositionHeaders()
    {
        if (_context is null) return;
        foreach (var (section, box) in _headers)
        {
            var (x, width) = section switch
            {
                IntroHeader => _context.Timeline.IntroBox,
                OutroHeader => _context.Timeline.OutroBox,
                _ => _context.Timeline.SectionBox(section),
            };
            var left = x - _context.Offset;
            Canvas.SetLeft(box, left);
            box.Width = Math.Max(0, width);
            // a section that starts left of the view keeps its name and play button in sight
            var pin = Math.Clamp(-left, 0, Math.Max(0, width - 140));
            ((FrameworkElement)box.Child).Margin = new Thickness(6 + pin, 0, 4, 0);
        }
    }

    private double ViewportWidth => Math.Max(1, ColumnHeaders.ActualWidth);

    private void UpdateScrollBar()
    {
        if (_context is null) { HScroll.Maximum = 0; return; }
        var view = ViewportWidth;
        HScroll.Maximum = Math.Max(0, _context.Timeline.TotalWidth - view);
        HScroll.ViewportSize = view;
        HScroll.LargeChange = view * 0.8;
        HScroll.SmallChange = _context.Timeline.BarWidth;
        _overlay.Height = LanesGrid.ActualHeight;
    }

    private void OnHScroll(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_context is null) return;
        _context.Offset = e.NewValue;
        PositionHeaders();
        InvalidateLanes();
    }

    private void SetOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, HScroll.Maximum);
        if (Math.Abs(offset - HScroll.Value) > 0.25) HScroll.Value = offset;
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (_context is null) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // zoom around the mouse
            var mouseX = Math.Max(0, e.GetPosition(ColumnHeaders).X);
            var time = _context.Timeline.XToTime(_context.Offset + mouseX);
            _context.Timeline.BarWidth = Math.Clamp(_context.Timeline.BarWidth * (e.Delta > 0 ? 1.15 : 1 / 1.15), 30, 600);
            UpdateScrollBar();
            SetOffset(_context.Timeline.TimeToX(time) - mouseX);
            PositionHeaders();
            InvalidateLanes();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            SetOffset(HScroll.Value - e.Delta);
            e.Handled = true;
        }
    }

    /// <summary>Scrolls through the song 40 px a frame and times each frame (layout and drawing on the UI thread).</summary>
    public async Task<string> ScrollBenchAsync()
    {
        var times = new List<double>();
        var watch = new System.Diagnostics.Stopwatch();
        for (var offset = 0.0; offset < HScroll.Maximum && times.Count < 400; offset += 40)
        {
            watch.Restart();
            SetOffset(offset);
            UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Render);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        return $"{times.Count} frames, {ActualWidth:F0}x{ActualHeight:F0}: median {times[times.Count / 2]:F1} ms, "
               + $"90% {times[(int)(times.Count * 0.9)]:F1} ms, max {times[^1]:F1} ms\n";
    }

    private void InvalidateLanes()
    {
        foreach (var lane in _lanes) lane.InvalidateVisual();
    }

    // ------------------------------------------------------------------ playback

    private void OnPlayPause(object sender, RoutedEventArgs e) => TogglePlay();

    /// <summary>Starts playing (BLOOPER_AUTOPLAY, for diagnosing playback).</summary>
    public void StartPlayback()
    {
        if (_engine is { IsPlaying: false }) TogglePlay();
    }

    private void TogglePlay()
    {
        if (_engine is null) return;
        if (_engine.IsPlaying) _engine.Pause(); else _engine.Play();
        UpdatePlayGlyph();
    }

    private void UpdatePlayGlyph() => PlayGlyph.Text = _engine?.IsPlaying == true ? "\uE769" : "\uE768";

    private void OnStop(object sender, RoutedEventArgs e)
    {
        _engine?.Stop();
        SetOffset(0);
        UpdatePlayGlyph();
    }

    private void PlaySection(int section)
    {
        if (_engine is null) return;
        _engine.PlaySection(section);
        UpdatePlayGlyph();
    }

    private void OnLaneSeek(double time) => _engine?.Seek(time);

    // ------------------------------------------------------------------ editing

    // the song's analysis before each edit, latest last (Ctrl+Z)
    private readonly Stack<AnalysisManifest> _undo = new();

    private void OnEditMode(object sender, RoutedEventArgs e)
    {
        var on = EditButton.IsChecked == true;
        EditText.Text = on ? "Editing" : "Edit";
        if (_context is null) return;
        _context.EditMode = on;
        InvalidateLanes();
    }

    /// <summary>Applies an edit to the song's analysis (unless it changes nothing), remembering the one before for undo.</summary>
    private void Edit(Func<AnalysisManifest, AnalysisManifest> edit)
    {
        if (_song is null) return;
        var before = _song.Manifest;
        var after = edit(before);
        if (ReferenceEquals(after, before)) return;
        _undo.Push(before);
        _song.Manifest = after;
        AfterEdit();
    }

    private void Undo()
    {
        if (_song is null || _undo.Count == 0) return;
        _song.Manifest = _undo.Pop();
        AfterEdit();
    }

    private void AfterEdit()
    {
        _dirty = true;
        UpdateTitle();
        // the chords as shown (moved to the chosen key), without touching the rest of the transpose state
        _context!.View = _shift == 0 ? _song!.Manifest : ChordSheet.Transpose(_song!.Manifest, _shift);
        InvalidateLanes();
        if (_chordPlayer is not null) UpdateChordPlayback(tell: false);  // play the edited chords
    }

    private void OnChordMoved(double start, double to)
        => Edit(m => ChordEditor.MoveChange(m, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(to)));

    /// <summary>
    /// The right mouse button on the chord track. In edit mode on a chord: change that chord, or replace
    /// every chord like it; otherwise (play mode) the bulk actions.
    /// </summary>
    private void OnChordTrackMenu(LaneView lane, double time, Point at)
    {
        if (_context is null) return;
        if (_context.EditMode && ChordEditor.RunAt(_context.View, TimeSpan.FromSeconds(time)) is { } run)
            ShowChordMenu(lane, run, time, at);
        else ShowBulkMenu(lane, SectionAt(time), at);
    }

    private int? SectionAt(double time)
    {
        var i = _context!.View.Chapters.ToList().FindIndex(c => c.Start.TotalSeconds <= time && time < c.End.TotalSeconds);
        return i < 0 ? null : i;
    }

    private string ChordMenuName(string label)
        => label == "N" ? "no chord" : ChordSheet.ChordName(label, _context!.View.Scales.FirstOrDefault()?.Scale, false);

    /// <summary>
    /// Adds the chords one can choose to <paramref name="parent"/>: the key's own chords, the same root as
    /// <paramref name="current"/> in another quality, any root and quality, and no chord. Chords are offered
    /// (and named) as shown, in the chosen key; <paramref name="choose"/> gets them in the song's key.
    /// </summary>
    private void AddChordChoices(ItemsControl parent, string current, Action<string> choose)
    {
        var key = _context!.View.Scales.FirstOrDefault()?.Scale;
        MenuItem Choice(string label)
        {
            var item = new MenuItem { Header = ChordMenuName(label), IsCheckable = true, IsChecked = label == current };
            if (key is not null && label != "N") item.InputGestureText = ChordSheet.ChordName(label, key, true);
            item.Click += (_, _) => choose(ChordSheet.Transpose(label, -_shift));
            return item;
        }
        void Caption(string text)
        {
            if (parent.Items.Count > 0) parent.Items.Add(new Separator());
            parent.Items.Add(new MenuItem { Header = text, IsEnabled = false });
        }
        if (key is not null)
        {
            Caption($"In {ChordSheet.KeyName(_context.View)}");
            foreach (var label in ChordEditor.Diatonic(key)) parent.Items.Add(Choice(label));
        }
        if (ChordLabel.RootOf(current) is { } root)
        {
            Caption($"On {ChordMenuName(ChordLabel.NoteNames[root.Root])}");
            foreach (var quality in ChordEditor.Qualities) parent.Items.Add(Choice(ChordLabel.NoteNames[root.Root] + quality));
        }
        parent.Items.Add(new Separator());
        var other = new MenuItem { Header = "Other chord" };
        foreach (var note in ChordLabel.NoteNames)
        {
            var byRoot = new MenuItem { Header = ChordMenuName(note) };
            foreach (var quality in ChordEditor.Qualities) byRoot.Items.Add(Choice(note + quality));
            other.Items.Add(byRoot);
        }
        parent.Items.Add(other);
        parent.Items.Add(Choice("N"));
    }

    private ContextMenu MenuAt(FrameworkElement target, Point at)
        => new() { PlacementTarget = target, Placement = PlacementMode.Relative, HorizontalOffset = at.X, VerticalOffset = at.Y };

    private static MenuItem Caption(string text) => new() { Header = text, IsEnabled = false, FontWeight = FontWeights.SemiBold };

    private void AddUndo(ContextMenu menu)
    {
        if (_undo.Count == 0) return;
        menu.Items.Add(new Separator());
        var undo = new MenuItem { Header = "Undo", InputGestureText = "Ctrl+Z" };
        undo.Click += (_, _) => Undo();
        menu.Items.Add(undo);
    }

    /// <summary>Edit mode, the right mouse button on a chord: change it over its whole length, or every chord like it.</summary>
    private void ShowChordMenu(LaneView lane, ChordEditor.Run run, double time, Point at)
    {
        var menu = MenuAt(lane, at);
        var name = ChordMenuName(run.Label);
        menu.Items.Add(Caption($"Change {name} at {(int)run.Start.TotalMinutes}:{run.Start.Seconds:00} to"));
        menu.Items.Add(new Separator());
        AddChordChoices(menu, run.Label, label => Edit(m => ChordEditor.Change(m, run.Start, label)));
        if (run.Label != "N")
        {
            menu.Items.Add(new Separator());
            AddReplaceAll(menu, run.Label, null, $"Replace every {name}");
            if (SectionAt(time) is { } section)
                AddReplaceAll(menu, run.Label, section, $"Replace every {name} in {_context!.View.Chapters[section].DisplayName}");
        }
        AddUndo(menu);
        menu.IsOpen = true;
    }

    /// <summary>
    /// Bulk actions on the chord track (its header, or the track in play mode): replace every chord of one
    /// name with another, in the whole song or in one section. Chords change only in edit mode.
    /// </summary>
    private void ShowBulkMenu(FrameworkElement target, int? section, Point at)
    {
        if (_context is null) return;
        var menu = MenuAt(target, at);
        menu.Items.Add(Caption("Replace chords"));
        if (!_context.EditMode)
        {
            var edit = new MenuItem { Header = "Switch to edit mode to change chords" };
            edit.Click += (_, _) => EditButton.IsChecked = true;
            menu.Items.Add(edit);
        }
        menu.Items.Add(new Separator());
        var used = ChordEditor.Used(_context.View);
        if (used.Count == 0) menu.Items.Add(new MenuItem { Header = "(no chords)", IsEnabled = false });
        foreach (var (label, count) in used)
            AddReplaceAll(menu, label, null, $"Every {ChordMenuName(label)}  ({count}×)");
        if (section is { } s)
        {
            var sectionChords = ChordEditor.Used(_context.View, new HashSet<int> { s });
            if (sectionChords.Count > 0)
            {
                var only = new MenuItem { Header = $"Only in {_context.View.Chapters[s].DisplayName}" };
                foreach (var (label, count) in sectionChords)
                    AddReplaceAll(only, label, s, $"Every {ChordMenuName(label)}  ({count}×)");
                menu.Items.Add(new Separator());
                menu.Items.Add(only);
            }
        }
        AddUndo(menu);
        menu.IsOpen = true;
    }

    /// <summary>A "replace every <paramref name="from"/> with ..." item (in one section, or the whole song when null).</summary>
    private void AddReplaceAll(ItemsControl parent, string from, int? section, string header)
    {
        var item = new MenuItem { Header = header, IsEnabled = _context!.EditMode };
        item.Items.Add(Caption($"{header} with"));
        item.Items.Add(new Separator());
        var songFrom = ChordSheet.Transpose(from, -_shift);
        IReadOnlySet<int>? only = section is { } s ? new HashSet<int> { s } : null;
        AddChordChoices(item, from, to => Edit(m => ChordEditor.ReplaceAll(m, songFrom, to, only)));
        parent.Items.Add(item);
    }

    private void OnLoopChanged(object sender, RoutedEventArgs e)
    {
        if (_engine is null || sender is not RadioButton { Tag: string tag }) return;
        _engine.Loop = Enum.Parse<LoopMode>(tag);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_installingUpdate) { e.Handled = e.Key != Key.System; return; }
        if (IsBusy)
        {
            if (e.Key == Key.Escape) OnCancelBusy(sender, e);
            // no shortcuts for the disabled controls; Alt+F4 still closes the window
            e.Handled = e.Key != Key.System;
            return;
        }
        if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBox)
        {
            TogglePlay();
            e.Handled = true;
        }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox && _undo.Count > 0)
        {
            Undo();
            e.Handled = true;
        }
        else if (e.Key is Key.OemOpenBrackets or Key.OemCloseBrackets && Keyboard.FocusedElement is not TextBox && _engine is not null)
        {
            // one step slower or faster along the menu's speeds
            var now = _engine.Speed;
            var next = e.Key == Key.OemOpenBrackets
                ? SpeedSteps.Where(s => s < now - 1e-6).DefaultIfEmpty(SpeedSteps[0]).Max()
                : SpeedSteps.Where(s => s > now + 1e-6).DefaultIfEmpty(SpeedSteps[^1]).Min();
            ChooseSpeed(next);
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------ speed

    private static readonly double[] SpeedSteps = [0.5, 0.6, 0.7, 0.75, 0.8, 0.85, 0.9, 0.95, 1, 1.1, 1.25];

    private void OnSpeedButton(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var menu = new ContextMenu { PlacementTarget = SpeedButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Speed (pitch stays)", IsEnabled = false, FontWeight = FontWeights.SemiBold });
        foreach (var speed in SpeedSteps.Reverse())
        {
            var item = new MenuItem
            {
                Header = speed == 1 ? "100%  as recorded" : $"{speed * 100:0}%",
                IsCheckable = true, IsChecked = Math.Abs(_engine.Speed - speed) < 1e-6,
            };
            var chosen = speed;
            item.Click += (_, _) => ChooseSpeed(chosen);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>Sets the playback speed and remembers it for this song.</summary>
    private void ChooseSpeed(double speed)
    {
        if (_engine is null || _song is null) return;
        _engine.Speed = speed;
        if (Math.Abs(speed - 1) < 1e-6) _settings.Speeds.Remove(SongKey); else _settings.Speeds[SongKey] = speed;
        _settings.Save();
        UpdateSpeedButton();
    }

    private void UpdateSpeedButton()
    {
        var speed = _engine?.Speed ?? 1;
        SpeedText.Text = $"{speed * 100:0}%";
        SpeedText.Foreground = Math.Abs(speed - 1) < 1e-6 ? (Brush)FindResource("Text") : (Brush)FindResource("Accent");
    }

    // ------------------------------------------------------------------ volume

    private void OnVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _settings.SongVolume = e.NewValue;
        if (_engine is not null) _engine.Volume = e.NewValue;
        VolumeText.Text = $"{e.NewValue * 100:0}%";
    }

    private void OnVolumeSet(object sender, MouseButtonEventArgs e) => _settings.Save();

    private void OnVolumeWheel(object sender, MouseWheelEventArgs e)
    {
        VolumeSlider.Value = Math.Round(VolumeSlider.Value + Math.Sign(e.Delta) * 0.05, 2);
        _settings.Save();
        e.Handled = true;
    }

    /// <summary>Sets the play position without playing (for screenshots and tests).</summary>
    public void ShowPosition(double seconds)
    {
        _engine?.Seek(seconds);
        if (_context is not null) SetOffset(_context.Timeline.TimeToX(seconds) - AutoScrollAt * ViewportWidth);
        OnFrame(this, EventArgs.Empty);
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        ProcessMidi();
        if (_engine is null || _context is null) return;
        if (_open is not null && !_engine.IsPlaying)
        {
            _open.End = Math.Max(_open.Start, _engine.Position);  // paused or stopped: the held chord ends there
            _open = null;
        }
        _engine.Tick(() => { SetOffset(0); UpdatePlayGlyph(); });
        var position = _engine.Position;
        _context.Position = position;
        FollowSections(position);
        if (_chordPlayer is { } chords)
        {
            if (chords.Synth != _synth) UpdateChordPlayback(tell: false);  // another SoundFont was chosen
            _chordPlayer?.Update(position, _engine.IsPlaying);
        }
        var t = _context.Timeline;
        var x = t.TimeToX(position);
        var view = ViewportWidth;

        // keep the play position at 20%, unless a looped bar or section fits on screen as it is
        if (_engine.IsPlaying)
        {
            var keep = false;
            if (_engine.LoopRegion is var (ls, le) && _engine.Loop is LoopMode.Bar or LoopMode.Section)
            {
                var x0 = t.TimeToX(ls);
                var x1 = t.TimeToX(le);
                keep = x0 >= _context.Offset && x1 <= _context.Offset + view;
            }
            if (!keep) SetOffset(x - AutoScrollAt * view);
        }

        var px = x - _context.Offset;
        _playhead.Visibility = px >= -2 && px <= view ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(_playhead, px - 1);
        _playhead.Height = LanesGrid.ActualHeight;
        if (_engine.LoopRegion is var (start, end) && _engine.Loop != LoopMode.Off)
        {
            var x0 = t.TimeToX(start) - _context.Offset;
            _loopShade.Visibility = Visibility.Visible;
            Canvas.SetLeft(_loopShade, x0);
            _loopShade.Width = Math.Max(0, t.TimeToX(end) - _context.Offset - x0);
            _loopShade.Height = LanesGrid.ActualHeight;
        }
        else _loopShade.Visibility = Visibility.Collapsed;

        if (Math.Abs(position - _lastPosition) > 0.01 || _context.Offset != _lastOffset)
        {
            // lyrics and chords highlight what is playing
            foreach (var lane in _lanes.Where(l => l.Kind != LaneKind.Stem)) lane.InvalidateVisual();
            if (_open is not null) UpdateMidiStatus(_open.Label);
            _lastPosition = position;
            _lastOffset = _context.Offset;
            TimeText.Text = $"{Clock(position, true)} / {Clock(_engine.Duration, false)}";
            UpdateTimeSignature(position);
        }
        if (PlayGlyph.Text == "\uE769" != _engine.IsPlaying) UpdatePlayGlyph();
    }

    private void UpdateTimeSignature(double position)
    {
        var t = _context!.Timeline;
        var bar = t.BarAt(position);
        if (bar < 0) { TimeSigText.Text = "-"; BarText.Text = ""; return; }
        if (t.PartAt(position) is var part and not TimelinePart.Bars)
        {
            TimeSigText.Text = "-";
            BarText.Text = part == TimelinePart.Intro ? "intro (no beat)" : "outro (no beat)";
            return;
        }
        var b = t.Bars[bar];
        // a pickup is not a bar of another meter: it shows the song's meter, and is bar 0 (the first whole bar is bar 1)
        TimeSigText.Text = $"{(b.Pickup ? t.BeatsPerBar : b.Beats)}/4";
        var beat = b.End > b.Start ? Math.Clamp((int)((position - b.Start) / (b.End - b.Start) * b.Beats) + 1, 1, b.Beats) : 1;
        if (b.Pickup) beat += t.BeatsPerBar - b.Beats;  // a one-beat pickup in 4/4 is beat 4
        var number = t.Bars.Count > 0 && t.Bars[0].Pickup ? bar : bar + 1;
        var section = t.SectionAt(position);
        BarText.Text = (b.Pickup ? $"pickup, beat {beat}" : $"bar {number}.{beat}") + (section >= 0 ? $"  ·  {_song!.Manifest.Chapters[section].DisplayName}" : "");
    }

    private static string Clock(double seconds, bool tenths)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return tenths
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)ts.TotalMinutes}:{ts.Seconds:00}.{ts.Milliseconds / 100}")
            : string.Create(CultureInfo.InvariantCulture, $"{(int)ts.TotalMinutes}:{ts.Seconds:00}");
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
