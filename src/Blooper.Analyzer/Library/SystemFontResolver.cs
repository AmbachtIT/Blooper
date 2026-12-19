using PdfSharp.Fonts;

namespace Blooper.Analyzer.Library;

/// <summary>
/// Finds the fonts <see cref="TabsPdf"/> uses in the Windows font folders. PDFsharp's own
/// Windows support knows only a few families (not Consolas or Malgun Gothic).
/// Consolas falls back to Courier New, the others to Arial.
/// </summary>
internal sealed class SystemFontResolver : IFontResolver
{
    // family -> file names for regular, bold, italic, bold italic
    private static readonly Dictionary<string, string[]> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Consolas"] = ["consola.ttf", "consolab.ttf", "consolai.ttf", "consolaz.ttf"],
        ["Courier New"] = ["cour.ttf", "courbd.ttf", "couri.ttf", "courbi.ttf"],
        ["Arial"] = ["arial.ttf", "arialbd.ttf", "ariali.ttf", "arialbi.ttf"],
        ["Malgun Gothic"] = ["malgun.ttf", "malgunbd.ttf", "malgun.ttf", "malgunbd.ttf"],
        ["Segoe UI Symbol"] = ["seguisym.ttf", "seguisym.ttf", "seguisym.ttf", "seguisym.ttf"],
    };

    private static readonly Dictionary<string, string> Fallbacks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Consolas"] = "Courier New",
        ["Malgun Gothic"] = "Arial",
    };

    private static readonly string[] Folders =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts"),
    ];

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        for (var family = familyName; family is not null; family = Fallbacks.GetValueOrDefault(family))
        {
            if (!Files.TryGetValue(family, out var files)) continue;
            var file = files[(bold ? 1 : 0) + (italic ? 2 : 0)];
            if (Find(file) is not null) return new FontResolverInfo(file);
        }
        return PlatformFontResolver.ResolveTypeface(familyName, bold, italic);
    }

    public byte[]? GetFont(string faceName)
        => Find(faceName) is { } path ? File.ReadAllBytes(path) : null;

    private static string? Find(string file)
        => Folders.Select(f => Path.Combine(f, file)).FirstOrDefault(File.Exists);
}
