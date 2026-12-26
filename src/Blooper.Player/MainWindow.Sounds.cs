using System.Windows.Controls;
using Blooper.Core.Sounds;
using Blooper.Player.Audio;

namespace Blooper.Player;

// The keyboard's sound as the sound browser (SoundBrowser) shows and changes it.
public partial class MainWindow
{
    private SoundBrowser? _soundBrowser;
    private InstrumentPreset? _outputInstrument;  // the tone chosen on the MIDI output, and whose it is

    internal IReadOnlyList<SoundPreset> PlayerSounds => _synth?.Presets ?? [];
    internal SoundPreset? PlayerSound => _synth?.Preset;
    internal bool KeyboardSoundOn => _settings.KeyboardSound == true;
    internal double KeyboardVolume => _settings.SoundVolume;
    internal string? SoundError => _synthError;
    internal string? OutputName => _midiOut?.Name;
    internal bool OutputIsKeyboard => _midiOut is { } output && output.Name == _midi?.Name;
    internal InstrumentTone? OutputTone { get; private set; }

    /// <summary>Opens the sound browser (or brings it to the front), on the sounds the keyboard plays with now.</summary>
    internal SoundBrowser ShowSoundBrowser(InstrumentPreset? instrument = null)
    {
        if (_soundBrowser is null)
        {
            EnsureSynth();
            _soundBrowser = new SoundBrowser(this, instrument ?? _outputInstrument
                ?? InstrumentPreset.All.FirstOrDefault(i => _midiOut?.Name.Contains(i.PortName, StringComparison.OrdinalIgnoreCase) == true))
            {
                Owner = this, WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
            };
            _soundBrowser.Closed += (_, _) => _soundBrowser = null;
            _soundBrowser.Show();
        }
        else _soundBrowser.Activate();
        return _soundBrowser;
    }

    internal void ChoosePlayerSound(SoundPreset preset)
    {
        SelectSound(preset);
        if (!KeyboardSoundOn) SetKeyboardSound(true);  // chosen to be heard
    }

    internal void SetKeyboardSound(bool on)
    {
        _settings.KeyboardSound = on;
        _settings.Save();
        if (on) EnsureSynth(); else _synth?.AllNotesOff();
        UpdateSoundButton();
        _soundBrowser?.Refresh();
    }

    internal void SetKeyboardVolume(double volume, bool save)
    {
        if (_synth is not null) _synth.Volume = (float)volume;
        _settings.SoundVolume = volume;
        if (save) _settings.Save();
    }

    /// <summary>Chooses an instrument's sound on the MIDI output, remembered for that output; false when there is no output.</summary>
    internal bool ChooseOutputTone(InstrumentPreset instrument, InstrumentTone tone)
    {
        if (_midiOut is not { } output) return false;
        _settings.OutputTones[output.Name] = new OutputToneSetting(instrument.Name, tone.Msb, tone.Lsb, tone.Program);
        _settings.Save();
        ApplyOutputTone();
        UpdateSoundButton();
        _soundBrowser?.Refresh();
        return true;
    }

    /// <summary>Leaves the sound to the instrument again.</summary>
    internal void ClearOutputTone()
    {
        if (_midiOut is not { } output) return;
        _settings.OutputTones.Remove(output.Name);
        _settings.Save();
        ApplyOutputTone();
        UpdateSoundButton();
        _soundBrowser?.Refresh();
    }

    /// <summary>Sends the sound remembered for the MIDI output, if there is one.</summary>
    private void ApplyOutputTone()
    {
        _outputInstrument = null;
        OutputTone = null;
        if (_midiOut is not { } output) return;
        if (_settings.OutputTones.TryGetValue(output.Name, out var saved)
            && InstrumentPreset.All.FirstOrDefault(i => i.Name == saved.Instrument) is { } instrument
            && instrument.Find(saved.Msb, saved.Lsb, saved.Program) is { } tone)
        {
            _outputInstrument = instrument;
            OutputTone = tone;
            output.Select(instrument, tone);
        }
        else output.LeaveSound();
    }

    internal void TogglePlayFromBrowser()
    {
        if (!IsBusy) TogglePlay();
    }

    private MenuItem SoundBrowserItem()
    {
        var item = new MenuItem { Header = "Choose the keyboard's sound…" };
        item.Click += (_, _) => ShowSoundBrowser();
        return item;
    }
}
