using System.IO.Compression;
using System.Security;
using System.Text;

namespace Lumora.Core.Tests;

// A real .xlsx (OOXML) built in memory for the example pack's File bindings. Numbers are written as numeric
// cells and text as inline strings, as spreadsheet apps do.
internal static class EstimatesWorkbook
{
    public const string FileName = "estimates_2026.xlsx";

    public static readonly string[][] Offices =
    [
        ["Office code", "Office", "Region"],
        ["TK1", "Tokyo 1 office", "Kanto"],
        ["OS1", "Osaka office", "Kansai"],
        ["CB1", "Chiba office", "Kanto"]
    ];

    // Tokyo 1: 2 won, 1 lost, 1 submitted -> win rate 2 / 3. Rows 9-12 are deliberately invalid.
    public static readonly string[][] Projects =
    [
        ["Code", "Project", "Office code", "Status", "Contract value (JPY m)", "Submitted"],
        ["P-101", "Bridge renewal", "TK1", "Won", "540", "46083"],
        ["P-102", "Apron extension", "TK1", "Lost", "320", "2026-04-11"],
        ["P-103", "Tunnel repair", "TK1", "Won", "210", "2026-05-20"],
        ["P-104", "Station roof", "TK1", "Submitted", "150", "2026-07-01"],
        ["P-201", "Harbor wall", "OS1", "Won", "610", "2026-02-14"],
        ["P-202", "Office tower", "OS1", "Lost", "880", "2026-06-30"],
        ["P-301", "School gym", "CB1", "Draft", "95", ""],
        ["P-999", "Broken value", "TK1", "Won", "n/a", ""],
        ["P-998", "Unknown status", "TK1", "Pending", "10", ""],
        ["P-101", "Duplicate", "TK1", "Won", "1", ""],
        ["", "No code", "TK1", "Won", "1", ""]
    ];

    public static readonly string[][] Lines =
    [
        ["Line", "Project code", "Work item", "Quantity", "Unit", "Unit price"],
        ["L1", "P-101", "Shot blasting", "1200", "m2", "4500"],
        ["L2", "P-101", "Coating", "1200", "m2", "6200"],
        ["L3", "P-103", "Concrete repair", "80", "m3", "52000"]
    ];

    public static byte[] Create() => Create(("Offices", Offices), ("Projects", Projects), ("Lines", Lines));

    public static byte[] Create(params (string Name, string[][] Rows)[] sheets)
    {
        const string main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var entries = new List<(string, string)>
        {
            ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
            ("xl/workbook.xml", $"<workbook xmlns=\"{main}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>" +
                string.Concat(sheets.Select((sheet, index) => $"<sheet name=\"{SecurityElement.Escape(sheet.Name)}\" sheetId=\"{index + 1}\" r:id=\"rId{index + 1}\"/>")) +
                "</sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                string.Concat(sheets.Select((_, index) => $"<Relationship Id=\"rId{index + 1}\" Target=\"worksheets/sheet{index + 1}.xml\"/>")) +
                "</Relationships>")
        };
        for (var index = 0; index < sheets.Length; index++)
        {
            var data = new StringBuilder();
            for (var row = 0; row < sheets[index].Rows.Length; row++)
            {
                data.Append($"<row r=\"{row + 1}\">");
                for (var column = 0; column < sheets[index].Rows[row].Length; column++)
                {
                    var value = sheets[index].Rows[row][column];
                    if (value.Length == 0) continue;
                    var reference = $"{(char)('A' + column)}{row + 1}";
                    data.Append(row > 0 && decimal.TryParse(value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _)
                        ? $"<c r=\"{reference}\"><v>{value}</v></c>"
                        : $"<c r=\"{reference}\" t=\"inlineStr\"><is><t>{SecurityElement.Escape(value)}</t></is></c>");
                }
                data.Append("</row>");
            }
            entries.Add(($"xl/worksheets/sheet{index + 1}.xml", $"<worksheet xmlns=\"{main}\"><sheetData>{data}</sheetData></worksheet>"));
        }
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            foreach (var (path, text) in entries)
            {
                // A fixed entry time keeps the bytes, and so the hash, the same on every call: with the clock's time,
                // two calls on either side of a two-second boundary differed (a flaky hash test, 2026-12-16).
                var entry = archive.CreateEntry(path);
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(text);
            }
        return stream.ToArray();
    }
}
