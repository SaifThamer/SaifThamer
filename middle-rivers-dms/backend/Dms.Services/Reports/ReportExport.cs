using System.Globalization;
using System.Reflection;
using ClosedXML.Excel;
using HarfBuzzSharp;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace Dms.Services;

public class ReportExport(DmsOptions options, SettingsStore settings)
{
    public static string Duration(double hours) => hours switch
    {
        < 1 => $"{Math.Round(hours * 60)} دقيقة",
        < 48 => $"{hours.ToString("0.#", CultureInfo.InvariantCulture)} ساعة",
        _ => $"{(hours / 24).ToString("0.#", CultureInfo.InvariantCulture)} يوم"
    };

    string Cell(object? v, string type) => v switch
    {
        null => "—",
        DateTime d => options.ToLocal(d).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        double h when type == "duration" => Duration(h),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? ""
    };

    public byte[] Excel(ReportResult r, string unit)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("التقرير");
        ws.RightToLeft = true;
        var n = r.Columns.Length + 1;
        void Title(int row, string text, int size) { var c = ws.Range(row, 1, row, n).Merge(); c.Value = text; c.Style.Font.SetBold().Font.SetFontSize(size); }
        Title(1, settings.Get("org.name"), 14);
        Title(2, r.Title, 13);
        Title(3, $"الفترة: {r.Period} — الجهة: {unit} — أُعد في {Cell(DateTime.UtcNow, "")}", 10);
        var row = 5;
        foreach (var (k, v) in r.Summary) { ws.Cell(row, 1).Value = k; ws.Cell(row, 3).Value = XLCellValue.FromObject(v); row++; }
        if (r.Summary.Count > 0) row++;
        ws.Cell(row, 1).Value = "ت";
        for (var c = 0; c < r.Columns.Length; c++) ws.Cell(row, c + 2).Value = r.Columns[c].Title + (r.Columns[c].Type == "duration" ? " (ساعة)" : "");
        ws.Range(row, 1, row, n).Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml("#0F4C5C"));
        var header = row;
        foreach (var data in r.Rows)
        {
            row++;
            ws.Cell(row, 1).Value = row - header;
            for (var c = 0; c < data.Length; c++)
            {
                var cell = ws.Cell(row, c + 2);
                switch (data[c])
                {
                    case null: break;
                    case DateTime d: cell.Value = options.ToLocal(d); cell.Style.DateFormat.Format = "yyyy-mm-dd hh:mm"; break;
                    case DateOnly d: cell.Value = d.ToDateTime(TimeOnly.MinValue); cell.Style.DateFormat.Format = "yyyy-mm-dd"; break;
                    case int or double: cell.Value = Convert.ToDouble(data[c]); break;
                    // نص صريح: يمنع تفسير المدخلات كصيغ Excel
                    default: cell.SetValue(data[c]!.ToString()); break;
                }
            }
        }
        var body = ws.Range(header, 1, row, n);
        body.Style.Border.SetInsideBorder(XLBorderStyleValues.Hair).Border.SetOutsideBorder(XLBorderStyleValues.Thin).Alignment.SetWrapText();
        ws.SheetView.FreezeRows(header);
        ws.Columns().AdjustToContents(header, Math.Min(row, header + 200), 6, 55);
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    // ───── PDF عربي: تشكيل الحروف عبر HarfBuzz واتجاه RTL كامل ─────

    static readonly SKTypeface Regular = LoadFont("Regular"), Bold = LoadFont("Bold");
    static SKTypeface LoadFont(string w)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Dms.Services.Fonts.IBMPlexSansArabic-{w}.ttf")!;
        return SKTypeface.FromStream(s);
    }

    sealed class Pen(SKTypeface face, float size) : IDisposable
    {
        public readonly SKFont Font = new(face, size) { Subpixel = true };
        readonly SKShaper _shaper = new(face);

        static bool IsLtr(char c) => c < 0x0590 && (char.IsAsciiLetterOrDigit(c) || c is (>= '\u00C0' and <= '\u024F'));
        static bool IsRtl(char c) => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFEFC';

        /// <summary>تقسيم مبسط ثنائي الاتجاه: مقاطع عربية ومقاطع لاتينية/رقمية تُرسم من اليمين إلى اليسار.</summary>
        static List<(string Text, bool Ltr)> Runs(string s)
        {
            var list = new List<(string, bool)>();
            int start = 0;
            while (start < s.Length)
            {
                var ltr = IsLtr(s[start]);
                var end = start + 1;
                while (end < s.Length)
                {
                    if (ltr)
                    {
                        if (IsLtr(s[end])) { end++; continue; }
                        // الفواصل داخل الرقم أو التاريخ أو العنوان تبقى ضمن المقطع اللاتيني
                        var k = end;
                        while (k < s.Length && !IsLtr(s[k]) && !IsRtl(s[k]) && s[k] != '—' && s[k] != '(' && s[k] != ')') k++;
                        if (k < s.Length && IsLtr(s[k])) { end = k + 1; continue; }
                        break;
                    }
                    if (IsLtr(s[end])) break;
                    end++;
                }
                list.Add((s[start..end], ltr));
                start = end;
            }
            return list;
        }

        SKShaper.Result Shape(string t, bool ltr)
        {
            using var b = new HarfBuzzSharp.Buffer();
            b.AddUtf16(t);
            b.GuessSegmentProperties();
            b.Direction = ltr ? Direction.LeftToRight : Direction.RightToLeft;
            if (!ltr) b.Script = Script.Arabic;
            return _shaper.Shape(b, Font);
        }

        public float Width(string s) => Runs(s).Sum(r => Shape(r.Text, r.Ltr).Width);

        public void DrawRight(SKCanvas c, string s, float right, float y, SKPaint p)
        {
            foreach (var (t, ltr) in Runs(s))
            {
                var r = Shape(t, ltr);
                right -= r.Width;
                if (r.Codepoints.Length == 0) continue;
                using var b = new SKTextBlobBuilder();
                var run = b.AllocatePositionedRun(Font, r.Codepoints.Length);
                run.SetGlyphs(r.Codepoints.Select(x => (ushort)x).ToArray());
                run.SetPositions(r.Points);
                using var blob = b.Build();
                c.DrawText(blob, right, y, p);
            }
        }

        public List<string> Wrap(string s, float width, int maxLines)
        {
            var lines = new List<string>();
            var line = "";
            foreach (var w in s.Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = line == "" ? w : line + " " + w;
                if (line != "" && Width(next) > width)
                {
                    lines.Add(line);
                    if (lines.Count == maxLines) { lines[^1] += "…"; return lines; }
                    line = w;
                }
                else line = next;
            }
            if (line != "") lines.Add(line);
            return lines;
        }

        public void Dispose() { Font.Dispose(); _shaper.Dispose(); }
    }

    public byte[] Pdf(ReportResult r, string unit)
    {
        const float W = 842, H = 595, M = 30, Line = 13;
        using var ms = new MemoryStream();
        using (var doc = SKDocument.CreatePdf(ms, new SKDocumentPdfMetadata { Title = r.Title, Creation = DateTime.UtcNow, EncodingQuality = 100, RasterDpi = 150 }))
        using (Pen big = new(Bold, 15), mid = new(Bold, 12), small = new(Regular, 8.5f), head = new(Bold, 8.5f))
        using (SKPaint ink = new() { Color = SKColor.Parse("#1B2A30"), IsAntialias = true }, mute = new() { Color = SKColor.Parse("#5B6B72"), IsAntialias = true }, white = new() { Color = SKColors.White, IsAntialias = true },
               brand = new() { Color = SKColor.Parse("#0F4C5C") }, rule = new() { Color = SKColor.Parse("#D5DDE0"), StrokeWidth = .6f }, zebra = new() { Color = SKColor.Parse("#F4F7F8") })
        {
            var cells = r.Rows.Select((row, i) => row.Select((v, c) => Cell(v, r.Columns[c].Type)).Prepend((i + 1).ToString()).ToArray()).ToList();
            var titles = r.Columns.Select(c => c.Title).Prepend("ت").ToArray();
            // عرض كل عمود بحسب محتواه، مع حد أدنى يكفي لأطول كلمة في العنوان
            var want = titles.Select((t, i) => Math.Clamp(cells.Take(200).Select(x => small.Width(x[i])).DefaultIfEmpty(0).Max(), Math.Min(head.Width(t), 70), 210) + 12).ToArray();
            var scale = (W - 2 * M) / want.Sum();
            var widths = want.Select(w => w * scale).ToArray();
            var page = 0;
            SKCanvas? cv = null;
            float y = 0;

            void Header()
            {
                var lines = titles.Select((t, i) => head.Wrap(t, widths[i] - 8, 3)).ToArray();
                var h = lines.Max(l => l.Count) * Line + 7;
                cv!.DrawRect(M, y, W - 2 * M, h, brand);
                Row(lines, head, white);
                y += h;
            }
            void Row(List<string>[] lines, Pen pen, SKPaint p)
            {
                var x = W - M;
                for (var i = 0; i < lines.Length; i++)
                {
                    for (var k = 0; k < lines[i].Count; k++) pen.DrawRight(cv!, lines[i][k], x - 4, y + Line * (k + 1), p);
                    x -= widths[i];
                }
            }
            void NewPage()
            {
                if (cv != null) doc.EndPage();
                cv = doc.BeginPage(W, H);
                page++;
                y = M;
                if (page == 1)
                {
                    big.DrawRight(cv, settings.Get("org.name"), W - M, y + 12, ink);
                    mid.DrawRight(cv, r.Title, W - M, y + 32, brand);
                    small.DrawRight(cv, $"الفترة: {r.Period}    الجهة: {unit}", W - M, y + 48, mute);
                    y += 58;
                    foreach (var (k, v) in r.Summary) { small.DrawRight(cv, $"{k}: {Cell(v, "")}", W - M, y + 8, ink); y += Line; }
                    y += 6;
                }
                small.DrawRight(cv, $"صفحة {page}", W - M, H - 14, mute);
                var stamp = "أُعد في " + Cell(DateTime.UtcNow, "");
                small.DrawRight(cv, stamp, M + small.Width(stamp), H - 14, mute);
                Header();
            }

            NewPage();
            for (var n = 0; n < cells.Count; n++)
            {
                var lines = cells[n].Select((t, i) => small.Wrap(t, widths[i] - 8, 4)).ToArray();
                var h = Math.Max(1, lines.Max(l => l.Count)) * Line + 6;
                if (y + h > H - 28) NewPage();
                if (n % 2 == 1) cv!.DrawRect(M, y, W - 2 * M, h, zebra);
                Row(lines, small, ink);
                y += h;
                cv!.DrawLine(M, y, W - M, y, rule);
            }
            if (cells.Count == 0) mid.DrawRight(cv!, "لا توجد بيانات ضمن الفترة المحددة", W - M - 8, y + 24, mute);
            doc.EndPage();
            doc.Close();
        }
        return ms.ToArray();
    }
}
