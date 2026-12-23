using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Blooper.Analyzer.Library;
using Blooper.Core;
using Blooper.Player.Song;

namespace Blooper.Player.Views;

public enum LaneKind { Lyrics, Chords, Midi, Stem }

/// <summary>A chord played on the MIDI keyboard, at song time; End is null while it is held.</summary>
public sealed class PlayedChord
{
    public required double Start { get; init; }
    public double? End { get; set; }
    public required string Label { get; init; }
    public required ChordVerdict Verdict { get; init; }
}

/// <summary>What all lanes and headers of the grid share: the song, the axis, the scroll offset, the play position.</summary>
public sealed class GridContext
{
    public required LoadedSong Song { get; init; }
    public required BarTimeline Timeline { get; init; }

    /// <summary>The analysis as shown: the song's, or moved to C major / A minor when transposing (chords and key).</summary>
    public required AnalysisManifest View { get; set; }

    /// <summary>Chords played on the MIDI keyboard, by start time.</summary>
    public List<PlayedChord> Played { get; } = [];

    /// <summary>Horizontal scroll offset in pixels.</summary>
    public double Offset { get; set; }

    /// <summary>Play position in seconds.</summary>
    public double Position { get; set; }

    /// <summary>Chords as Roman numerals instead of names.</summary>
    public bool RomanChords { get; set; }

    /// <summary>Edit mode: chords can be dragged to another beat and changed (right mouse button).</summary>
    public bool EditMode { get; set; }
}

/// <summary>
/// One row of the grid, drawn directly: bar lines (thicker between sections) and, by kind, the
/// lyrics at their time, the chord changes, or a stem's waveform. Only the visible part is drawn.
/// A click seeks there.
/// </summary>
public sealed class LaneView : FrameworkElement
{
    private static readonly Brush Background1 = Frozen(Color.FromRgb(0x24, 0x26, 0x2B));
    private static readonly Brush Background2 = Frozen(Color.FromRgb(0x29, 0x2B, 0x31));
    private static readonly Brush EdgeBrush = Frozen(Color.FromRgb(0x1D, 0x1F, 0x23));
    private static readonly Pen BarPen = FrozenPen(Color.FromRgb(0x3A, 0x3D, 0x45), 1);
    private static readonly Pen SectionPen = FrozenPen(Color.FromRgb(0x8A, 0x8F, 0x9C), 2);
    private static readonly Brush TextBrush = Frozen(Color.FromRgb(0xD8, 0xDB, 0xE2));
    private static readonly Brush CurrentBrush = Frozen(Color.FromRgb(0xFF, 0xC8, 0x57));
    private static readonly Pen ChordTick = FrozenPen(Color.FromRgb(0x6C, 0x9B, 0xD2), 2);
    private static readonly Typeface UiFace = new("Segoe UI");
    private static readonly Typeface UiBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public required GridContext Context { get; init; }
    public required LaneKind Kind { get; init; }
    public StemAudio? Stem { get; init; }
    public Brush WaveBrush { get; init; } = Brushes.SteelBlue;
    public bool Alternate { get; init; }

    private bool _muted;
    public bool Muted
    {
        get => _muted;
        set { _muted = value; InvalidateVisual(); }
    }

    /// <summary>Raised with the song time clicked.</summary>
    public event Action<double>? Seek;

    /// <summary>A section's sound suggestion label was clicked: the section (index into the chapters) and where.</summary>
    public event Action<int, Point>? SoundsClicked;

    /// <summary>The riff chip of a section was clicked.</summary>
    public event Action<int>? RiffClicked;

    private readonly List<(Rect Box, int Section)> _riffChips = [];

    public Riff? RiffIn(int section)
        => Stem is null ? null : Context.Song.Manifest.Chapters[section].Riffs
            .FirstOrDefault(r => r.Stem.Equals(Stem.Name, StringComparison.OrdinalIgnoreCase));

    private readonly List<(Rect Box, int Section)> _chips = [];
    private static readonly Brush ChipFill = Frozen(Color.FromArgb(0xD0, 0x1C, 0x1E, 0x22));
    private static readonly Pen ChipPen = FrozenPen(Color.FromArgb(0x90, 0x8A, 0x8F, 0x9C), 1);
    private static readonly Typeface UiSmall = new("Segoe UI");

