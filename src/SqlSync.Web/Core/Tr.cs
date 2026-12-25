using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SqlSync.Core;

/// <summary>Dịch thông điệp sang tiếng Anh bằng cùng từ điển với giao diện (wwwroot/en.json). Không có bản dịch thì giữ nguyên.</summary>
public sealed class Tr
{
    static string _root;
    static Tr _en, _cli;
    readonly Dictionary<string, string> _exact;
    readonly List<(Regex Rx, string To)> _pat;

    Tr(string file)
    {
        var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file));
        _exact = d.Where(x => !x.Key.Contains("{0}")).ToDictionary(x => x.Key, x => x.Value);
        _pat = d.Where(x => x.Key.Contains("{0}")).OrderByDescending(x => x.Key.Length)
            .Select(x => (new Regex("^" + Regex.Replace(Regex.Escape(x.Key), @"\\\{\d}", "([\\s\\S]*?)") + "$"), x.Value)).ToList();
    }

    public static void Init(string root) => _root = root;
    /// <summary>Bộ dịch cho ngôn ngữ, null nếu là tiếng Việt.</summary>
    public static Tr For(string lang)
    {
        if (!string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase)) return null;
        var f = Path.Combine(_root, "wwwroot", "en.json");
        return File.Exists(f) ? _en ??= new Tr(f) : null;
    }

    string One(string x)
    {
        if (_exact.TryGetValue(x, out var e)) return e;
        if (x.StartsWith("⚠ ") && One(x[2..]) is var w && w != x[2..]) return "⚠ " + w;
        foreach (var (rx, to) in _pat)
            if (rx.Match(x) is { Success: true } m) return Regex.Replace(to, @"\{(\d)}", k => One(m.Groups[int.Parse(k.Groups[1].Value) + 1].Value));
        return x;
    }
    public string Text(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return s;
        var core = s.Trim(); int at = s.IndexOf(core, StringComparison.Ordinal);
        var key = Regex.Replace(core, @"\s+", " "); var r = One(key);
        return r == key ? s : s[..at] + r + s[(at + core.Length)..];
    }
    /// <summary>Dịch chữ giữa các thẻ. Tên đối tượng và DDL nằm trong &lt;code&gt; / khối diff nên không khớp từ điển.</summary>
    public string Html(string html) => Regex.Replace(html.Replace("<html lang=vi>", "<html lang=en>"), @">([^<>]*[^\s<>][^<>]*)<", m =>
    {
        var t = WebUtility.HtmlDecode(m.Groups[1].Value); var r = Parts(t);
        return r == t ? m.Value : ">" + WebUtility.HtmlEncode(r) + "<";
    });
    /// <summary>Báo cáo ghép nhiều thông điệp bằng " · ".</summary>
    string Parts(string s) => string.Join(" · ", s.Split(" · ").Select(Text));
    public byte[] Xlsx(byte[] file)
    {
        using var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(file));
        foreach (var ws in wb.Worksheets.ToList())
        {
            ws.Name = Text(ws.Name);
            foreach (var c in ws.CellsUsed().Where(c => c.DataType == ClosedXML.Excel.XLDataType.Text).ToList())
            {
                var v = c.GetString(); var r = string.Join("\n", v.Split('\n').Select(Parts)); if (r != v) c.Value = r;
            }
        }
        using var ms = new MemoryStream(); wb.SaveAs(ms); return ms.ToArray();
    }

    // --- dòng lệnh
    public static void UseCli(string lang) => _cli = For(lang);
    public static Tr Current => _cli;
    public static string T(string s) => _cli?.Text(s) ?? s;
    public static string Block(string s) => _cli != null && _cli._exact.TryGetValue("__cli_help__", out var h) ? h : s;
}
