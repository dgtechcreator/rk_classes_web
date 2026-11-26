using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace SchoolMS.Web.Utils;

/// <summary>One sheet of an Excel file: a header row, the data rows and (optionally) a bold total row at the end.
/// A cell may be text, a number, a date or null (empty).</summary>
public class XlsxSheet(string name, params string[] headers)
{
    public string Name { get; } = name;
    public string[] Headers { get; } = headers;
    public List<object?[]> Rows { get; } = new();
    public object?[]? Total { get; set; }
    public void Add(params object?[] cells) => Rows.Add(cells);
}

/// <summary>A small .xlsx writer (an .xlsx file is a zip of XML files): bold frozen header with filter buttons, real numbers and
/// dates so Excel can add up and sort them, columns sized to their text. Text is always written as text, never as a formula.</summary>
public static class XlsxWriter
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    // Cell styles, in the order of <cellXfs> in Styles()
    const int Plain = 0, Header = 1, Whole = 2, Money = 3, Date = 4, Bold = 5, BoldWhole = 6, BoldMoney = 7;

    public static byte[] Write(params XlsxSheet[] sheets)
    {
        var names = SheetNames(sheets);
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Part(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path, CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
                w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                w.Write(xml);
            }

            var types = new StringBuilder("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            var book = new StringBuilder();
            var filters = new StringBuilder();
            var rels = new StringBuilder("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 0; i < sheets.Length; i++)
            {
                int n = i + 1;
                types.Append($"<Override PartName=\"/xl/worksheets/sheet{n}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
                book.Append($"<sheet name=\"{Esc(names[i])}\" sheetId=\"{n}\" r:id=\"rId{n}\"/>");
                rels.Append($"<Relationship Id=\"rId{n}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{n}.xml\"/>");
                filters.Append($"<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"{i}\" hidden=\"1\">'{Esc(names[i].Replace("'", "''"))}'!$A$1:${Col(sheets[i].Headers.Length - 1)}${sheets[i].Rows.Count + 1}</definedName>");
                Part($"xl/worksheets/sheet{n}.xml", Sheet(sheets[i]));
            }
            rels.Append($"<Relationship Id=\"rId{sheets.Length + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");

            Part("[Content_Types].xml", types.Append("</Types>").ToString());
            Part("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Part("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                $"<sheets>{book}</sheets><definedNames>{filters}</definedNames></workbook>");
            Part("xl/_rels/workbook.xml.rels", rels.ToString());
            Part("xl/styles.xml", Styles());
        }
        return ms.ToArray();
    }

    static string Sheet(XlsxSheet s)
    {
        var all = new List<object?[]> { s.Headers };
        all.AddRange(s.Rows);
        if (s.Total != null) all.Add(s.Total);

        var x = new StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
        for (int c = 0; c < s.Headers.Length; c++)
        {
            int len = all.Max(r => c < r.Length ? r[c] switch { null => 0, string t => t.Length, DateTime => 11, _ => 12 } : 0);
            x.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{Math.Clamp(len + 3, 9, 45)}\" customWidth=\"1\"/>");
        }
        x.Append("</cols><sheetData>");
        for (int r = 0; r < all.Count; r++)
        {
            bool header = r == 0, total = s.Total != null && r == all.Count - 1;
            x.Append($"<row r=\"{r + 1}\">");
            for (int c = 0; c < all[r].Length; c++) x.Append(Cell($"{Col(c)}{r + 1}", all[r][c], header, total));
            x.Append("</row>");
        }
        x.Append($"</sheetData><autoFilter ref=\"A1:{Col(s.Headers.Length - 1)}{s.Rows.Count + 1}\"/></worksheet>");
        return x.ToString();
    }

    static string Cell(string at, object? v, bool header, bool total)
    {
        string Number(string n, int style) => $"<c r=\"{at}\" s=\"{style}\"><v>{n}</v></c>";
        switch (v)
        {
            case null: return "";
            case DateTime d: return Number(d.ToOADate().ToString(CultureInfo.InvariantCulture), Date);
            case int or long: return Number(Convert.ToString(v, CultureInfo.InvariantCulture)!, total ? BoldWhole : Whole);
            case decimal or double:
                var m = Convert.ToDecimal(v);
                var whole = m == Math.Truncate(m);
                return Number(m.ToString(CultureInfo.InvariantCulture), whole ? (total ? BoldWhole : Whole) : (total ? BoldMoney : Money));
            default:
                var text = v.ToString() ?? "";
                if (text.Length == 0) return "";
                return $"<c r=\"{at}\" s=\"{(header ? Header : total ? Bold : Plain)}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Esc(text)}</t></is></c>";
        }
    }

    static string Styles() =>
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"dd\\-mm\\-yyyy\"/></numFmts>" +
        "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
        "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFDBEAFE\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
        "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"8\">" +
        Xf(0, 0, 0) + Xf(0, 1, 2) + Xf(3, 0, 0) + Xf(4, 0, 0) + Xf(164, 0, 0) + Xf(0, 1, 0) + Xf(3, 1, 0) + Xf(4, 1, 0) +
        "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";

    static string Xf(int format, int font, int fill) =>
        $"<xf numFmtId=\"{format}\" fontId=\"{font}\" fillId=\"{fill}\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\"/>";

    /// Column letters: 0 = A, 25 = Z, 26 = AA.
    static string Col(int i) => i < 26 ? ((char)('A' + i)).ToString() : Col(i / 26 - 1) + Col(i % 26);

    /// Excel allows 31 characters, none of []:*?/\ and no two sheets with the same name.
    static List<string> SheetNames(XlsxSheet[] sheets)
    {
        var used = new List<string>();
        foreach (var s in sheets)
        {
            var n = new string(s.Name.Where(c => !"[]:*?/\\".Contains(c)).ToArray()).Trim();
            if (n.Length == 0) n = "Sheet";
            if (n.Length > 28) n = n[..28];
            var unique = n;
            for (int i = 2; used.Contains(unique, StringComparer.OrdinalIgnoreCase); i++) unique = $"{n} {i}";
            used.Add(unique);
        }
        return used;
    }

    static string Esc(string s)
    {
        var b = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length && b.Length < 32000; i++)
        {
            char c = s[i];
            if (c == '&') b.Append("&amp;");
            else if (c == '<') b.Append("&lt;");
            else if (c == '>') b.Append("&gt;");
            else if (c == '"') b.Append("&quot;");
            else if (XmlConvert.IsXmlChar(c)) b.Append(c);
            else if (i + 1 < s.Length && char.IsSurrogatePair(c, s[i + 1])) { b.Append(c).Append(s[i + 1]); i++; }
        }
        return b.ToString();
    }
}
