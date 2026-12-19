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
using Blooper.Player.Audio;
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

    public MainWindow()
    {
        InitializeComponent();
        _overlay.Children.Add(_loopShade);
        _overlay.Children.Add(_playhead);
        GridArea.SizeChanged += (_, _) => UpdateScrollBar();
        CompositionTarget.Rendering += OnFrame;
    }

    // ------------------------------------------------------------------ loading and saving

    public async Task LoadAsync(string path)
    {
        if (_loading || !ConfirmDiscard()) return;
        _loading = true;
        try
        {
            _engine?.Dispose();
            _engine = null;
            ArtistText.Text = Path.GetFileName(path);
            TitleText.Text = "Loading…";
            var progress = new Progress<string>(s => TitleText.Text = s);
            var song = await LoadedSong.LoadAsync(path, progress);
            _song = song;
            _context = new GridContext { Song = song, Timeline = new BarTimeline(song.Manifest) };
            _engine = new PlaybackEngine(song, _context.Timeline);
            _mutedStems.Clear();
            _mutedDrumParts.Clear();
            LoopOff.IsChecked = true;
            _dirty = false;
            BuildGrid();
            ApplyGains();  // drum parts start at 0: the full drum stem already holds them
            UpdateTitle();
            KeyText.Text = ChordSheet.KeyName(song.Manifest) is { Length: > 0 } key ? key : "?";
            EmptyHint.Visibility = Visibility.Collapsed;
            PlayButton.IsEnabled = StopButton.IsEnabled = SaveButton.IsEnabled = true;
            _lastPosition = _lastOffset = -1;
        }
        catch (Exception e)
        {
            TitleText.Text = "Could not load the song";
            ArtistText.Text = e.Message;
        }
        finally
        {
            _loading = false;
        }
    }

    private void UpdateTitle()
    {
        if (_song is null) return;
        ArtistText.Text = _song.Info.Artist;
        TitleText.Text = _song.Info.Title + (_dirty ? " •" : "");
        Title = $"{_song.Info.Artist} - {_song.Info.Title}{(_dirty ? " (changed)" : "")} - Blooper Player";
    }

    private async void OnLoad(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Blooper song (*.bloop)|*.bloop", Title = "Load a song" };
        if (dialog.ShowDialog(this) == true) await LoadAsync(dialog.FileName);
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
            await SongBundle.SaveAnalysisAsync(_song.BundlePath, _song.Manifest, dialog.FileName);
            _song.BundlePath = dialog.FileName;
            _dirty = false;
            UpdateTitle();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not save", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>True when there are no unsaved changes, or the user saves or drops them.</summary>
    private bool ConfirmDiscard()
    {
        if (!_dirty || _song is null) return true;
        var answer = MessageBox.Show(this, "The section names have changed. Save them first?", "Blooper Player",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.Yes)
        {
            try { SongBundle.SaveAnalysisAsync(_song.BundlePath, _song.Manifest, _song.BundlePath).GetAwaiter().GetResult(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Could not save"); return false; }
        }
        _dirty = false;
        return true;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmDiscard()) { e.Cancel = true; return; }
        _engine?.Dispose();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = BloopFile(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        TitleArea.BorderBrush = (Brush)FindResource("Accent");
        TitleArea.BorderThickness = new Thickness(e.Effects == DragDropEffects.Copy ? 2 : 0);
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        TitleArea.BorderThickness = new Thickness(0);
        if (BloopFile(e) is { } path) await LoadAsync(path);
    }

    private static string? BloopFile(DragEventArgs e)
        => e.Data.GetData(DataFormats.FileDrop) is string[] files
           && files.FirstOrDefault(f => f.EndsWith(SongBundle.Extension, StringComparison.OrdinalIgnoreCase)) is { } f ? f : null;

    // ------------------------------------------------------------------ the grid

    private void BuildGrid()
    {
        var song = _song!;
        var ctx = _context!;
        LanesGrid.Children.Clear();
        LanesGrid.RowDefinitions.Clear();
        _lanes.Clear();

        var stems = song.Stems.Where(s => !s.IsDrumPart).ToList();
        var ordered = StemOrder.Select(n => stems.FirstOrDefault(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).OfType<StemAudio>()
            .Concat(stems.Where(s => !StemOrder.Contains(s.Name, StringComparer.OrdinalIgnoreCase) && !s.Name.Equals("drums", StringComparison.OrdinalIgnoreCase)))
            .Concat(stems.Where(s => s.Name.Equals("drums", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (song.Manifest.Lyrics?.IsTimed == true) AddRow("Lyrics", LaneKind.Lyrics, null, 46, null);
        AddRow("Chords", LaneKind.Chords, null, 46, ChordModeButton());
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
        ctx.Offset = 0;
        HScroll.Value = 0;
        UpdateScrollBar();
        UpdateTimeSignature(0);
    }

    private void AddRow(string name, LaneKind kind, StemAudio? stem, double height, FrameworkElement? extra)
    {
        var row = LanesGrid.RowDefinitions.Count;
        LanesGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });

        var lane = new LaneView
        {
            Context = _context!, Kind = kind, Stem = stem, Alternate = row % 2 == 1,
            WaveBrush = new SolidColorBrush(stem is not null && StemColors.TryGetValue(stem.Name.ToLowerInvariant(), out var c) ? c : Color.FromRgb(0x9A, 0xA0, 0xAD)),
        };
        lane.Seek += OnLaneSeek;
        Grid.SetRow(lane, row);
        Grid.SetColumn(lane, 1);
        LanesGrid.Children.Add(lane);
        _lanes.Add(lane);

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(10, 6, 8, 6) };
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
        header.Children.Add(stack);

        var border = new Border
        {
            Child = header, Background = (Brush)FindResource("Panel"), BorderBrush = (Brush)FindResource("Line"),
            BorderThickness = new Thickness(0, 0, 1, 1),
        };
        Grid.SetRow(border, row);
        Grid.SetColumn(border, 0);
        LanesGrid.Children.Add(border);
    }

    private FrameworkElement ChordModeButton()
    {
        // shows the current view: chord names (C#) or Roman numerals (IV)
        var button = new ToggleButton { Content = "C#", Style = (Style)FindResource("Small"), Padding = new Thickness(6, 3, 6, 3), FontSize = 12, Margin = new Thickness(0),
            ToolTip = "Chord names (C#) or Roman numerals in the key (IV)", MinWidth = 34 };
        button.Checked += (_, _) => { button.Content = "IV"; _context!.RomanChords = true; InvalidateLanes(); };
        button.Unchecked += (_, _) => { button.Content = "C#"; _context!.RomanChords = false; InvalidateLanes(); };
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
                Text = $"{t.Sections[section].Measures.Count}", Foreground = (Brush)FindResource("Dim"), FontSize = 11,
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
        PositionHeaders();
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
        var name = string.IsNullOrWhiteSpace(text) || text.Trim() == chapters[section].Label ? null : text.Trim();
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
            var (x, width) = _context.Timeline.SectionBox(section);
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

    private void OnLoopChanged(object sender, RoutedEventArgs e)
    {
        if (_engine is null || sender is not RadioButton { Tag: string tag }) return;
        _engine.Loop = Enum.Parse<LoopMode>(tag);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.FocusedElement is not TextBox)
        {
            TogglePlay();
            e.Handled = true;
        }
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
        if (_engine is null || _context is null) return;
        _engine.Tick(() => { SetOffset(0); UpdatePlayGlyph(); });
        var position = _engine.Position;
        _context.Position = position;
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
        var b = t.Bars[bar];
        TimeSigText.Text = $"{b.Beats}/4";
        var beat = b.End > b.Start ? Math.Clamp((int)((position - b.Start) / (b.End - b.Start) * b.Beats) + 1, 1, b.Beats) : 1;
        var section = t.SectionAt(position);
        BarText.Text = $"bar {bar + 1}.{beat}" + (section >= 0 ? $"  ·  {_song!.Manifest.Chapters[section].DisplayName}" : "");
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
