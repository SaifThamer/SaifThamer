using ClosedXML.Excel;
using HarfBuzzSharp;
using InternalWorkflow.Contracts;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace InternalWorkflow.Infrastructure;

public static class ExcelReport
{
    public static byte[] Render(ReportTable r)
    {
        using var book = new XLWorkbook();
        var ws = book.AddWorksheet("Report");
        ws.RightToLeft = r.RightToLeft;
        ws.Cell(1, 1).Value = r.Title; ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(15);
        ws.Cell(2, 1).Value = r.Subtitle; ws.Cell(2, 1).Style.Font.SetFontColor(XLColor.Gray);
        for (var c = 0; c < r.Columns.Count; c++) ws.Cell(4, c + 1).Value = r.Columns[c];
        for (var i = 0; i < r.Rows.Count; i++)
            for (var c = 0; c < r.Columns.Count; c++)
                // Plain numbers become numbers; everything else stays text, so a title such as "=1+1" is never a formula.
                ws.Cell(i + 5, c + 1).Value = double.TryParse(r.Rows[i][c], System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var n) && r.Rows[i][c].Length < 12 ? n : r.Rows[i][c];
        var table = ws.Range(4, 1, 4 + Math.Max(1, r.Rows.Count), r.Columns.Count).CreateTable();
        table.Theme = XLTableTheme.TableStyleMedium2;
        for (var c = 1; c <= r.Columns.Count; c++)
        {
            var longest = r.Rows.Take(500).Select(x => x[c - 1].Length).Append(r.Columns[c - 1].Length).Max();
            ws.Column(c).Width = Math.Clamp(longest * 1.2 + 3, 10, 60);
        }
        ws.SheetView.FreezeRows(4);
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape; ws.PageSetup.FitToPages(1, 0); ws.PageSetup.SetRowsToRepeatAtTop(4, 4);
        using var ms = new MemoryStream();
        book.SaveAs(ms);
        return ms.ToArray();
    }
}

/// <summary>A4 landscape table with shaped Arabic text. HarfBuzz joins the letters; <see cref="Runs"/> puts mixed text in reading order.</summary>
public static class PdfReport
{
    const float W = 842, H = 595, Margin = 30, Pad = 4, Size = 9;

    static SKTypeface Font(bool bold)
    {
        foreach (var name in new[] { "Segoe UI", "Tahoma", "Arial", "DejaVu Sans" })
        {
            var f = SKFontManager.Default.MatchFamily(name, bold ? SKFontStyle.Bold : SKFontStyle.Normal);
            if (f is not null && f.ContainsGlyph('ع')) return f;
        }
        return SKFontManager.Default.MatchCharacter('ع') ?? SKTypeface.Default;
    }

    static bool IsRtl(char c) => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC';
    static bool IsStrongLtr(char c) => (char.IsLetter(c) && !IsRtl(c)) || char.IsDigit(c);

    /// <summary>Splits one line into directional runs in visual order, left to right. Neutral characters join a left-to-right run only when surrounded by one.</summary>
    public static List<(string Text, bool Rtl)> Runs(string line, bool rtlBase)
    {
        var level = new bool[line.Length]; // true = right-to-left
        for (var i = 0; i < line.Length; i++)
        {
            if (IsRtl(line[i])) { level[i] = true; continue; }
            if (IsStrongLtr(line[i])) { level[i] = false; continue; }
            var end = i;
            while (end < line.Length && !IsRtl(line[end]) && !IsStrongLtr(line[end])) end++;
            var before = i == 0 ? rtlBase : level[i - 1];
            var after = end == line.Length ? rtlBase : IsRtl(line[end]);
            for (; i < end; i++) level[i] = before == after ? before : rtlBase;
            i--;
        }
        var runs = new List<(string, bool)>();
        for (int start = 0, i = 1; i <= line.Length; i++)
            if (i == line.Length || level[i] != level[start]) { runs.Add((line[start..i], level[start])); start = i; }
        if (rtlBase) runs.Reverse();
        return runs;
    }

    sealed class Pen(SKTypeface face, float size) : IDisposable
    {
        public readonly SKFont Font = new(face, size) { Subpixel = true };
        readonly SKShaper _shaper = new(face);
        SKShaper.Result Shape(string text, bool rtl)
        {
            using var buffer = new HarfBuzzSharp.Buffer();
            // Brackets inside right-to-left text are mirrored by HarfBuzz because the direction is explicit.
            buffer.AddUtf16(text);
            buffer.GuessSegmentProperties();
            buffer.Direction = rtl ? Direction.RightToLeft : Direction.LeftToRight;
            return _shaper.Shape(buffer, Font);
        }
        public float Measure(string text, bool rtl) => Runs(text, rtl).Sum(r => Shape(r.Text, r.Rtl).Width);
        public void Draw(SKCanvas canvas, string text, float x, float y, bool rtl, SKPaint paint)
        {
            foreach (var (run, dir) in Runs(text, rtl))
            {
                var s = Shape(run, dir);
                using var builder = new SKTextBlobBuilder();
                var b = builder.AllocatePositionedRun(Font, s.Codepoints.Length);
                b.SetGlyphs(s.Codepoints.Select(c => (ushort)c).ToArray());
                b.SetPositions(s.Points);
                using var blob = builder.Build();
                if (blob is not null) canvas.DrawText(blob, x, y, paint);
                x += s.Width;
            }
        }
        public List<string> Wrap(string text, float width, bool rtl, int maxLines)
        {
            var lines = new List<string>();
            foreach (var part in text.ReplaceLineEndings("\n").Split('\n'))
            {
                var line = "";
                foreach (var word in part.Split(' '))
                {
                    var w = word;
                    while (Measure(w, rtl) > width && w.Length > 1) // a single word wider than the column
                    {
                        if (line != "") { lines.Add(line); line = ""; }
                        var n = w.Length;
                        while (n > 1 && Measure(w[..n], rtl) > width) n--;
                        lines.Add(w[..n]); w = w[n..];
                    }
                    var candidate = line == "" ? w : line + " " + w;
                    if (Measure(candidate, rtl) <= width) line = candidate; else { lines.Add(line); line = w; }
                }
                lines.Add(line);
            }
            if (lines.Count > maxLines) { lines = lines.Take(maxLines).ToList(); lines[^1] += "…"; }
            return lines;
        }
        public void Dispose() { Font.Dispose(); _shaper.Dispose(); }
    }

