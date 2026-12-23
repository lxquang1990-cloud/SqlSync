using System.Data.SqlTypes;
using System.Globalization;
using System.Text;

namespace SqlSync.Core;

/// <summary>So sánh giá trị & sinh literal T-SQL.</summary>
public static class SqlValue
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>So sánh khóa theo thứ tự giống ORDER BY ... COLLATE *_BIN2 của SQL Server.</summary>
    public static int CompareKey(object a, object b)
    {
        if (a == null) return b == null ? 0 : -1;
        if (b == null) return 1;
        switch (a)
        {
            case string sa when b is string sb:
                return CompareCodePoints(sa.TrimEnd(' '), sb.TrimEnd(' '));
            case Guid ga when b is Guid gb:
                return new SqlGuid(ga).CompareTo(new SqlGuid(gb));
            case byte[] ba when b is byte[] bb:
                return CompareBytes(ba, bb);
            case DateTimeOffset da when b is DateTimeOffset db:
                return da.UtcDateTime.CompareTo(db.UtcDateTime);
        }
        if (IsNumeric(a) && IsNumeric(b)) return ToDecimal(a).CompareTo(ToDecimal(b));
        if (a.GetType() == b.GetType() && a is IComparable c) return c.CompareTo(b);
        return string.CompareOrdinal(Convert.ToString(a, Inv), Convert.ToString(b, Inv));
    }

    static int CompareCodePoints(string a, string b)
    {
        // BIN2 so sánh theo code point Unicode
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            int ca = NextCp(a, ref i), cb = NextCp(b, ref j);
            if (ca != cb) return ca.CompareTo(cb);
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    static int NextCp(string s, ref int idx)
    {
        int cp;
        if (char.IsHighSurrogate(s[idx]) && idx + 1 < s.Length && char.IsLowSurrogate(s[idx + 1])) { cp = char.ConvertToUtf32(s[idx], s[idx + 1]); idx += 2; }
        else { cp = s[idx]; idx++; }
        return cp;
    }

    static int CompareBytes(byte[] a, byte[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return a.Length.CompareTo(b.Length);
    }

    public static bool IsNumeric(object o) => o is byte or short or int or long or decimal or double or float or sbyte or ushort or uint or ulong;
    static decimal ToDecimal(object o) => o is double d ? (decimal)d : o is float f ? (decimal)f : Convert.ToDecimal(o, Inv);

    /// <summary>So sánh bằng giá trị (không phải khóa).</summary>
    public static bool ValueEquals(object a, object b)
    {
        if (a == null || b == null) return a == null && b == null;
        switch (a)
        {
            case byte[] ba when b is byte[] bb: return ba.AsSpan().SequenceEqual(bb);
            case string sa when b is string sb: return string.Equals(sa, sb, StringComparison.Ordinal);
            case double da when b is double db: return da.Equals(db);
            case DateTimeOffset xa when b is DateTimeOffset xb: return xa.Equals(xb) && xa.Offset == xb.Offset;
        }
        if (a.GetType() == b.GetType()) return a.Equals(b);
        if (IsNumeric(a) && IsNumeric(b))
        {
            try { return ToDecimal(a) == ToDecimal(b); } catch { return Convert.ToDouble(a, Inv) == Convert.ToDouble(b, Inv); }
        }
        if (a is DateTime ta && b is DateTime tb) return ta == tb;
        return string.Equals(Convert.ToString(a, Inv), Convert.ToString(b, Inv), StringComparison.Ordinal);
    }

    /// <summary>Chuỗi khóa chuẩn hóa (dùng cho chế độ hash fallback).</summary>
    public static string KeyString(object[] row, int[] keyIdx)
    {
        var sb = new StringBuilder();
        foreach (var i in keyIdx)
        {
            var v = row[i];
            sb.Append(v switch
            {
                null => "\u0000",
                string s => "s" + s.TrimEnd(' '),
                byte[] b => "b" + Convert.ToHexString(b),
                DateTimeOffset d => "o" + d.UtcDateTime.Ticks,
                _ when IsNumeric(v) => "n" + ToDecimal(v).ToString(Inv),
                IFormattable f => "f" + f.ToString(null, Inv),
                _ => "x" + v
            }).Append('\u0001');
        }
        return sb.ToString();
    }

    /// <summary>Literal T-SQL cho giá trị theo kiểu cột đích.</summary>
    public static string Literal(object v, ColumnDef c)
    {
        if (v == null) return "NULL";
        var type = c.TypeName;
        switch (v)
        {
            case string s when GoLine.IsMatch(s):
                // tránh dòng "GO" trong literal làm vỡ batch khi chạy bằng SSMS/sqlcmd
                var parts = GoSplit.Split(s);
                return "CAST(N'' AS nvarchar(max))" + string.Concat(parts.Select(x =>
                    x == "\r" ? " + NCHAR(13)" : x == "\n" ? " + NCHAR(10)" : x.Length == 0 ? "" : " + N'" + x.Replace("'", "''") + "'"));
            case string s:
                if (type is "char" or "varchar" or "text" && IsAscii(s)) return "'" + s.Replace("'", "''") + "'";
                return "N'" + s.Replace("'", "''") + "'";
            case bool b: return b ? "1" : "0";
            case byte[] bytes:
                if (c.IsClrType) return "CAST(0x" + Convert.ToHexString(bytes) + $" AS {type})";
                return "0x" + Convert.ToHexString(bytes);
            case Guid g: return "'" + g.ToString("D") + "'";
            case DateTime dt:
                return type switch
                {
                    "date" => "'" + dt.ToString("yyyyMMdd", Inv) + "'",
                    "datetime" => "'" + dt.ToString("yyyy-MM-ddTHH:mm:ss.fff", Inv) + "'",
                    "smalldatetime" => "'" + dt.ToString("yyyy-MM-ddTHH:mm:ss", Inv) + "'",
                    _ => "'" + dt.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", Inv) + "'"
                };
            case DateTimeOffset dto: return "'" + dto.ToString("yyyy-MM-ddTHH:mm:ss.fffffffzzz", Inv) + "'";
            case TimeSpan ts: return "'" + ts.ToString(@"hh\:mm\:ss\.fffffff", Inv) + "'";
            case double d: return d.ToString("R", Inv);
            case float f: return f.ToString("R", Inv);
            case decimal m: return m.ToString(Inv);
            case IFormattable fm: return fm.ToString(null, Inv);
            default: return "N'" + v.ToString().Replace("'", "''") + "'";
        }
    }

    static readonly System.Text.RegularExpressions.Regex GoLine = new(@"(^|\n)\s*GO\s*(\r?\n|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex GoSplit = new(@"(\r|\n)");
    static bool IsAscii(string s) { foreach (var ch in s) if (ch > 127) return false; return true; }

    /// <summary>Chuỗi hiển thị trên UI.</summary>
    public static string Display(object v)
    {
        const int max = 200;
        string s = v switch
        {
            null => null,
            byte[] b => "0x" + Convert.ToHexString(b.Length > 64 ? b[..64] : b) + (b.Length > 64 ? "…" : ""),
            DateTime dt => dt.ToString(dt.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss.FFFFFFF", Inv),
            DateTimeOffset o => o.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", Inv),
            IFormattable f => f.ToString(null, Inv),
            _ => v.ToString()
        };
        if (s != null && s.Length > max) s = s[..max] + "…";
        return s;
    }
}
