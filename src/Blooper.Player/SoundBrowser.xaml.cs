using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Blooper.Core.Sounds;
using Blooper.Player.Audio;

namespace Blooper.Player;

/// <summary>
/// Chooses the keyboard's sound: one of the player's own (its SoundFont) or one of an instrument on the MIDI output,
/// by name and tags. A chosen sound is there at once, and the window stays open to try the next one.
/// </summary>
public partial class SoundBrowser : Window
{
    /// <param name="Source">A <see cref="SoundPreset"/> or an <see cref="InstrumentTone"/>.</param>
    private sealed record Row(string Name, string Section, IReadOnlyList<string> Tags, object Source)
    {
        public string TagText { get; } = string.Join("  ·  ", Tags);
    }

    private readonly MainWindow _player;
    private readonly HashSet<string> _tags = [];
    private InstrumentPreset? _instrument;  // null: the player's own sounds
    private List<Row> _rows = [];
    private bool _filling;

    public SoundBrowser(MainWindow player, InstrumentPreset? instrument)
    {
        _player = player;
        _filling = true;
        InitializeComponent();
        _filling = false;
        AddSource("Blooper's sounds", null);
        foreach (var preset in InstrumentPreset.All) AddSource(preset.Name, preset);
        void AddSource(string name, InstrumentPreset? preset)
        {
            var button = new RadioButton { Content = name, IsChecked = preset == instrument, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(14, 6, 14, 6) };
            button.Checked += (_, _) => Show(preset);
            Sources.Children.Add(button);
        }
        Show(instrument);
        Loaded += (_, _) => SearchBox.Focus();
    }

    /// <summary>Lists the sounds of the player (null) or of an instrument.</summary>
    private void Show(InstrumentPreset? instrument)
    {
        _instrument = instrument;
        PlayerOptions.Visibility = instrument is null ? Visibility.Visible : Visibility.Collapsed;
        InstrumentOptions.Visibility = instrument is null ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    /// <summary>Shows the sounds and settings as they are now (also after a change elsewhere in the player).</summary>
    public void Refresh()
    {
        _rows = _instrument is null
            ? _player.PlayerSounds.Select(p => new Row(p.Name, p.Family, p.Tags, p)).ToList()
            : _instrument.Tones.Select(t => new Row(t.Name, t.Section, t.Tags, t)).ToList();
        _tags.IntersectWith(_rows.SelectMany(r => r.Tags));
        _filling = true;
        PlayerOn.IsChecked = _player.KeyboardSoundOn;
        VolumeSlider.Value = _player.KeyboardVolume;
        _filling = false;
        OutputButton.Content = (_player.OutputName ?? "Choose…") + "  ▾";
        OwnSoundButton.Visibility = _player.OutputTone is null ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = _instrument is null
            ? _player.SoundError ?? ""
            : _player.OutputName is null ? (_instrument == InstrumentPreset.GeneralMidi ? "Choose a synth or keyboard that follows General MIDI" : $"Choose the {_instrument.Name}") + " as MIDI output to pick its sounds."
            : _player.KeyboardSoundOn ? "Blooper sounds the keyboard as well. Turn that off under Blooper's sounds to hear only the instrument."
            : _player.OutputIsKeyboard ? "If every key sounds twice, the instrument ignores Blooper's Local Off: turn Local Control off in its settings."
            : "";
        Hint.Visibility = Hint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Filter();
    }

    private bool MatchesSearch(Row row)
        => SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            row.Name.Contains(word, StringComparison.CurrentCultureIgnoreCase)
            || row.Section.Contains(word, StringComparison.CurrentCultureIgnoreCase)
            || row.Tags.Any(t => t.StartsWith(word, StringComparison.CurrentCultureIgnoreCase)));

    /// <summary>The sounds with every chosen tag and searched word; a tag that would leave none is disabled.</summary>
    private void Filter()
    {
        var found = _rows.Where(r => MatchesSearch(r) && _tags.All(r.Tags.Contains)).ToList();
        TagPanel.Children.Clear();
        foreach (var tag in SoundTags.All.Where(t => _rows.Any(r => r.Tags.Contains(t))))
        {
            var count = found.Count(r => r.Tags.Contains(tag));
            var chip = new ToggleButton
            {
                Content = tag, Style = (Style)FindResource("Tag"), IsChecked = _tags.Contains(tag), IsEnabled = count > 0 || _tags.Contains(tag),
                ToolTip = $"{count} sound{(count == 1 ? "" : "s")}",
            };
            chip.Click += (_, _) =>
            {
                if (!_tags.Remove(tag)) _tags.Add(tag);
                Filter();
            };
            TagPanel.Children.Add(chip);
        }
        CountText.Text = found.Count == _rows.Count ? $"{_rows.Count} sounds" : $"{found.Count} of {_rows.Count} sounds";
        ClearButton.Visibility = _tags.Count > 0 || SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Hidden;
        EmptyText.Text = found.Count > 0 ? "" : _rows.Count == 0 ? "No sounds: choose a SoundFont" : "No sounds match";
        _filling = true;
        SoundList.ItemsSource = found;
        ShowCurrent();
        _filling = false;
        if (SoundList.SelectedItem is { } row) SoundList.ScrollIntoView(row);
    }

    private void ShowCurrent()
    {
        object? current = _instrument is null ? _player.PlayerSound : _player.OutputTone;
        SoundList.SelectedItem = SoundList.Items.Cast<Row>().FirstOrDefault(r => r.Source.Equals(current));
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || SoundList.SelectedItem is not Row row) return;
        if (row.Source is SoundPreset preset) _player.ChoosePlayerSound(preset);
        else if (row.Source is InstrumentTone tone && !_player.ChooseOutputTone(_instrument!, tone))
        {
            _filling = true;
            ShowCurrent();
            _filling = false;
            OnOutput(sender, e);  // nothing to play it on yet
        }
    }

    private void OnOutput(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = OutputButton, Placement = PlacementMode.Bottom };
        _player.AddOutputItems(menu);
        menu.IsOpen = true;
    }

    private void OnOwnSound(object sender, RoutedEventArgs e) => _player.ClearOutputTone();
    private void OnSoundFont(object sender, RoutedEventArgs e) => _player.ChooseSoundFont();
    private void OnPlayerOn(object sender, RoutedEventArgs e) => _player.SetKeyboardSound(PlayerOn.IsChecked == true);
    private void OnVolume(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!_filling) _player.SetKeyboardVolume(e.NewValue, save: false); }
    private void OnVolumeSet(object sender, DragCompletedEventArgs e) => _player.SetKeyboardVolume(VolumeSlider.Value, save: true);

    private void OnSearch(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (!_filling) Filter();
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        _tags.Clear();
        SearchBox.Text = "";
        Filter();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Down && SearchBox.IsKeyboardFocused && SoundList.Items.Count > 0)
        {
            // on into the list, at the current sound or the first
            if (SoundList.SelectedIndex < 0) SoundList.SelectedIndex = 0;
            SoundList.UpdateLayout();
            (SoundList.ItemContainerGenerator.ContainerFromIndex(SoundList.SelectedIndex) as ListBoxItem)?.Focus();
        }
        else if (e.Key == Key.Space && !SearchBox.IsKeyboardFocused) _player.TogglePlayFromBrowser();
        else return;
        e.Handled = true;
    }

    /// <summary>For a screenshot: filters by a tag, as clicking it does.</summary>
    internal void ChooseTag(string tag)
    {
        _tags.Add(tag);
        Filter();
    }
}
