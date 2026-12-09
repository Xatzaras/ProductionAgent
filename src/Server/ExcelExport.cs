using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace ProductionAgent.Server;

public record ExcelExportRequest(string? Title, string[] Columns, string[]? Types, List<string?[]> Rows);

public static class ExcelExport
{
    private static readonly HashSet<string> NumericSqlTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "int", "smallint", "bigint", "tinyint", "decimal", "numeric", "float", "real", "money", "smallmoney"
    };

    public static byte[] BuildXlsx(ExcelExportRequest request)
    {
        if (request.Columns is null || request.Columns.Length is < 1 or > SavedQueryPolicy.MaxColumns)
            throw new ArgumentException("Μη έγκυρο πλήθος στηλών για εξαγωγή Excel.");
        if (request.Rows is null || request.Rows.Count > SavedQueryPolicy.MaxRows || request.Rows.Any(r => r is null || r.Length != request.Columns.Length))
            throw new ArgumentException("Μη έγκυρα δεδομένα γραμμών για εξαγωγή Excel.");

        var sheetName = SanitizeSheetName(request.Title);
        var widths = ComputeWidths(request.Columns, request.Rows);

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "[Content_Types].xml",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""");

            WriteEntry(archive, "_rels/.rels",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");

            WriteEntry(archive, "xl/_rels/workbook.xml.rels",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");

            WriteEntry(archive, "xl/styles.xml",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><color rgb="FF102E2A"/><name val="Calibri"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFEAF1EA"/></patternFill></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/></cellXfs></styleSheet>""");

            var wbEntry = archive.CreateEntry("xl/workbook.xml", CompressionLevel.Fastest);
            using (var wbStream = wbEntry.Open())
            using (var writer = XmlWriter.Create(wbStream, XmlSettings()))
            {
                writer.WriteStartDocument(true);
                writer.WriteStartElement("workbook", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
                writer.WriteAttributeString("xmlns", "r", null, "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
                writer.WriteStartElement("sheets");
                writer.WriteStartElement("sheet");
                writer.WriteAttributeString("name", sheetName);
                writer.WriteAttributeString("sheetId", "1");
                writer.WriteAttributeString("r", "id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships", "rId1");
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            var sheetEntry = archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest);
            using (var sheetStream = sheetEntry.Open())
            using (var writer = XmlWriter.Create(sheetStream, XmlSettings()))
            {
                const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                writer.WriteStartDocument(true);
                writer.WriteStartElement("worksheet", ns);
                writer.WriteStartElement("sheetViews");
                writer.WriteStartElement("sheetView");
                writer.WriteAttributeString("workbookViewId", "0");
                writer.WriteStartElement("pane");
                writer.WriteAttributeString("ySplit", "1");
                writer.WriteAttributeString("topLeftCell", "A2");
                writer.WriteAttributeString("activePane", "bottomLeft");
                writer.WriteAttributeString("state", "frozen");
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteEndElement();

                writer.WriteStartElement("cols");
                for (var i = 0; i < widths.Length; i++)
                {
                    writer.WriteStartElement("col");
                    writer.WriteAttributeString("min", (i + 1).ToString(CultureInfo.InvariantCulture));
                    writer.WriteAttributeString("max", (i + 1).ToString(CultureInfo.InvariantCulture));
                    writer.WriteAttributeString("width", widths[i].ToString(CultureInfo.InvariantCulture));
                    writer.WriteAttributeString("customWidth", "1");
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();

                writer.WriteStartElement("sheetData");
                writer.WriteStartElement("row");
                writer.WriteAttributeString("r", "1");
                for (var c = 0; c < request.Columns.Length; c++)
                    WriteStringCell(writer, ColumnLetter(c) + "1", request.Columns[c], style: "1");
                writer.WriteEndElement();

                for (var r = 0; r < request.Rows.Count; r++)
                {
                    var rowNum = (r + 2).ToString(CultureInfo.InvariantCulture);
                    writer.WriteStartElement("row");
                    writer.WriteAttributeString("r", rowNum);
                    var row = request.Rows[r];
                    for (var c = 0; c < row.Length; c++)
                    {
                        var val = row[c];
                        if (val is null) continue;
                        var cellRef = ColumnLetter(c) + rowNum;
                        var typeName = request.Types is not null && c < request.Types.Length ? request.Types[c] : null;
                        if (typeName is not null && NumericSqlTypes.Contains(typeName) &&
                            double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric) && double.IsFinite(numeric))
                        {
                            writer.WriteStartElement("c");
                            writer.WriteAttributeString("r", cellRef);
                            writer.WriteElementString("v", numeric.ToString("G17", CultureInfo.InvariantCulture));
                            writer.WriteEndElement();
                        }
                        else
                        {
                            WriteStringCell(writer, cellRef, val);
                        }
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();

                var lastCol = ColumnLetter(request.Columns.Length - 1);
                var lastRow = (request.Rows.Count + 1).ToString(CultureInfo.InvariantCulture);
                writer.WriteStartElement("autoFilter");
                writer.WriteAttributeString("ref", $"A1:{lastCol}{lastRow}");
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
        }
        return stream.ToArray();
    }

    private static XmlWriterSettings XmlSettings() => new() { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = false, CheckCharacters = false };

    private static void WriteEntry(ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static void WriteStringCell(XmlWriter writer, string cellRef, string? value, string? style = null)
    {
        writer.WriteStartElement("c");
        writer.WriteAttributeString("r", cellRef);
        writer.WriteAttributeString("t", "inlineStr");
        if (style is not null) writer.WriteAttributeString("s", style);
        writer.WriteStartElement("is");
        writer.WriteStartElement("t");
        writer.WriteAttributeString("xml", "space", null, "preserve");
        writer.WriteString(CleanXmlString(value ?? ""));
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static string CleanXmlString(string value)
    {
        if (value.Length == 0) return value;
        StringBuilder? sb = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var valid = c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD);
            if (!valid)
            {
                sb ??= new StringBuilder(value, 0, i, value.Length);
            }
            else
            {
                sb?.Append(c);
            }
        }
        return sb?.ToString() ?? value;
    }

    private static string SanitizeSheetName(string? title)
    {
        var raw = string.IsNullOrWhiteSpace(title) ? "Αποτελέσματα" : title.Trim();
        var cleaned = new string(raw.Where(c => c is not (':' or '\\' or '/' or '?' or '*' or '[' or ']')).ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = "Αποτελέσματα";
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }

    private static int[] ComputeWidths(string[] columns, List<string?[]> rows)
    {
        var widths = columns.Select(c => Math.Max(10, (c?.Length ?? 8) + 4)).ToArray();
        foreach (var row in rows.Take(100))
        {
            for (var i = 0; i < widths.Length; i++)
            {
                var len = (row[i]?.Length ?? 0) + 3;
                if (len > widths[i]) widths[i] = len;
            }
        }
        for (var i = 0; i < widths.Length; i++)
            widths[i] = Math.Clamp(widths[i], 10, 52);
        return widths;
    }

    private static string ColumnLetter(int zeroBasedIndex)
    {
        var index = zeroBasedIndex + 1;
        var sb = new StringBuilder();
        while (index > 0)
        {
            index--;
            sb.Insert(0, (char)('A' + (index % 26)));
            index /= 26;
        }
        return sb.ToString();
    }
}