    public static byte[] Render(ReportTable r, DateTime printedAt)
    {
        using var output = new MemoryStream();
        using var doc = SKDocument.CreatePdf(output, new SKDocumentPdfMetadata { Title = r.Title, Creation = printedAt });
        using SKTypeface regular = Font(false), bold = Font(true);
        using Pen title = new(bold, 16), text = new(regular, Size), head = new(bold, Size);
        using SKPaint ink = new() { Color = new(0x1F, 0x29, 0x37), IsAntialias = true }, muted = new() { Color = new(0x64, 0x74, 0x8B), IsAntialias = true }, white = new() { Color = SKColors.White, IsAntialias = true };
        using SKPaint band = new() { Color = new(0x1E, 0x4E, 0x8C) }, zebra = new() { Color = new(0xF1, 0xF5, 0xF9) }, rule = new() { Color = new(0xCB, 0xD5, 0xE1), StrokeWidth = 0.5f };

        // Column widths follow the content, with limits so one long column cannot starve the others.
        var weights = Enumerable.Range(0, r.Columns.Count).Select(c => Math.Clamp(r.Rows.Take(200).Select(x => text.Measure(x[c].ReplaceLineEndings(" "), r.RightToLeft)).Append(head.Measure(r.Columns[c], r.RightToLeft)).Max(), 40, 260) + 2 * Pad).ToArray();
        var scale = (W - 2 * Margin) / weights.Sum();
        var widths = weights.Select(w => w * scale).ToArray();
        const float lineHeight = Size * 1.55f;
        SKCanvas canvas = null!;
        float y = 0; var page = 0;

        void Cell(Pen pen, string s, float left, float width, float baseline, SKPaint paint) =>
            pen.Draw(canvas, s, r.RightToLeft ? left + width - Pad - pen.Measure(s, true) : left + Pad, baseline, r.RightToLeft, paint);
        float Left(int c) { var before = widths.Take(c).Sum(); return r.RightToLeft ? W - Margin - before - widths[c] : Margin + before; }
        void Row(Pen pen, IReadOnlyList<string> cells, SKPaint paint, SKPaint? fill)
        {
            var wrapped = cells.Select((s, c) => pen.Wrap(s, widths[c] - 2 * Pad, r.RightToLeft, 6)).ToList();
            var height = wrapped.Max(l => l.Count) * lineHeight + 2 * Pad;
            if (y + height > H - Margin - 16) { NewPage(); }
            if (fill is not null) canvas.DrawRect(Margin, y, W - 2 * Margin, height, fill);
            for (var c = 0; c < cells.Count; c++) for (var i = 0; i < wrapped[c].Count; i++) Cell(pen, wrapped[c][i], Left(c), widths[c], y + Pad + Size + i * lineHeight, paint);
            y += height;
            canvas.DrawLine(Margin, y, W - Margin, y, rule);
        }
        void NewPage()
        {
            if (page > 0) doc.EndPage();
            canvas = doc.BeginPage(W, H); page++; y = Margin;
            if (page == 1)
            {
                Cell(title, r.Title, Margin - Pad, W - 2 * Margin + 2 * Pad, y + 14, ink); y += 24;
                foreach (var line in text.Wrap(r.Subtitle, W - 2 * Margin, r.RightToLeft, 2)) { Cell(text, line, Margin - Pad, W - 2 * Margin + 2 * Pad, y + 8, muted); y += 14; }
                y += 8;
            }
            var footer = $"{printedAt:yyyy-MM-dd HH:mm}   |   {page}";
            text.Draw(canvas, footer, (W - text.Measure(footer, false)) / 2, H - Margin + 6, false, muted);
            Row(head, r.Columns, white, band);
        }
        NewPage();
        for (var i = 0; i < r.Rows.Count; i++) Row(text, r.Rows[i], ink, i % 2 == 1 ? zebra : null);
        if (r.Rows.Count == 0) { y += 20; Cell(text, r.RightToLeft ? "لا توجد بيانات في هذه الفترة" : "No data for this period", Margin, W - 2 * Margin, y, muted); }
        doc.EndPage(); doc.Close();
        return output.ToArray();
    }
}
