using System.Security.Cryptography;
using System.Text.Json;
using ClosedXML.Excel;

namespace Blooper.Analyzer.Library;

public sealed record CatalogEntry
{
    public required string FileName { get; init; }        // relative to the library root
    public required string Md5 { get; init; }
    public required string Status { get; init; }          // "ok" or "failed"
    public string Artist { get; init; } = "";
    public string Title { get; init; } = "";
    public double LengthSeconds { get; init; }
    public string Key { get; init; } = "";
    public string Time { get; init; } = "";
    public int StemCount { get; init; }
    public IReadOnlyList<string> Stems { get; init; } = [];
    public double? Quality { get; init; }
    public string QualityWeakest { get; init; } = "";
    public double? Complexity { get; init; }
    public string OutputFolder { get; init; } = "";       // relative to the output root
    public string? Error { get; init; }
    public DateTimeOffset ProcessedAt { get; init; }
    public double ProcessingSeconds { get; init; }
}

/// <summary>
/// The list of processed songs: catalog.json (all attempts, the source of truth for
/// resuming) and songs.xlsx (the analyzed songs, for people).
/// </summary>
public sealed class Catalog
{
    public const string JsonFile = "catalog.json";
    public const string WorkbookFile = "songs.xlsx";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _root;
    private readonly List<CatalogEntry> _entries;

    private Catalog(string root, List<CatalogEntry> entries)
    {
        _root = root;
        _entries = entries;
    }

    public IReadOnlyList<CatalogEntry> Entries => _entries;

    public static Catalog Load(string outputRoot)
    {
        var path = Path.Combine(outputRoot, JsonFile);
        var entries = File.Exists(path)
            ? JsonSerializer.Deserialize<List<CatalogEntry>>(File.ReadAllText(path), JsonOptions) ?? []
            : [];
        return new Catalog(outputRoot, entries);
    }

    public CatalogEntry? Find(string fileName)
        => _entries.FirstOrDefault(e => e.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));

    public void Upsert(CatalogEntry entry)
    {
        _entries.RemoveAll(e => e.FileName.Equals(entry.FileName, StringComparison.OrdinalIgnoreCase));
        _entries.Add(entry);
    }

    public void SaveJson()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, JsonFile);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Rewrites songs.xlsx. Returns false if the file is locked (e.g. open in Excel).</summary>
    public bool TrySaveWorkbook(out string? error)
    {
        var path = Path.Combine(_root, WorkbookFile);
        try
        {
            using var wb = new XLWorkbook();
            var ws = wb.AddWorksheet("Songs");
            string[] headers =
            [
                "Artist", "Title", "Length", "Key", "Time", "Number of different stems",
                "Quality score", "Complexity", "File name", "MD5 hash of contents",
            ];
            for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];

            var row = 2;
            foreach (var e in _entries.Where(e => e.Status == "ok").OrderBy(e => e.Artist).ThenBy(e => e.Title))
            {
                ws.Cell(row, 1).Value = e.Artist;
                ws.Cell(row, 2).Value = e.Title;
                ws.Cell(row, 3).Value = TimeSpan.FromSeconds(Math.Round(e.LengthSeconds));
                ws.Cell(row, 3).Style.NumberFormat.Format = "[m]:ss";
                ws.Cell(row, 4).Value = e.Key;
                ws.Cell(row, 5).Value = e.Time;
                ws.Cell(row, 6).Value = e.StemCount;
                if (e.Quality is { } q) ws.Cell(row, 7).Value = Math.Round(q, 2);
                if (e.Complexity is { } x) ws.Cell(row, 8).Value = Math.Round(x, 2);
                ws.Cell(row, 9).Value = e.FileName;
                ws.Cell(row, 9).SetHyperlink(new XLHyperlink(Path.Combine(_root, e.OutputFolder)));
                ws.Cell(row, 10).Value = e.Md5;
                row++;
            }
            var header = ws.Range(1, 1, 1, headers.Length);
            header.Style.Font.Bold = true;
            ws.SheetView.FreezeRows(1);
            ws.Range(1, 1, Math.Max(1, row - 1), headers.Length).SetAutoFilter();
            ws.Columns().AdjustToContents(1, Math.Min(row, 200));

            var failed = _entries.Where(e => e.Status != "ok").ToList();
            if (failed.Count > 0)
            {
                var fs = wb.AddWorksheet("Failed");
                fs.Cell(1, 1).Value = "File name";
                fs.Cell(1, 2).Value = "Error";
                fs.Row(1).Style.Font.Bold = true;
                for (var i = 0; i < failed.Count; i++)
                {
                    fs.Cell(i + 2, 1).Value = failed[i].FileName;
                    fs.Cell(i + 2, 2).Value = failed[i].Error ?? "";
                }
                fs.Columns().AdjustToContents();
            }

            var tmp = Path.Combine(_root, "~songs.tmp.xlsx");
            wb.SaveAs(tmp);
            File.Move(tmp, path, overwrite: true);
            error = null;
            return true;
        }
        catch (IOException ex)
        {
            error = ex.Message;
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static string Md5Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(MD5.HashData(stream));
    }
}
