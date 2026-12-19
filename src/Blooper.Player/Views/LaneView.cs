using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Blooper.Analyzer.Library;
using Blooper.Player.Song;

namespace Blooper.Player.Views;

public enum LaneKind { Lyrics, Chords, Stem }

/// <summary>What all lanes and headers of the grid share: the song, the axis, the scroll offset, the play position.</summary>
public sealed class GridContext
{
    public required LoadedSong Song { get; init; }
    public required BarTimeline Timeline { get; init; }

    /// <summary>Horizontal scroll offset in pixels.</summary>
    public double Offset { get; set; }

    /// <summary>Play position in seconds.</summary>
    public double Position { get; set; }

    /// <summary>Chords as Roman numerals instead of names.</summary>
    public bool RomanChords { get; set; }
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

    public LaneView() => ClipToBounds = true;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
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

        switch (Kind)
        {
            case LaneKind.Stem when Stem is not null: DrawWave(dc, width, height); break;
            case LaneKind.Chords: DrawChords(dc, width, height); break;
            case LaneKind.Lyrics: DrawLyrics(dc, width, height); break;
        }

        var first = Math.Max(0, (int)Math.Floor(offset / t.BarWidth));
        var last = Math.Min(t.Bars.Count, (int)Math.Ceiling((offset + width) / t.BarWidth));
        for (var i = first; i <= last; i++)
        {
            var x = Math.Round(i * t.BarWidth - offset) + 0.5;
            var section = i == t.Bars.Count || i == 0 || t.Bars[i].FirstOfSection;
            dc.DrawLine(section ? SectionPen : BarPen, new Point(x, 0), new Point(x, height));
        }
    }

    private void DrawWave(DrawingContext dc, double width, double height)
    {
        var stem = Stem!;
        var t = Context.Timeline;
        var blocksPerSecond = stem.SampleRate / (double)StemAudio.PeakBlock;
        var mid = height / 2;
        var half = height / 2 - 3;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            var top = new List<Point>();
            var bottom = new List<Point>();
            var end = Math.Min(width, t.TotalWidth - Context.Offset);
            for (var x = 0.0; x < end; x += 1)
            {
                var t0 = t.XToTime(Context.Offset + x);
                var t1 = t.XToTime(Context.Offset + x + 1);
                var b0 = Math.Clamp((int)(t0 * blocksPerSecond), 0, stem.Peaks.Length - 1);
                var b1 = Math.Clamp((int)Math.Ceiling(t1 * blocksPerSecond), b0 + 1, stem.Peaks.Length);
                float peak = 0;
                for (var b = b0; b < b1; b++) peak = Math.Max(peak, stem.Peaks[b]);
                var h = Math.Min(1, Math.Sqrt(peak)) * half;  // square root: quiet parts stay visible
                top.Add(new Point(x, mid - h));
                bottom.Add(new Point(x, mid + h));
            }
            if (top.Count > 1)
            {
                g.BeginFigure(top[0], true, true);
                g.PolyLineTo(top.Skip(1).ToList(), false, false);
                bottom.Reverse();
                g.PolyLineTo(bottom, false, false);
            }
        }
        geometry.Freeze();
        dc.PushOpacity(Muted ? 0.25 : 0.9);
        dc.DrawGeometry(WaveBrush, null, geometry);
        dc.Pop();
    }

    private void DrawChords(DrawingContext dc, double width, double height)
    {
        var t = Context.Timeline;
        var key = Context.Song.Manifest.Scales.FirstOrDefault()?.Scale;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        string? previous = null;
        foreach (var span in Context.Song.Manifest.Chapters.SelectMany(c => c.Chords))
        {
            if (span.Label == previous || span.Label == "N") { previous = span.Label; continue; }
            previous = span.Label;
            var x = t.TimeToX(span.Start.TotalSeconds) - Context.Offset;
            if (x > width) break;
            var xEnd = t.TimeToX(span.End.TotalSeconds) - Context.Offset;
            if (xEnd < -200) continue;
            var playing = Context.Position >= span.Start.TotalSeconds && Context.Position < span.End.TotalSeconds;
            var name = ChordSheet.ChordName(span.Label, key, Context.RomanChords);
            var text = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                UiBold, 15, playing ? CurrentBrush : TextBrush, dpi);
            dc.DrawLine(ChordTick, new Point(x + 1, 6), new Point(x + 1, height - 6));
            dc.DrawText(text, new Point(x + 6, (height - text.Height) / 2));
        }
    }

    private void DrawLyrics(DrawingContext dc, double width, double height)
    {
        var lyrics = Context.Song.Manifest.Lyrics;
        if (lyrics is null) return;
        var t = Context.Timeline;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var lastRight = double.NegativeInfinity;
        foreach (var line in lyrics.Lines.Where(l => l.Start is not null))
        {
            var words = line.Words.Count > 0
                ? line.Words.Select((w, i) => (w.Text.Trim(), w.Start.TotalSeconds,
                    (w.End ?? (i + 1 < line.Words.Count ? line.Words[i + 1].Start : line.End ?? w.Start + TimeSpan.FromSeconds(0.5))).TotalSeconds)).ToList()
                : [(line.Text.Trim(), line.Start!.Value.TotalSeconds, (line.End ?? line.Start!.Value + TimeSpan.FromSeconds(2)).TotalSeconds)];
            foreach (var (word, start, end) in words)
            {
                if (word.Length == 0) continue;
                var x = t.TimeToX(start) - Context.Offset;
                if (x > width + 10) return;
                var current = Context.Position >= start && Context.Position < end;
                var text = new FormattedText(word, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    current ? UiBold : UiFace, 14, current ? CurrentBrush : TextBrush, dpi);
                x = Math.Max(x, lastRight + 4);  // fast words: keep them readable, in order
                lastRight = x + text.Width;
                if (lastRight < 0) continue;
                dc.DrawText(text, new Point(x, (height - text.Height) / 2));
            }
        }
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
