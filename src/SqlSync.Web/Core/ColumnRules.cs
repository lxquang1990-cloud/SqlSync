using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SqlSync.Core;

/// <summary>
/// Quy tắc theo cột, mỗi dòng "mẫu = hành động". Mẫu: bảng.cột hoặc schema.bảng.cột, có wildcard * ?. Quy tắc khớp đầu tiên được dùng.
/// Hành động: ignore | null | hash | email | phone | fixed:giá trị
/// </summary>
internal class ColumnRule
{
    public string Table, Column, Action, Fixed;

    static Regex Rx(string p) => new("^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);

    public static ColumnRule Parse(string line)
    {
        var i = (line ?? "").IndexOf('=');
        if (i <= 0) throw new Exception($"Quy tắc cột không hợp lệ: \"{line}\". Viết dạng: dbo.Customers.Email = email");
        var pat = line[..i].Trim().Replace("[", "").Replace("]", ""); var act = line[(i + 1)..].Trim();
        var dot = pat.LastIndexOf('.');
        var r = new ColumnRule { Table = dot < 0 ? "*" : pat[..dot], Column = dot < 0 ? pat : pat[(dot + 1)..] };
        if (act.StartsWith("fixed:", StringComparison.OrdinalIgnoreCase)) { r.Action = "fixed"; r.Fixed = act[6..].Trim(); }
        else r.Action = act.ToLowerInvariant();
        if (r.Action is not ("ignore" or "null" or "hash" or "email" or "phone" or "fixed"))
            throw new Exception($"Quy tắc cột: không có hành động \"{act}\". Dùng ignore, null, hash, email, phone hoặc fixed:giá trị");
        return r;
    }
    public static List<ColumnRule> ParseAll(IEnumerable<string> lines) =>
        (lines ?? Array.Empty<string>()).Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#')).Select(Parse).ToList();

    public bool Match(TableDef t, string col) => Rx(Column).IsMatch(col) && (Table.Contains('.') ? Rx(Table).IsMatch(t.Key) : Rx(Table).IsMatch(t.Name));

    static int Chars(ColumnDef c) => c.MaxLength == -1 || c.TypeName is "text" or "ntext" ? int.MaxValue : c.TypeName is "nvarchar" or "nchar" ? c.MaxLength / 2 : c.MaxLength;

    /// <summary>Tạo hàm che giá trị của Source. error != null: quy tắc không dùng được với cột này.</summary>
    public Func<object, object> Build(ColumnDef s, ColumnDef t, out string error)
    {
        error = null;
        int len = Math.Min(Chars(s), Chars(t));
        string Pad(string x) => t.TypeName is "char" or "nchar" ? x.PadRight(Chars(t)) : x;
        int need = Action switch { "email" => 25, "phone" => 10, "hash" => 8, _ => 0 };
        if (Action == "null") { if (!t.Nullable) error = "cột không cho phép NULL"; return _ => null; }
        if (need > 0 && !(s.IsString && t.IsString)) { error = "chỉ dùng được cho cột chuỗi"; return null; }
        if (len < need) { error = $"cột quá ngắn, cần ít nhất {need} ký tự"; return null; }
        switch (Action)
        {
            case "email": return v => v == null ? null : Pad("u" + Mask.Hex(v)[..12] + "@example.com");
            case "phone": return v => v == null ? null : Pad("0" + Mask.Digits(v, 9));
            case "hash": return v => v == null ? null : Pad(Mask.Hex(v)[..Math.Min(len, 16)]);
            case "fixed":
                if (s.IsString && t.IsString) { if (Fixed.Length > len) error = $"giá trị dài hơn {len} ký tự"; return v => v == null ? null : Pad(Fixed); }
                return v =>
                {
                    if (v == null) return null;
                    try
                    {
                        return v switch
                        {
                            Guid => Guid.Parse(Fixed),
                            bool => Fixed is "1" || Fixed.Equals("true", StringComparison.OrdinalIgnoreCase),
                            DateTimeOffset => DateTimeOffset.Parse(Fixed, CultureInfo.InvariantCulture),
                            TimeSpan => TimeSpan.Parse(Fixed, CultureInfo.InvariantCulture),
                            byte[] => throw new FormatException(),
                            _ => Convert.ChangeType(Fixed, v.GetType(), CultureInfo.InvariantCulture)
                        };
                    }
                    catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { throw new Exception($"Quy tắc cột {s.Name}: không đổi được \"{Fixed}\" sang kiểu {Ddl.TypeOf(s)}"); }
                };
        }
        return null;
    }
}

/// <summary>
/// Che dữ liệu một chiều, ổn định: cùng giá trị luôn ra cùng kết quả (nên lần so sánh sau vẫn khớp và giá trị trùng vẫn trùng nhau).
/// Dùng HMAC với khóa riêng của máy để không dò ngược được bằng cách băm thử danh sách email / số điện thoại.
/// </summary>
internal static class Mask
{
    static byte[] _key;
    static byte[] Key => _key ??= LoadKey();
    static byte[] LoadKey()
    {
        var env = Environment.GetEnvironmentVariable("SQLSYNC_MASK_KEY");   // dùng chung khóa giữa nhiều máy / CI
        if (!string.IsNullOrEmpty(env)) return SHA256.HashData(Encoding.UTF8.GetBytes(env));
        var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SqlSync", "mask.key");
        if (File.Exists(f)) return File.ReadAllBytes(f);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        var k = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(f, k);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return k;
    }
    static byte[] H(object v) => HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes(((string)v).TrimEnd(' ')));
    public static string Hex(object v) => Convert.ToHexString(H(v)).ToLowerInvariant();
    public static string Digits(object v, int n) => (BitConverter.ToUInt64(H(v)) % (ulong)Math.Pow(10, n)).ToString().PadLeft(n, '0');
}
