using Blooper.Analyzer.Library;

namespace Blooper.Player.Audio;

/// <summary>
/// Plays the song's chords along with it, to check them by ear: given the play position every frame
/// (song time, so a slower speed slows the chords too), it starts the notes whose time has come and
/// ends those that are over, on the synth's chord channel. A jump (seek, loop) or a pause silences them;
/// after a jump the notes sounding at the new position start again.
/// </summary>
public sealed class ChordPlayer(KeyboardSynth synth)
{
    private const int Velocity = 72;
    private const double JumpSeconds = 0.25;  // more between two frames is a seek or a loop, not playing on

    private IReadOnlyList<ChordNote> _notes = [];
    private ChordNote[] _byEnd = [];
    private double? _last;

    public KeyboardSynth Synth { get; } = synth;

    /// <summary>The notes to play (song time); what sounds stops, and the notes at the position start again.</summary>
    public void SetNotes(IReadOnlyList<ChordNote> notes)
    {
        _notes = notes.OrderBy(n => n.Start).ToList();
        _byEnd = _notes.OrderBy(n => n.End).ToArray();
        Silence();
    }

    /// <summary>Called every frame with the play position.</summary>
    public void Update(double position, bool playing)
    {
        if (!playing)
        {
            if (_last is not null) Silence();
            return;
        }
        if (_last is not { } last || position < last || position - last > JumpSeconds)
        {
            Silence();
            // the notes sounding here: a chord is heard from the middle too
            foreach (var n in _notes)
            {
                if (n.Start > position) break;
                if (n.End > position + 0.03) Synth.ChordNote(n.Key, Velocity);
            }
            _last = position;
            return;
        }
        // ends first: a key struck again right after it ends must sound
        foreach (var n in _byEnd)
        {
            if (n.End > position) break;
            if (n.End > last && n.Start <= last) Synth.ChordNote(n.Key, 0);
        }
        foreach (var n in _notes)
        {
            if (n.Start > position) break;
            if (n.Start > last && n.End > position) Synth.ChordNote(n.Key, Velocity);
        }
        _last = position;
    }

    /// <summary>Ends what sounds; the next update starts the notes at its position.</summary>
    public void Silence()
    {
        Synth.ChordNotesOff();
        _last = null;
    }
}
