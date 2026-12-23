using System.Net;
using System.Text;
using ClosedXML.Excel;

namespace SqlSync.Core;

/// <summary>Báo cáo so sánh dạng HTML (tự chứa) và Excel.</summary>
public static class Reports
{
    static string H(string s) => WebUtility.HtmlEncode(s ?? "");
    static readonly Dictionary<string, string> StatusVi = new()
    {
        [DiffStatus.Identical] = "Giống nhau", [DiffStatus.Different] = "Khác nhau",
        [DiffStatus.OnlyInSource] = "Chỉ có ở Source", [DiffStatus.OnlyInTarget] = "Chỉ có ở Target"
    };

    // ------------------------------------------------------------------ line diff (LCS)
    public static List<(string T, string S, char K)> LineDiff(string target, string source)
    {
        var A = (target ?? "").Split('\n'); var B = (source ?? "").Split('\n');
        if (string.IsNullOrEmpty(target)) A = Array.Empty<string>();
        if (string.IsNullOrEmpty(source)) B = Array.Empty<string>();
        int n = A.Length, m = B.Length;
        var rows = new List<(string, string, char)>();
        if ((long)n * m > 4_000_000)
        {
            for (int x = 0; x < Math.Max(n, m); x++) { var a = x < n ? A[x] : null; var b = x < m ? B[x] : null; rows.Add((a, b, a == b ? '=' : '~')); }
            return rows;
        }
        var dp = new int[n + 1, m + 1];
        for (int x = n - 1; x >= 0; x--) for (int y = m - 1; y >= 0; y--)
            dp[x, y] = A[x] == B[y] ? dp[x + 1, y + 1] + 1 : Math.Max(dp[x + 1, y], dp[x, y + 1]);
        int i = 0, j = 0; var dels = new List<string>(); var adds = new List<string>();
        void Flush()
        {
            for (int k = 0; k < Math.Max(dels.Count, adds.Count); k++)
            {
                var a = k < dels.Count ? dels[k] : null; var b = k < adds.Count ? adds[k] : null;
                rows.Add((a, b, a != null && b != null ? '~' : a != null ? '-' : '+'));
            }
            dels.Clear(); adds.Clear();
        }
        while (i < n || j < m)
        {
            if (i < n && j < m && A[i] == B[j]) { Flush(); rows.Add((A[i], B[j], '=')); i++; j++; }
            else if (j < m && (i >= n || dp[i, j + 1] >= dp[i + 1, j])) { adds.Add(B[j]); j++; }
            else { dels.Add(A[i]); i++; }
        }
        Flush();
        return rows;
    }

