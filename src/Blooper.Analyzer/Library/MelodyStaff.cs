using PdfSharp.Drawing;

namespace Blooper.Analyzer.Library;

/// <summary>
/// Draws a melody line as noteheads on a small treble staff above the lyric line, each at
/// its pitch and above the word where it is sung, with a thin line for how long it lasts
/// (no rhythm values: the timing is shown, not quantized). Male-range melodies use the
/// tenor clef convention: treble clef with an 8 below, notes written an octave higher.
/// </summary>
internal sealed class MelodyStaff
{
    private const string Symbols = "Segoe UI Symbol";
    private const int BottomLine = 30, TopLine = 38; // diatonic steps of E4 and F5
    private static readonly XColor NoteColor = XColor.FromArgb(0x7A, 0x2E, 0x8E);
    private static readonly XColor StaffColor = XColor.FromArgb(0x9A, 0x9A, 0x9A);

    private readonly double _space;      // distance between staff lines
    private readonly double _charWidth;  // width of one text column
    private readonly double _left;
    private readonly int _octaveShift;   // 12 for the "treble 8" clef

    public MelodyStaff(double monoSize, double charWidth, double left, IEnumerable<SheetLine> melodyLines)
    {
        _space = monoSize * 0.42;
        _charWidth = charWidth;
        _left = left;
        var pitches = melodyLines.SelectMany(l => l.Notes).Select(n => n.Midi).Order().ToList();
        _octaveShift = pitches.Count > 0 && pitches[pitches.Count / 2] < 62 ? 12 : 0;
    }

    public bool OctaveDown => _octaveShift != 0;

    public double Height(SheetLine line)
    {
        var (lo, hi) = Range(line);
        return (hi - lo) * _space / 2 + _space * 1.5;
    }

    public void Draw(XGraphics gfx, SheetLine line, double top)
    {
        var (lo, hi) = Range(line);
        double Y(int step) => top + _space * 0.75 + (hi - step) * _space / 2;
        double X(double column) => _left + column * _charWidth;

        var right = X(Math.Max(line.Notes.Max(n => n.EndColumn), 8) + 1);
        var staffPen = new XPen(StaffColor, 0.4);
        for (var step = BottomLine; step <= TopLine; step += 2) gfx.DrawLine(staffPen, _left - 16, Y(step), right, Y(step));

        // clef in the margin, with an 8 below for melodies written an octave up
        var clefFont = new XFont(Symbols, _space * 6.2);
        gfx.DrawString("\U0001D11E", clefFont, XBrushes.DimGray, new XPoint(_left - 17, Y(BottomLine) + _space * 1.3), XStringFormats.BaseLineLeft);
        if (OctaveDown)
            gfx.DrawString("8", new XFont("Arial", _space * 1.6), XBrushes.DimGray,
                new XPoint(_left - 13, Y(BottomLine) + _space * 3.1), XStringFormats.BaseLineLeft);

        var brush = new XSolidBrush(NoteColor);
        var durationPen = new XPen(XColor.FromArgb(0x70, NoteColor), _space * 0.3);
        var accidentalFont = new XFont(Symbols, _space * 2.2);
        var head = (W: _space * 1.3, H: _space * 0.95);
        foreach (var note in line.Notes)
        {
            var (step, accidental) = Position(note);
            var x = X(note.StartColumn);
            var y = Y(step);
            foreach (var ledger in Ledgers(step))
                gfx.DrawLine(staffPen, x - head.W * 0.35, Y(ledger), x + head.W * 1.35, Y(ledger));
            var end = X(note.EndColumn);
            if (end > x + head.W * 1.2) gfx.DrawLine(durationPen, x + head.W, y, end, y);
            gfx.DrawEllipse(brush, x, y - head.H / 2, head.W, head.H);
            if (accidental != 0)
                gfx.DrawString(accidental > 0 ? "\u266F" : "\u266D", accidentalFont, brush,
                    new XPoint(x - _space * 1.0, y + _space * 0.6), XStringFormats.BaseLineLeft);
        }
    }

    /// <summary>Steps from the lowest to the highest point drawn (staff, notes, ledger lines).</summary>
    private (int Lo, int Hi) Range(SheetLine line)
    {
        var steps = line.Notes.Select(n => Position(n).Step).ToList();
        return (Math.Min(BottomLine - 2, steps.DefaultIfEmpty(BottomLine).Min() - 1),
                Math.Max(TopLine + 2, steps.DefaultIfEmpty(TopLine).Max() + 1));
    }

    private static readonly Dictionary<char, int> Letters = new() { ['C'] = 0, ['D'] = 1, ['E'] = 2, ['F'] = 3, ['G'] = 4, ['A'] = 5, ['B'] = 6 };

    /// <summary>Diatonic step (C0 = 0, E4 = 30) and accidental (+1 sharp, -1 flat) of the written note.</summary>
    internal (int Step, int Accidental) Position(SheetNote note)
    {
        // The name carries the spelling ("Bb3"); the written octave follows from the MIDI number.
        var letter = Letters[note.Name[0]];
        var accidental = note.Name.Length > 1 && note.Name[1] == '#' ? 1 : note.Name.Length > 1 && note.Name[1] == 'b' ? -1 : 0;
        var written = note.Midi + _octaveShift;
        var natural = written - accidental; // the letter's own pitch
        var octave = (int)Math.Floor(natural / 12.0) - 1;
        return (octave * 7 + letter, accidental);
    }

    private static IEnumerable<int> Ledgers(int step)
    {
        for (var s = BottomLine - 2; s >= step; s -= 2) yield return s;
        for (var s = TopLine + 2; s <= step; s += 2) yield return s;
    }
}
