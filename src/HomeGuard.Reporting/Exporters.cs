using System.Reflection;
using System.Text;
using HomeGuard.Core;
using PdfSharp.Drawing;
using PdfSharp.Drawing.Layout;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace HomeGuard.Reporting;

public static class CsvExporter
{
    /// <summary>Türkçe Excel'in doğrudan açabilmesi için UTF-8 BOM ve noktalı virgül kullanılır.</summary>
    public static void Save(Report r, string file)
    {
        var sb = new StringBuilder(); void Row(IEnumerable<string> cells) => sb.AppendLine(string.Join(";", cells.Select(Escape)));
        Row([$"HomeGuard - {r.Title}"]); Row([L.T("Dönem"), $"{r.From.ToLocalTime():dd.MM.yyyy HH:mm} - {r.To.ToLocalTime():dd.MM.yyyy HH:mm}"]); foreach (var s in r.Stats) Row([s.Label, s.Value, s.Note ?? ""]);
        foreach (var t in r.Tables) { sb.AppendLine(); Row([t.Title]); Row(t.Columns); foreach (var row in t.Rows) Row(row); }
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
    }
    /// <summary>Ağdaki bir cihaz adını "=cmd…" yapmış olabilir; formül gibi başlayan hücreler metne çevrilir.</summary>
    public static string Escape(string s) { if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' && !double.TryParse(s, out _)) s = "'" + s; return s.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s; }
}

public sealed class EmbeddedFonts : IFontResolver
{
    public byte[]? GetFont(string face) { using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"HomeGuard.Reporting.Fonts.{face}.ttf")!; using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }
    public FontResolverInfo? ResolveTypeface(string family, bool bold, bool italic) => new(bold ? "Figtree_600SemiBold" : "Figtree_400Regular");
    public static void Install() { if (GlobalFontSettings.FontResolver is null) GlobalFontSettings.FontResolver = new EmbeddedFonts(); }
}

/// <summary>A4 yatay olmayan, sade bir rapor sayfası düzeni; grafikler vektör olarak çizilir.</summary>
public sealed class PdfExporter
{
    private const double Left = 44, Right = 44, Top = 48, Bottom = 46;
    private static readonly XColor Ink = XColor.FromArgb(24, 27, 42), Muted = XColor.FromArgb(98, 104, 126), Line = XColor.FromArgb(221, 224, 235), Soft = XColor.FromArgb(244, 245, 250), Accent = XColor.FromArgb(74, 91, 212);
    private static readonly XColor[] Palette = [Accent, XColor.FromArgb(214, 122, 20), XColor.FromArgb(20, 140, 100), XColor.FromArgb(176, 62, 110)];
    private static XFont F(double size, bool bold = false) => new("Figtree", size, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular);
    private readonly PdfDocument _doc = new(); private PdfPage _page = null!; private XGraphics _g = null!; private double _y; private readonly Report _r;
    private double Width => _page.Width.Point - Left - Right; private double Limit => _page.Height.Point - Bottom;
    private PdfExporter(Report r) => _r = r;
    public static void Save(Report r, string file) { EmbeddedFonts.Install(); new PdfExporter(r).Render(file); }