    const string Css = @"
body{font:14px/1.45 system-ui,Segoe UI,Roboto,sans-serif;margin:0;background:#f4f6fa;color:#1c2333}
header{background:#1e293b;color:#fff;padding:18px 28px}header h1{margin:0;font-size:20px}header p{margin:4px 0 0;color:#cbd5e1}
main{padding:20px 28px;max-width:1500px;margin:auto}
.cards{display:flex;gap:10px;flex-wrap:wrap;margin-bottom:16px}.card{background:#fff;border:1px solid #e3e7ef;border-radius:10px;padding:10px 16px;min-width:130px}
.card b{font-size:22px;display:block}.card span{color:#6b7385;font-size:12px}
table{border-collapse:collapse;width:100%;background:#fff;border:1px solid #e3e7ef;border-radius:10px;overflow:hidden}
th,td{padding:7px 10px;border-bottom:1px solid #eef1f6;text-align:left;vertical-align:top;font-size:13px}th{background:#f8fafc;color:#6b7385;font-size:12px}
.b{display:inline-block;padding:1px 8px;border-radius:99px;font-size:11.5px;font-weight:600;white-space:nowrap}
.Identical{background:#eef1f6;color:#64748b}.Different{background:#fef3c7;color:#b45309}.OnlyInSource{background:#dcfce7;color:#15803d}.OnlyInTarget{background:#fee2e2;color:#b91c1c}
details{margin:2px 0}summary{cursor:pointer;color:#2563eb}
ul{margin:4px 0;padding-left:18px;font-family:Consolas,monospace;font-size:12px}
.diff{display:grid;grid-template-columns:repeat(2,minmax(300px,1fr));align-content:start;border:1px solid #e3e7ef;border-radius:6px;overflow:auto;max-height:520px;font:12px Consolas,monospace;margin-top:6px}
.diff div.l{white-space:pre-wrap;overflow-wrap:anywhere;min-height:16px;padding:0 6px}.diff .h{font:600 12px system-ui;background:#f8fafc;padding:4px 6px;position:sticky;top:0}
.p{background:#dcfce7}.m{background:#fee2e2}.c{background:#fef3c7}.e{background:repeating-linear-gradient(45deg,#fff 0 4px,#eef1f6 4px 8px)}
.warn{color:#b45309}.num{text-align:right;font-variant-numeric:tabular-nums}
h2{font-size:16px;margin:22px 0 8px}";

    public static string SchemaHtml(SchemaCompareResult r, bool includeIdentical)
    {
        var sb = new StringBuilder();
        var items = r.Items.Where(i => includeIdentical || i.Status != DiffStatus.Identical).ToList();
        int C(string s) => r.Items.Count(i => i.Status == s);
        sb.Append($"<!doctype html><html lang=vi><head><meta charset=utf-8><title>SqlSync – Báo cáo so sánh cấu trúc</title><style>{Css}</style></head><body>");
        sb.Append($"<header><h1>Báo cáo so sánh cấu trúc database</h1><p>Source: <b>{H(r.Source.Label)}</b> &nbsp;→&nbsp; Target: <b>{H(r.Target.Label)}</b> &nbsp;·&nbsp; {DateTime.Now:yyyy-MM-dd HH:mm}</p></header><main>");
        sb.Append("<div class=cards>");
        sb.Append($"<div class=card><b>{r.Items.Count}</b><span>Tổng đối tượng</span></div>");
        foreach (var s in new[] { DiffStatus.Identical, DiffStatus.Different, DiffStatus.OnlyInSource, DiffStatus.OnlyInTarget })
            sb.Append($"<div class=card><b>{C(s)}</b><span>{StatusVi[s]}</span></div>");
        sb.Append("</div>");
        sb.Append("<table><thead><tr><th>Loại</th><th>Đối tượng</th><th>Trạng thái</th><th>Chi tiết thay đổi</th></tr></thead><tbody>");
        foreach (var i in items.OrderBy(i => i.Status == DiffStatus.Identical).ThenBy(i => i.Type).ThenBy(i => i.Schema + "." + i.Name))
        {
            sb.Append($"<tr><td>{H(i.Type)}</td><td><code>{H(i.Type == "Schema" ? i.Name : i.Schema + "." + i.Name)}</code></td><td><span class='b {i.Status}'>{StatusVi[i.Status]}</span></td><td>");
            if (i.Warnings.Count > 0) sb.Append(string.Concat(i.Warnings.Select(w => $"<div class=warn>⚠ {H(w)}</div>")));
            if (i.Details.Count > 0) sb.Append("<ul>" + string.Concat(i.Details.Select(d => $"<li>{H(d)}</li>")) + "</ul>");
            if (i.Status != DiffStatus.Identical)
            {
                sb.Append("<details><summary>Xem DDL Source / Target</summary><div class=diff><div class=h>SOURCE</div><div class=h>TARGET</div>");
                var rows = LineDiff(i.TargetDdl, i.SourceDdl);
                foreach (var (t, s, k) in rows)
                {
                    sb.Append($"<div class='l {(k == '=' ? "" : s == null ? "e" : k == '~' ? "c" : "p")}'>{H(s)}</div>");
                    sb.Append($"<div class='l {(k == '=' ? "" : t == null ? "e" : k == '~' ? "c" : "m")}'>{H(t)}</div>");
                }
                sb.Append("</div></details>");
            }
            sb.Append("</td></tr>");
        }
        sb.Append("</tbody></table></main></body></html>");
        return sb.ToString();
    }

    public static byte[] SchemaXlsx(SchemaCompareResult r)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Tổng quan");
        ws.Cell(1, 1).Value = "Báo cáo so sánh cấu trúc"; ws.Cell(1, 1).Style.Font.Bold = true; ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = "Source"; ws.Cell(2, 2).Value = r.Source.Label;
        ws.Cell(3, 1).Value = "Target"; ws.Cell(3, 2).Value = r.Target.Label;
        ws.Cell(4, 1).Value = "Thời gian"; ws.Cell(4, 2).Value = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        int row = 6;
        ws.Cell(row, 1).Value = "Trạng thái"; ws.Cell(row, 2).Value = "Số đối tượng"; ws.Range(row, 1, row, 2).Style.Font.Bold = true;
        foreach (var s in StatusVi) { row++; ws.Cell(row, 1).Value = s.Value; ws.Cell(row, 2).Value = r.Items.Count(i => i.Status == s.Key); }
        ws.Columns().AdjustToContents();

        var d = wb.AddWorksheet("Đối tượng");
        string[] head = { "Loại", "Schema", "Tên", "Trạng thái", "Hành động", "Chi tiết", "Cảnh báo", "Dòng Source", "Dòng Target" };
        for (int c = 0; c < head.Length; c++) d.Cell(1, c + 1).Value = head[c];
        row = 1;
        foreach (var i in r.Items.OrderBy(i => i.Status == DiffStatus.Identical).ThenBy(i => i.Type).ThenBy(i => i.Schema + "." + i.Name))
        {
            row++;
            d.Cell(row, 1).Value = i.Type; d.Cell(row, 2).Value = i.Schema; d.Cell(row, 3).Value = i.Name;
            d.Cell(row, 4).Value = StatusVi[i.Status]; d.Cell(row, 5).Value = SchemaReview.ActionOf(i.Status);
            d.Cell(row, 6).Value = string.Join("\n", i.Details); d.Cell(row, 7).Value = string.Join("\n", i.Warnings);
            if (i.SourceRows.HasValue) d.Cell(row, 8).Value = i.SourceRows.Value;
            if (i.TargetRows.HasValue) d.Cell(row, 9).Value = i.TargetRows.Value;
            var color = i.Status switch { DiffStatus.Different => XLColor.FromHtml("#FEF3C7"), DiffStatus.OnlyInSource => XLColor.FromHtml("#DCFCE7"), DiffStatus.OnlyInTarget => XLColor.FromHtml("#FEE2E2"), _ => XLColor.NoColor };
            d.Cell(row, 4).Style.Fill.BackgroundColor = color;
        }
        var tbl = d.Range(1, 1, Math.Max(row, 2), head.Length).CreateTable("Objects");
        tbl.Theme = XLTableTheme.TableStyleLight9;
        d.Columns(1, 5).AdjustToContents(); d.Column(6).Width = 80; d.Column(7).Width = 50;
        d.Columns(6, 7).Style.Alignment.WrapText = true;
        d.SheetView.FreezeRows(1);
        using var ms = new MemoryStream(); wb.SaveAs(ms); return ms.ToArray();
    }

    public static byte[] DataXlsx(DataCompareResult r)
    {
        using var wb = new XLWorkbook();
        var d = wb.AddWorksheet("Dữ liệu");
        d.Cell(1, 1).Value = $"Source: {r.SourceModel?.Label}   →   Target: {r.TargetModel?.Label}   ({DateTime.Now:yyyy-MM-dd HH:mm})";
        d.Cell(1, 1).Style.Font.Bold = true;
        string[] head = { "Bảng", "Khóa", "Trạng thái", "Dòng Source", "Dòng Target", "Giống", "Khác (UPDATE)", "Chỉ Source (INSERT)", "Chỉ Target (DELETE)", "Ghi chú" };
        for (int c = 0; c < head.Length; c++) d.Cell(3, c + 1).Value = head[c];
        int row = 3;
        foreach (var t in r.Tables)
        {
            row++;
            d.Cell(row, 1).Value = t.Key; d.Cell(row, 2).Value = string.Join(", ", t.KeyColumns); d.Cell(row, 3).Value = t.Status;
            d.Cell(row, 4).Value = t.SourceRows; d.Cell(row, 5).Value = t.TargetRows; d.Cell(row, 6).Value = t.Identical;
            d.Cell(row, 7).Value = t.Different; d.Cell(row, 8).Value = t.OnlyInSource; d.Cell(row, 9).Value = t.OnlyInTarget;
            d.Cell(row, 10).Value = string.Join("\n", new[] { t.Message }.Concat(t.Warnings).Where(x => !string.IsNullOrEmpty(x)));
        }
        var tbl = d.Range(3, 1, Math.Max(row, 4), head.Length).CreateTable("DataCompare");
        tbl.Theme = XLTableTheme.TableStyleLight9;
        d.Columns(1, 9).AdjustToContents(); d.Column(10).Width = 70; d.Column(10).Style.Alignment.WrapText = true;
        d.Range(4, 4, Math.Max(row, 4), 9).Style.NumberFormat.Format = "#,##0";
        using var ms = new MemoryStream(); wb.SaveAs(ms); return ms.ToArray();
    }

    public static string DataHtml(DataCompareResult r)
    {
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html lang=vi><head><meta charset=utf-8><title>SqlSync – Báo cáo so sánh dữ liệu</title><style>{Css}</style></head><body>");
        sb.Append($"<header><h1>Báo cáo so sánh dữ liệu</h1><p>Source: <b>{H(r.SourceModel?.Label)}</b> → Target: <b>{H(r.TargetModel?.Label)}</b> · {DateTime.Now:yyyy-MM-dd HH:mm}</p></header><main>");
        sb.Append($"<div class=cards><div class=card><b>{r.Tables.Count}</b><span>Bảng</span></div><div class=card><b>{r.Tables.Count(t => t.Status == "Identical")}</b><span>Giống nhau</span></div><div class=card><b>{r.Tables.Count(t => t.Status == "Different")}</b><span>Khác nhau</span></div>");
        sb.Append($"<div class=card><b>{r.Tables.Sum(t => t.Different):N0}</b><span>Dòng khác</span></div><div class=card><b>{r.Tables.Sum(t => t.OnlyInSource):N0}</b><span>Chỉ ở Source</span></div><div class=card><b>{r.Tables.Sum(t => t.OnlyInTarget):N0}</b><span>Chỉ ở Target</span></div></div>");
        sb.Append("<table><thead><tr><th>Bảng</th><th>Khóa</th><th>Trạng thái</th><th class=num>Source</th><th class=num>Target</th><th class=num>Giống</th><th class=num>Khác</th><th class=num>Chỉ Source</th><th class=num>Chỉ Target</th><th>Ghi chú</th></tr></thead><tbody>");
        foreach (var t in r.Tables)
            sb.Append($"<tr><td><code>{H(t.Key)}</code></td><td>{H(string.Join(", ", t.KeyColumns))}</td><td><span class='b {(t.Status == "Identical" ? "Identical" : t.Status == "Different" ? "Different" : "OnlyInTarget")}'>{H(t.Status)}</span></td>" +
                      $"<td class=num>{t.SourceRows:N0}</td><td class=num>{t.TargetRows:N0}</td><td class=num>{t.Identical:N0}</td><td class=num>{t.Different:N0}</td><td class=num>{t.OnlyInSource:N0}</td><td class=num>{t.OnlyInTarget:N0}</td>" +
                      $"<td>{H(string.Join(" · ", new[] { t.Message }.Concat(t.Warnings).Where(x => !string.IsNullOrEmpty(x))))}</td></tr>");
        sb.Append("</tbody></table></main></body></html>");
        return sb.ToString();
    }
}