    /// <summary>The stem's sound suggestions in a section, best first.</summary>
    public IReadOnlyList<SoundSuggestion> SoundsIn(int section)
        => Stem is null ? [] : Context.Song.Manifest.Chapters[section].Sounds
            .Where(x => x.Stem.Equals(Stem.Name, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Edit mode: the chord starting at the first time (seconds) was dragged to start at the second (a beat).</summary>
    public event Action<double, double>? ChordMoved;

    /// <summary>The right mouse button on the chords at a song time (seconds), at a point of this lane.</summary>
    public event Action<double, Point>? ChordMenu;

    // edit mode: where each drawn chord's label is, to grab it; the chord being dragged and where to
    private readonly List<(Rect Box, double Start)> _chordHits = [];
    private (double Start, double To, ChordEditor.Run Before, ChordEditor.Run Run)? _drag;
    private static readonly Pen DragTick = FrozenPen(Color.FromRgb(0xFF, 0xC8, 0x57), 3);
    private static readonly Brush EditChip = Frozen(Color.FromArgb(0x50, 0x3D, 0x7B, 0xD9));

    private bool Editing => Context.EditMode && Kind == LaneKind.Chords;

    private double TimeAt(Point at) => Context.Timeline.XToTime(Context.Offset + at.X);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_drag is { } drag)
        {
            var to = ChordEditor.Clamp(Context.View, drag.Before, drag.Run,
                ChordEditor.Snap(Context.View, TimeSpan.FromSeconds(TimeAt(at)))).TotalSeconds;
            if (to != drag.To) { _drag = drag with { To = to }; InvalidateVisual(); }
            return;
        }
        Cursor = Editing && _chordHits.Any(c => c.Box.Contains(at)) ? Cursors.SizeWE
            : _chips.Any(c => c.Box.Contains(at)) || _riffChips.Any(c => c.Box.Contains(at)) ? Cursors.Hand : null;
    }

    public LaneView() => ClipToBounds = true;

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        ReleaseMouseCapture();
        InvalidateVisual();
        if (Math.Abs(drag.To - drag.Start) > 1e-3) ChordMoved?.Invoke(drag.Start, drag.To);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;  // e.g. the window lost focus: the drag is off
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (Kind != LaneKind.Chords) return;  // edit mode: the chord there; play mode: the bulk actions
        var at = e.GetPosition(this);
        ChordMenu?.Invoke(TimeAt(at), at);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var at = e.GetPosition(this);
        if (Editing && _chordHits.Where(c => c.Box.Contains(at)).Select(c => (double?)c.Start).FirstOrDefault() is { } start)
        {
            // grab the chord change: it can move between the chord before's start and its own end
            var runs = ChordEditor.Runs(Context.View);
            var i = runs.ToList().FindIndex(r => Math.Abs(r.Start.TotalSeconds - start) < 0.005);
            if (i > 0)
            {
                _drag = (start, start, runs[i - 1], runs[i]);
                CaptureMouse();
                InvalidateVisual();
            }
            e.Handled = true;
            return;
        }
        foreach (var (box, section) in _chips)
            if (box.Contains(at))
            {
                SoundsClicked?.Invoke(section, new Point(box.Left, box.Bottom));
                e.Handled = true;
                return;
            }
        foreach (var (box, section) in _riffChips)
            if (box.Contains(at))
            {
                RiffClicked?.Invoke(section);
                e.Handled = true;
                return;
            }
        Seek?.Invoke(Context.Timeline.XToTime(Context.Offset + e.GetPosition(this).X));
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        dc.DrawRectangle(Alternate ? Background2 : Background1, null, new Rect(0, 0, width, height));
        var t = Context.Timeline;
        if (t.Bars.Count == 0) return;
        var offset = Context.Offset;
        // the intro and outro (sound without a beat, no bars) are set off by a darker ground
        foreach (var (x, w) in new[] { t.IntroBox, t.OutroBox })
            if (w > 0 && x - offset < width && x + w - offset > 0)
                dc.DrawRectangle(EdgeBrush, null, new Rect(x - offset, 0, w, height));

        switch (Kind)
        {
            case LaneKind.Stem when Stem is not null: DrawStemTiles(dc, width, height); DrawSoundChips(dc, width); break;
            case LaneKind.Chords: DrawChords(dc, width, height); break;
            case LaneKind.Lyrics: DrawLyrics(dc, width, height); break;
            case LaneKind.Midi: DrawPlayed(dc, width, height); break;
        }

