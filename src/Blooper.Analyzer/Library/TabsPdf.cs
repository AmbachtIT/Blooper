using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Blooper.Analyzer.Library;

/// <summary>
/// The chord sheet (<see cref="ChordSheet.Lines"/>) as an A4 PDF: chords, bar grids and lyrics
/// in a monospaced font so chords stay above their words, sized so the longest line fits.
/// A chord line never ends up on another page than its lyric line, nor a section header
/// without its bars.
/// </summary>
public static class TabsPdf
{
    private const double PageWidth = 595.28, PageHeight = 841.89; // A4 in points
    private const double Margin = 42, FooterSpace = 24;
    private const string Mono = "Consolas", Sans = "Arial";
    private const double MaxMonoSize = 10.5, MinMonoSize = 6.5;

    private static readonly XColor ChordColor = XColor.FromArgb(0x1F, 0x4E, 0x9A);
    private static readonly XColor BarsColor = XColor.FromArgb(0x55, 0x55, 0x55);
    private static readonly XColor SectionBand = XColor.FromArgb(0xEC, 0xEF, 0xF4);

    static TabsPdf()
    {
        // Can be set only once per process; a resolver set by someone else is kept.
        try { GlobalFontSettings.FontResolver ??= new SystemFontResolver(); }
        catch (InvalidOperationException) { }
    }

    public static void Write(IReadOnlyList<SheetLine> lines, string footer, string path)
    {
        var measure = XGraphics.CreateMeasureContext(new XSize(PageWidth, PageHeight), XGraphicsUnit.Point, XPageDirection.Downwards);
        var width = PageWidth - 2 * Margin;

        // Mono font size: the largest that fits the longest chord/bar/lyric line.
        var longest = lines.Where(IsMono).Select(l => l.Text.Length).DefaultIfEmpty(40).Max();
        var charWidth = measure.MeasureString("M", new XFont(Mono, 10)).Width / 10; // per point of size
        var monoSize = Math.Clamp(width / (Math.Max(longest, 1) * charWidth), MinMonoSize, MaxMonoSize);

        var styles = new Dictionary<SheetLineKind, Style>
        {
            [SheetLineKind.Title] = new(new XFont(Sans, 16, XFontStyleEx.Bold), XColors.Black, 22),
            [SheetLineKind.Info] = new(new XFont(Sans, 10), XColors.Black, 14),
            [SheetLineKind.Note] = new(new XFont(Sans, 8, XFontStyleEx.Italic), XColors.Gray, 12),
            [SheetLineKind.Blank] = new(new XFont(Sans, 6), XColors.Black, 6),
            [SheetLineKind.Section] = new(new XFont(Sans, 11, XFontStyleEx.Bold), XColors.Black, 18),
            [SheetLineKind.Bars] = new(new XFont(Mono, monoSize), BarsColor, monoSize * 1.35),
            [SheetLineKind.Chords] = new(new XFont(Mono, monoSize, XFontStyleEx.Bold), ChordColor, monoSize * 1.2),
            [SheetLineKind.Lyric] = new(new XFont(Mono, monoSize), XColors.Black, monoSize * 1.5),
            [SheetLineKind.Melody] = new(new XFont(Mono, monoSize), XColors.Black, 0),
        };
        var staff = new MelodyStaff(monoSize, charWidth * monoSize, Margin, lines.Where(l => l.Kind == SheetLineKind.Melody));
        double Height(SheetLine l) => l.Kind == SheetLineKind.Melody ? staff.Height(l) : styles[l.Kind].Height;

        // Lay out first (so the footer can say "page n of N"), then draw.
        var pages = new List<List<(SheetLine Line, double Y)>> { new() };
        var y = Margin;
        var bottom = PageHeight - Margin - FooterSpace;
        foreach (var block in Blocks(lines))
        {
            var height = block.Sum(Height);
            var fitsOnEmptyPage = height <= bottom - Margin;
            if (y + height > bottom && pages[^1].Count > 0 && fitsOnEmptyPage)
            {
                pages.Add([]);
                y = Margin;
            }
            foreach (var line in block)
            {
                if (y + Height(line) > bottom && pages[^1].Count > 0)
                {
                    pages.Add([]);
                    y = Margin;
                }
                // no blank space at the top of a page
                if (line.Kind == SheetLineKind.Blank && pages[^1].Count == 0) continue;
                pages[^1].Add((line, y));
                y += Height(line);
            }
        }

        using var document = new PdfDocument();
        document.Info.Title = lines.FirstOrDefault(l => l.Kind == SheetLineKind.Title)?.Text ?? footer;
        document.Info.Creator = "Blooper";
        var footerFont = new XFont(Sans, 8);
        for (var p = 0; p < pages.Count; p++)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(PageWidth);
            page.Height = XUnit.FromPoint(PageHeight);
            using var gfx = XGraphics.FromPdfPage(page);
            foreach (var (line, top) in pages[p])
            {
                var style = styles[line.Kind];
                if (line.Kind == SheetLineKind.Melody)
                {
                    staff.Draw(gfx, line, top);
                    continue;
                }
                if (line.Kind == SheetLineKind.Section)
                    gfx.DrawRectangle(new XSolidBrush(SectionBand), Margin - 4, top + 1, width + 8, style.Height - 3);
                if (line.Text.Length == 0) continue;
                var font = Fallback(line.Text, style.Font);
                gfx.DrawString(line.Text, font, new XSolidBrush(style.Color),
                    new XRect(Margin, top + 2, width, style.Height), XStringFormats.TopLeft);
            }
            gfx.DrawString($"{footer}  ·  page {p + 1} of {pages.Count}", footerFont, XBrushes.Gray,
                new XRect(Margin, PageHeight - Margin, width, 12), XStringFormats.TopRight);
        }
        document.Save(path);
    }

    private sealed record Style(XFont Font, XColor Color, double Height);

    private static bool IsMono(SheetLine l) => l.Kind is SheetLineKind.Bars or SheetLineKind.Chords or SheetLineKind.Lyric;

    /// <summary>Lines that must stay on one page: a section header with its bar grid; melody, chords and lyric of one line.</summary>
    internal static IEnumerable<List<SheetLine>> Blocks(IReadOnlyList<SheetLine> lines)
    {
        for (var i = 0; i < lines.Count;)
        {
            var block = new List<SheetLine> { lines[i++] };
            if (block[0].Kind == SheetLineKind.Section)
                while (i < lines.Count && lines[i].Kind == SheetLineKind.Bars) block.Add(lines[i++]);
            else if (block[0].Kind is SheetLineKind.Melody or SheetLineKind.Chords)
            {
                if (block[0].Kind == SheetLineKind.Melody && i < lines.Count && lines[i].Kind == SheetLineKind.Chords) block.Add(lines[i++]);
                if (i < lines.Count && lines[i].Kind == SheetLineKind.Lyric) block.Add(lines[i++]);
            }
            yield return block;
        }
    }

    /// <summary>Consolas and Arial have no Korean, kana or CJK glyphs: Malgun Gothic has them (KS X 1001).</summary>
    private static XFont Fallback(string text, XFont font)
    {
        static bool Hangul(char c) => c is >= '\uAC00' and <= '\uD7AF' or >= '\u1100' and <= '\u11FF' or >= '\u3130' and <= '\u318F';
        static bool Cjk(char c) => c is >= '\u3040' and <= '\u30FF' or >= '\u4E00' and <= '\u9FFF' or >= '\uFF00' and <= '\uFFEF';
        return text.Any(c => Hangul(c) || Cjk(c)) ? new XFont("Malgun Gothic", font.Size, font.Style) : font;
    }
}