    private void Render(string file)
    {
        _doc.Info.Title = $"{_r.Title} – HomeGuard"; _doc.Info.Author = "HomeGuard"; _doc.Info.Creator = $"HomeGuard {AppInfo.Version}"; NewPage();
        _g.DrawRectangle(new XSolidBrush(Accent), Left, _y, 34, 4); _y += 16; Text(_r.Title, F(22, true), Ink, 30);
        Text($"{(_r.HomeName is null ? "" : _r.HomeName + "  ·  ")}{_r.From.ToLocalTime().ToString("d MMMM yyyy HH:mm", L.Culture)} – {_r.To.ToLocalTime().ToString("d MMMM yyyy HH:mm", L.Culture)}", F(9.5), Muted, 20); Paragraph(_r.Summary, F(10.5), Ink); _y += 12; Stats();
        foreach (var c in _r.Charts) Chart(c); foreach (var t in _r.Tables) Table(t); _g.Dispose(); Footers(); _doc.Save(file);
    }
    private void NewPage() { _g?.Dispose(); _page = _doc.AddPage(); _page.Size = PdfSharp.PageSize.A4; _g = XGraphics.FromPdfPage(_page); _y = Top; }
    private void Need(double h) { if (_y + h > Limit) NewPage(); }
    private void Text(string s, XFont f, XColor c, double advance) { _g.DrawString(Fit(s, f, Width), f, new XSolidBrush(c), new XPoint(Left, _y + f.Size)); _y += advance; }
    private void Paragraph(string s, XFont f, XColor c) { foreach (var l in Wrap(s, f, Width)) { Need(f.Size * 1.5); _g.DrawString(l, f, new XSolidBrush(c), new XPoint(Left, _y + f.Size)); _y += f.Size * 1.45; } }
    private string Fit(string s, XFont f, double w) { if (_g.MeasureString(s, f).Width <= w) return s; while (s.Length > 1 && _g.MeasureString(s + "…", f).Width > w) s = s[..^1]; return s.TrimEnd() + "…"; }
    private List<string> Wrap(string text, XFont f, double w, int max = 99)
    {
        var lines = new List<string>(); foreach (var para in text.Split('\n')) { var line = ""; foreach (var raw in para.Split(' ')) { var word = raw; while (_g.MeasureString(word, f).Width > w && word.Length > 1) { var n = word.Length; while (n > 1 && _g.MeasureString(word[..n], f).Width > w) n--; if (line.Length > 0) { lines.Add(line); line = ""; } lines.Add(word[..n]); word = word[n..]; } var t = line.Length == 0 ? word : $"{line} {word}"; if (_g.MeasureString(t, f).Width <= w) line = t; else { lines.Add(line); line = word; } } lines.Add(line); }
        if (lines.Count > max) { lines = lines[..max]; lines[^1] = Fit(lines[^1] + " …", f, w); } return lines;
    }
    private void Stats()
    {
        if (_r.Stats.Count == 0) return; double gap = 10, w = (Width - gap * (_r.Stats.Count - 1)) / _r.Stats.Count, h = 62; Need(h + 18); var x = Left;
        foreach (var s in _r.Stats) { _g.DrawRoundedRectangle(null, new XSolidBrush(Soft), x, _y, w, h, 10, 10); _g.DrawString(Fit(s.Label, F(8.5), w - 20), F(8.5), new XSolidBrush(Muted), new XPoint(x + 11, _y + 17)); _g.DrawString(Fit(s.Value, F(16, true), w - 20), F(16, true), new XSolidBrush(Ink), new XPoint(x + 11, _y + 37)); if (s.Note is not null) _g.DrawString(Fit(s.Note, F(7.5), w - 20), F(7.5), new XSolidBrush(Muted), new XPoint(x + 11, _y + 51)); x += w + gap; }
        _y += h + 20;
    }
    private void Heading(string s, double keep) { Need(24 + keep); Text(s, F(12.5, true), Ink, 21); }

    private void Chart(ReportChart c)
    {
        const double h = 150; Heading(c.Title + (c.Unit.Length > 0 ? $" ({c.Unit})" : ""), h + 40); var values = c.Series.SelectMany(s => s.Points).Where(p => p.Value is not null).Select(p => p.Value!.Value).ToList(); if (values.Count == 0) { Text(L.T("Bu dönem için ölçüm yok."), F(9.5), Muted, 24); return; }
        if (c.Series.Count > 1) { var lx = Left; for (var i = 0; i < c.Series.Count; i++) { _g.DrawRectangle(new XSolidBrush(Palette[i % 4]), lx, _y + 3, 8, 3); var name = Fit(c.Series[i].Name, F(8), 150); _g.DrawString(name, F(8), new XSolidBrush(Muted), new XPoint(lx + 12, _y + 8)); lx += _g.MeasureString(name, F(8)).Width + 28; } _y += 16; }
        var max = Nice(values.Max()); double px = Left + 34, pw = Width - 34, py = _y; var from = _r.From; var span = Math.Max(1, (_r.To - _r.From).TotalSeconds); double X(DateTime t) => px + Math.Clamp((t - from).TotalSeconds / span, 0, 1) * pw; double Y(double v) => py + h - v / max * h;
        for (var i = 0; i <= 4; i++) { var v = max * i / 4; _g.DrawLine(new XPen(Line, .6), px, Y(v), px + pw, Y(v)); var t = v.ToString("0.#", L.Culture); _g.DrawString(t, F(7.5), new XSolidBrush(Muted), new XPoint(px - 6 - _g.MeasureString(t, F(7.5)).Width, Y(v) + 2.5)); }
        for (var i = 0; i <= 4; i++) { var at = from + (_r.To - from) * (i / 4.0); var t = at.ToLocalTime().ToString((_r.To - from).TotalDays > 2 ? "d MMM" : "HH:mm", L.Culture); var w = _g.MeasureString(t, F(7.5)).Width; _g.DrawString(t, F(7.5), new XSolidBrush(Muted), new XPoint(Math.Clamp(X(at) - w / 2, px, px + pw - w), py + h + 12)); }
        for (var i = 0; i < c.Series.Count; i++)
        {
            var points = c.Series[i].Points; var color = Palette[i % 4];
            if (c.Bars) { var bw = Math.Max(1.5, pw / Math.Max(1, points.Count) * .6); for (var k = 0; k < points.Count; k++) if (points[k].Value is > 0 and { } v) _g.DrawRectangle(new XSolidBrush(color), px + (k + .5) * pw / points.Count - bw / 2, Y(v), bw, py + h - Y(v)); continue; }
            XPoint? last = null; foreach (var (at, v) in points) { if (v is null) { last = null; continue; } var p = new XPoint(X(at), Y(v.Value)); if (last is { } q) _g.DrawLine(new XPen(color, 1.3) { LineCap = XLineCap.Round }, q, p); else _g.DrawEllipse(new XSolidBrush(color), p.X - .9, p.Y - .9, 1.8, 1.8); last = p; }
        }
        _y += h + 32;
    }
    private static double Nice(double v) { if (v <= 0) return 1; var p = Math.Pow(10, Math.Floor(Math.Log10(v))); foreach (var m in new[] { 1, 2, 4, 5, 8, 10.0 }) if (v <= m * p) return m * p; return v; }