        var first = Math.Max(0, t.BarAtX(offset));
        var last = Math.Min(t.Bars.Count, t.BarAtX(offset + width) + 1);
        for (var i = first; i <= last; i++)
        {
            var x = Math.Round(t.BarX(i) - offset) + 0.5;
            var section = i == t.Bars.Count || i == 0 || t.Bars[i].FirstOfSection;
            dc.DrawLine(section ? SectionPen : BarPen, new Point(x, 0), new Point(x, height));
        }
    }

    // The waveform and notes are drawn once per tile (a stretch of the timeline) and kept: scrolling
    // only moves the tiles, instead of rebuilding a polygon of every pixel column and every note
    private const double TileWidth = 512;
    private readonly Dictionary<int, (DrawingGroup? Wave, DrawingGroup? Notes)> _tiles = [];
    private (double BarWidth, double Height) _tileKey;

    private void DrawStemTiles(DrawingContext dc, double width, double height)
    {
        var t = Context.Timeline;
        if (_tileKey != (t.BarWidth, height)) { _tiles.Clear(); _tileKey = (t.BarWidth, height); }
        var first = (int)Math.Floor(Context.Offset / TileWidth);
        var last = (int)Math.Floor((Context.Offset + width) / TileWidth);
        var hasNotes = HasNotes;
        // with notes on top, the waveform steps back
        var waveOpacity = (Muted ? 0.25 : 0.9) * (hasNotes ? 0.4 : 1.0);
        for (var pass = 0; pass < 2; pass++)
        {
            if (pass == 1 && !hasNotes) break;
            dc.PushOpacity(pass == 0 ? waveOpacity : Muted ? 0.3 : 1.0);
            for (var i = first; i <= last; i++)
            {
                if (!_tiles.TryGetValue(i, out var tile))
                    _tiles[i] = tile = (WaveTile(i * TileWidth, height), hasNotes ? NotesTile(i * TileWidth, height) : null);
                var drawing = pass == 0 ? tile.Wave : tile.Notes;
                if (drawing is null) continue;
                dc.PushTransform(new TranslateTransform(Math.Round(i * TileWidth - Context.Offset), 0));
                dc.DrawDrawing(drawing);
                dc.Pop();
            }
            dc.Pop();
        }
        // forget tiles far from the view (zooming out and back builds them again anyway)
        if (_tiles.Count > 64)
            foreach (var key in _tiles.Keys.Where(k => k < first - 8 || k > last + 8).ToList()) _tiles.Remove(key);
    }

    /// <summary>The waveform from timeline x0 over one tile, drawn from x = 0.</summary>
    private DrawingGroup? WaveTile(double x0, double height)
    {
        var stem = Stem!;
        var t = Context.Timeline;
        var blocksPerSecond = stem.SampleRate / (double)StemAudio.PeakBlock;
        var mid = height / 2;
        var half = height / 2 - 3;
        var end = Math.Min(TileWidth, t.TotalWidth - x0);
        if (end < 1) return null;
        var top = new List<Point>();
        var bottom = new List<Point>();
        // one pixel more than the tile, so neighbouring tiles join without a seam
        for (var x = 0.0; x <= end; x += 1)
        {
            var t0 = t.XToTime(x0 + x);
            var t1 = t.XToTime(x0 + x + 1);
            var b0 = Math.Clamp((int)(t0 * blocksPerSecond), 0, stem.Peaks.Length - 1);
            var b1 = Math.Clamp((int)Math.Ceiling(t1 * blocksPerSecond), b0 + 1, stem.Peaks.Length);
            float peak = 0;
            for (var b = b0; b < b1; b++) peak = Math.Max(peak, stem.Peaks[b]);
            var h = Math.Min(1, Math.Sqrt(peak)) * half;  // square root: quiet parts stay visible
            top.Add(new Point(x, mid - h));
            bottom.Add(new Point(x, mid + h));
        }
        if (top.Count < 2) return null;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(top[0], true, true);
            g.PolyLineTo(top.Skip(1).ToList(), false, false);
            bottom.Reverse();
            g.PolyLineTo(bottom, false, false);
        }
        geometry.Freeze();
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(WaveBrush, null, geometry));
        group.Freeze();
        return group;
    }

    private static readonly Color NoteColor = Color.FromRgb(0xF4, 0xF5, 0xF8);
    private (double Start, double End, int Midi, double Strength)[]? _notes;
    private (int Low, int High) _noteRange;

    /// <summary>
    /// The stem's notes as a piano roll over its waveform: transcribed notes of an instrument stem,
    /// the detected melody of the vocals. Low notes at the bottom; brighter = louder or surer.
    /// </summary>
    private bool HasNotes
    {
        get { LoadNotes(); return _notes!.Length > 0; }
    }

    private void LoadNotes()
    {
        if (_notes is null)
        {
            var manifest = Context.Song.Manifest;
            _notes = Stem!.Name == "vocals"
                ? (manifest.Melody?.Notes ?? []).Select(n => (n.Start.TotalSeconds, n.End.TotalSeconds, n.Midi, n.Confidence)).ToArray()
                : (manifest.InstrumentNotes.FirstOrDefault(n => n.Stem == Stem.Name)?.Notes ?? [])
                    .Select(n => (n.Start.TotalSeconds, n.End.TotalSeconds, n.Midi, n.Velocity)).ToArray();
            if (_notes.Length > 0)
            {
                // the range most notes are in (outliers are clamped to the edges)
                var pitches = _notes.Select(n => n.Midi).Order().ToArray();
                var low = pitches[(int)(pitches.Length * 0.05)];
                var high = pitches[(int)(pitches.Length * 0.95)];
                _noteRange = (low, Math.Max(high, low + 11));
            }
        }
    }

    private static readonly Brush[] NoteBrushes = Enumerable.Range(0, 256)
        .Select(a => Frozen(Color.FromArgb((byte)a, NoteColor.R, NoteColor.G, NoteColor.B))).ToArray();

    /// <summary>The notes from timeline x0 over one tile, drawn from x = 0 and cut at the tile's edges.</summary>
    private DrawingGroup? NotesTile(double x0, double height)
    {
        var t = Context.Timeline;
        var t0 = t.XToTime(x0);
        var t1 = t.XToTime(x0 + TileWidth);
        var top = 24.0;  // under the sound chip
        var span = _noteRange.High - _noteRange.Low + 1;
        var row = Math.Max(2.5, (height - top - 3) / span);
        var group = new DrawingGroup();
        using (var dc = group.Open())
            foreach (var (start, end, midi, strength) in _notes!)
            {
                if (end < t0 || start > t1) continue;
                var a = t.TimeToX(start) - x0;
                var b = Math.Max(t.TimeToX(end) - x0, a + 2);
                a = Math.Max(a, 0);
                b = Math.Min(b, TileWidth);
                if (b <= a) continue;
                var pitch = Math.Clamp(midi, _noteRange.Low, _noteRange.High) - _noteRange.Low;
                var y = height - 3 - (pitch + 1) * row;
                var alpha = (int)Math.Clamp(90 + 165 * strength, 90, 255);
                dc.DrawRectangle(NoteBrushes[alpha], null, new Rect(a, Math.Max(y, top - row), b - a, Math.Max(2.5, row - 0.5)));
            }
        group.Freeze();
        return group;
    }

    /// <summary>Each section's best-matching SoundFont preset, at the section's start (kept in view like the headers).</summary>
    private void DrawSoundChips(DrawingContext dc, double width)
    {
        _chips.Clear();
        _riffChips.Clear();
        var t = Context.Timeline;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (var s = 0; s < t.Sections.Count; s++)
        {
            var sounds = SoundsIn(s);
            var riff = RiffIn(s);
            if (sounds.Count == 0 && riff is null) continue;
            var (x, w) = t.SectionBox(s);
            x -= Context.Offset;
            if (x > width || x + w < 0) continue;
            var riffText = riff is null ? null : new FormattedText($"\u25B6 Riff ({riff.Bars} bar{(riff.Bars > 1 ? "s" : "")})",
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight, UiSmall, 11, RiffBrush, dpi);
            var riffWidth = riffText is null ? 0 : riffText.Width + 14;
            var left = Math.Max(x, 0) + 4;
            if (sounds.Count > 0)
            {
                var text = new FormattedText("\u266A " + sounds[0].Preset, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    UiSmall, 11, TextBrush, dpi) { MaxTextWidth = Math.Max(20, w - 16 - riffWidth), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                left = Math.Min(Math.Max(x, 0), x + w - text.Width - 14 - riffWidth) + 4;
                var box = new Rect(left, 4, text.Width + 10, text.Height + 2);
                dc.DrawRoundedRectangle(ChipFill, ChipPen, box, 3, 3);
                dc.DrawText(text, new Point(box.X + 5, box.Y + 1));
                _chips.Add((box, s));
                left = box.Right + 4;
            }
            if (riffText is not null)
            {
                var box = new Rect(left, 4, riffText.Width + 10, riffText.Height + 2);
                dc.DrawRoundedRectangle(ChipFill, RiffPen, box, 3, 3);
                dc.DrawText(riffText, new Point(box.X + 5, box.Y + 1));
                _riffChips.Add((box, s));
            }
        }
    }

    private static readonly Brush RiffBrush = Frozen(Color.FromRgb(0xFF, 0xC8, 0x57));
    private static readonly Pen RiffPen = FrozenPen(Color.FromArgb(0xC0, 0xFF, 0xC8, 0x57), 1);

    private void DrawChords(DrawingContext dc, double width, double height)
    {
        var t = Context.Timeline;
        var key = Context.View.Scales.FirstOrDefault()?.Scale;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (!ReferenceEquals(_chordsFor, Context.View))
        {
            // the chord changes: a chord over several beats is one span
            var merged = new List<(string Label, double Start, double End)>();
            foreach (var span in Context.View.Chapters.SelectMany(c => c.Chords))
                if (merged.Count > 0 && merged[^1].Label == span.Label) merged[^1] = merged[^1] with { End = span.End.TotalSeconds };
                else merged.Add((span.Label, span.Start.TotalSeconds, span.End.TotalSeconds));
            _chords = merged.Where(c => c.Label != "N").ToArray();
            _chordsFor = Context.View;
        }
        var from = t.XToTime(Context.Offset - 200);
        _chordHits.Clear();
        for (var i = FirstEndingAfter(_chords!, c => c.End, from); i < _chords!.Length; i++)
        {
            var (label, start, end) = _chords[i];
            var dragged = _drag is { } d && Math.Abs(d.Start - start) < 0.005;
            // a dragged chord is drawn where it would start
            var x = t.TimeToX(dragged ? _drag!.Value.To : start) - Context.Offset;
            if (x > width && !dragged) break;
            var playing = Context.Position >= start && Context.Position < end;
            var name = ChordNameOf(label, key);
            var text = Text(name, UiBold, 15, playing, dpi);
            var box = new Rect(x - 4, 4, Math.Max(text.Width + 14, 18), height - 8);
            if (Context.EditMode)
            {
                dc.DrawRoundedRectangle(EditChip, null, box, 3, 3);
                _chordHits.Add((box, start));
            }
            dc.DrawLine(dragged ? DragTick : ChordTick, new Point(x + 1, 6), new Point(x + 1, height - 6));
            DrawText(dc, text, new Point(x + 6, (height - text.Height) / 2));
        }
    }

    private static readonly Brush CorrectFill = Frozen(Color.FromArgb(0xC0, 0x2E, 0x9E, 0x4F));
    private static readonly Brush WrongFill = Frozen(Color.FromArgb(0xC0, 0xC8, 0x3C, 0x3C));
    private static readonly Brush NeutralFill = Frozen(Color.FromArgb(0xA0, 0x5A, 0x5F, 0x6B));

    private void DrawPlayed(DrawingContext dc, double width, double height)
    {
        var t = Context.Timeline;
        var key = Context.View.Scales.FirstOrDefault()?.Scale;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var chord in Context.Played)
        {
            var x0 = t.TimeToX(chord.Start) - Context.Offset;
            if (x0 > width) break;
            var x1 = t.TimeToX(chord.End ?? Math.Max(chord.Start, Context.Position)) - Context.Offset;
            if (x1 < 0) continue;
            var box = new Rect(x0 + 1, 7, Math.Max(4, x1 - x0 - 2), height - 14);
            var fill = chord.Verdict switch { ChordVerdict.Correct => CorrectFill, ChordVerdict.Wrong => WrongFill, _ => NeutralFill };
            dc.DrawRoundedRectangle(fill, null, box, 4, 4);
            var text = new FormattedText(ChordSheet.ChordName(chord.Label, key, Context.RomanChords), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, UiBold, 14, Brushes.White, dpi);
            if (text.Width + 8 <= box.Width || chord.End is null)
            {
                dc.PushClip(new RectangleGeometry(new Rect(box.X, 0, Math.Max(box.Width, text.Width + 10), height)));
                dc.DrawText(text, new Point(box.X + 5, (height - text.Height) / 2));
                dc.Pop();
            }
        }
    }

    private void DrawLyrics(DrawingContext dc, double width, double height)
    {
        var lyrics = Context.Song.Manifest.Lyrics;
        if (lyrics is null) return;
        var t = Context.Timeline;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var lastRight = double.NegativeInfinity;
        _words ??= lyrics.Lines.Where(l => l.Start is not null).SelectMany(line => line.Words.Count > 0
                ? line.Words.Select((w, i) => (w.Text.Trim(), w.Start.TotalSeconds,
                    (w.End ?? (i + 1 < line.Words.Count ? line.Words[i + 1].Start : line.End ?? w.Start + TimeSpan.FromSeconds(0.5))).TotalSeconds))
                : [(line.Text.Trim(), line.Start!.Value.TotalSeconds, (line.End ?? line.Start!.Value + TimeSpan.FromSeconds(2)).TotalSeconds)])
            .ToArray();
        {
            var from = Context.Timeline.XToTime(Context.Offset - 400);
            for (var i = Math.Max(0, FirstEndingAfter(_words, w => w.End, from) - 1); i < _words.Length; i++)
            {
                var (word, start, end) = _words[i];
                if (word.Length == 0) continue;
                var x = t.TimeToX(start) - Context.Offset;
                if (x > width + 10) return;
                if (t.TimeToX(end) - Context.Offset < -400) { lastRight = x; continue; }  // far left: not drawn
                var current = Context.Position >= start && Context.Position < end;
                var text = Text(word, current ? UiBold : UiFace, 14, current, dpi);
                x = Math.Max(x, lastRight + 4);  // fast words: keep them readable, in order
                lastRight = x + text.Width;
                if (lastRight < 0) continue;
                DrawText(dc, text, new Point(x, (height - text.Height) / 2));
            }
        }
    }

    // laid-out text, kept: laying out every word and chord name again on each scroll step was most of a frame
    private (string Word, double Start, double End)[]? _words;
    private readonly Dictionary<(string, Typeface, double, bool), TextDrawing> _texts = [];

    private sealed record TextDrawing(Drawing Drawing, double Width, double Height);

    private static void DrawText(DrawingContext dc, TextDrawing text, Point at)
    {
        dc.PushTransform(new TranslateTransform(at.X, at.Y));
        dc.DrawDrawing(text.Drawing);
        dc.Pop();
    }
    private readonly Dictionary<string, string> _chordNames = [];
    private (object? Key, bool Roman) _chordNamesFor;

    private object? _chordsFor;
    private (string Label, double Start, double End)[]? _chords;

    /// <summary>Index of the first item ending after time t, in a list in time order (binary search on the starts' order).</summary>
    private static int FirstEndingAfter<T>(T[] items, Func<T, double> end, double t)
    {
        int lo = 0, hi = items.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (end(items[mid]) <= t) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private TextDrawing Text(string text, Typeface face, double size, bool current, double dpi)
    {
        if (!_texts.TryGetValue((text, face, size, current), out var drawing))
        {
            if (_texts.Count > 4000) _texts.Clear();
            var formatted = new FormattedText(text, CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, face, size, current ? CurrentBrush : TextBrush, dpi);
            var group = new DrawingGroup();
            using (var dc = group.Open()) dc.DrawText(formatted, new Point(0, 0));
            group.Freeze();
            _texts[(text, face, size, current)] = drawing = new TextDrawing(group, formatted.Width, formatted.Height);
        }
        return drawing;
    }

    private string ChordNameOf(string label, Scale? key)
    {
        if (_chordNamesFor != (key, Context.RomanChords)) { _chordNames.Clear(); _chordNamesFor = (key, Context.RomanChords); }
        if (!_chordNames.TryGetValue(label, out var name))
            _chordNames[label] = name = ChordSheet.ChordName(label, key, Context.RomanChords);
        return name;
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen FrozenPen(Color c, double w)
    {
        var p = new Pen(Frozen(c), w);
        p.Freeze();
        return p;
    }
}