    private void Table(ReportTable t)
    {
        Heading($"{t.Title} ({t.Rows.Count})", 50); if (t.Rows.Count == 0) { Text(L.T("Kayıt yok."), F(9.5), Muted, 24); return; }
        var weights = t.Widths ?? [.. t.Columns.Select(_ => 1.0)]; var sum = weights.Sum(); var w = weights.Select(x => x / sum * Width).ToArray(); XFont body = F(7.8), head = F(7.8, true);
        void Head() { _g.DrawRectangle(new XSolidBrush(Soft), Left, _y, Width, 18); var x = Left; for (var i = 0; i < w.Length; i++) { _g.DrawString(Fit(t.Columns[i], head, w[i] - 8), head, new XSolidBrush(Ink), new XPoint(x + 5, _y + 12)); x += w[i]; } _y += 18; }
        Head();
        foreach (var row in t.Rows)
        {
            var cells = row.Select((c, i) => Wrap(c, body, w[i] - 9, 4)).ToList(); var h = cells.Max(c => c.Count) * 10.5 + 7; if (_y + h > Limit) { NewPage(); Head(); }
            var x = Left; for (var i = 0; i < cells.Count; i++) { for (var k = 0; k < cells[i].Count; k++) _g.DrawString(cells[i][k], body, new XSolidBrush(Ink), new XPoint(x + 5, _y + 11.5 + k * 10.5)); x += w[i]; } _y += h; _g.DrawLine(new XPen(Line, .5), Left, _y, Left + Width, _y);
        }
        _y += 20;
    }
    private void Footers() { for (var i = 0; i < _doc.PageCount; i++) { using var g = XGraphics.FromPdfPage(_doc.Pages[i]); var y = _doc.Pages[i].Height.Point - 24; g.DrawString($"HomeGuard {AppInfo.Version}  ·  {_r.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", L.Culture)}", F(7.5), new XSolidBrush(Muted), new XPoint(Left, y)); var p = $"{i + 1} / {_doc.PageCount}"; g.DrawString(p, F(7.5), new XSolidBrush(Muted), new XPoint(_doc.Pages[i].Width.Point - Right - g.MeasureString(p, F(7.5)).Width, y)); } }
}

/// <summary>Rapor dosyasını üretir ve rapor geçmişine yazar.</summary>
public sealed class ReportService(ReportBuilder builder, IReportStore store, string folder)
{
    public string Folder => folder; public IReadOnlyList<ReportRecord> History => store.Reports();
    public Report Build(ReportKind kind, long homeId, DateTime from, DateTime to) => builder.Build(kind, homeId, from, to);
    public ReportRecord Export(Report r, string format, string? target = null)
    {
        Directory.CreateDirectory(folder); target ??= Path.Combine(folder, $"{Slug(r.Title)}-{DateTime.Now:yyyy-MM-dd-HHmmss}.{format}");
        if (format == "pdf") PdfExporter.Save(r, target); else CsvExporter.Save(r, target);
        var record = new ReportRecord { CreatedAt = DateTime.UtcNow, Kind = r.Kind.ToString(), Title = r.Title, From = r.From, To = r.To, FilePath = target, Format = format }; store.Save(record); return record;
    }
    private static string Slug(string s) { foreach (var (a, b) in new[] { ('ı', 'i'), ('ğ', 'g'), ('ü', 'u'), ('ş', 's'), ('ö', 'o'), ('ç', 'c'), ('İ', 'I'), ('Ğ', 'G'), ('Ü', 'U'), ('Ş', 'S'), ('Ö', 'O'), ('Ç', 'C') }) s = s.Replace(a, b); return s.Replace(' ', '-'); }
}
