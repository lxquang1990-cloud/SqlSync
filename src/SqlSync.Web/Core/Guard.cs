using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace SqlSync.Core;

/// <summary>Môi trường được bảo vệ. Khớp theo server và database (wildcard * ?).</summary>
public class EnvRule
{
    public string Name { get; set; }
    public string Server { get; set; } = "*";
    public string Database { get; set; } = "*";
    /// <summary>readonly: chặn mọi thao tác ghi | confirm: phải gõ tên môi trường.</summary>
    public string Mode { get; set; } = "confirm";
}

/// <summary>Tên thật của server và database đang kết nối (không phụ thuộc cách gõ địa chỉ).</summary>
public record TargetId(string Server, string Database, string DataSource)
{
    public static async Task<TargetId> ReadAsync(ConnInfo ci, CancellationToken ct, string db = null)
    {
        await using var cn = new SqlConnection(ci.Build(db));
        await cn.OpenAsync(ct);
        await using var cmd = new SqlCommand("SELECT CAST(@@SERVERNAME AS nvarchar(256)), DB_NAME()", cn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return new TargetId(r.IsDBNull(0) ? "" : r.GetString(0), r.GetString(1), cn.DataSource);
    }
}

/// <summary>Kiểm tra trước mọi thao tác ghi. Chạy ở server nên áp dụng cho cả giao diện, API và dòng lệnh.</summary>
public static class Guard
{
    static string _file;
    static readonly object Lock = new();
    public static void Init(string file) => _file = file;

    public static List<EnvRule> Load()
    {
        lock (Lock)
        {
            if (_file == null || !File.Exists(_file)) return new();
            try { return JsonSerializer.Deserialize<List<EnvRule>>(File.ReadAllText(_file), ModelLoader.Json) ?? new(); }
            catch (JsonException e) { throw new Exception($"File môi trường bảo vệ bị hỏng ({_file}): {e.Message}. Sửa hoặc xóa file rồi thử lại."); }   // không được coi như "không có bảo vệ"
        }
    }
    public static void Save(List<EnvRule> rules)
    {
        foreach (var r in rules)
        {
            r.Name = r.Name?.Trim(); r.Server = string.IsNullOrWhiteSpace(r.Server) ? "*" : r.Server.Trim(); r.Database = string.IsNullOrWhiteSpace(r.Database) ? "*" : r.Database.Trim();
            if (string.IsNullOrEmpty(r.Name)) throw new Exception("Môi trường cần có tên.");
            if (r.Mode is not ("readonly" or "confirm")) throw new Exception("Chế độ phải là readonly hoặc confirm.");
        }
        lock (Lock) File.WriteAllText(_file, JsonSerializer.Serialize(rules, ModelLoader.Json));
    }

    static bool Wild(string p, string s) => s != null && Regex.IsMatch(s, "^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);
    static string Host(string ds) => Regex.Replace(ds ?? "", "^(tcp|np|lpc):", "", RegexOptions.IgnoreCase);

    /// <summary>Quy tắc chặt nhất khớp với đích (readonly trước confirm).</summary>
    public static EnvRule Match(string database, params string[] servers) =>
        Load().Where(r => Wild(r.Database, database ?? "") && servers.Any(s => Wild(r.Server, Host(s)))).OrderBy(r => r.Mode == "readonly" ? 0 : 1).FirstOrDefault();

    public static async Task<(TargetId Id, EnvRule Env)> CheckAsync(ConnInfo target, string ack, CancellationToken ct)
    {
        var id = await TargetId.ReadAsync(target, ct);
        var env = Match(id.Database, id.Server, id.DataSource);
        if (env?.Mode == "readonly") throw new JobException("readonly", $"{id.Server} / {id.Database} thuộc môi trường \"{env.Name}\" được đánh dấu chỉ xem. SqlSync không ghi vào đây.", new { env.Name });
        if (env != null && !string.Equals(ack?.Trim(), env.Name, StringComparison.OrdinalIgnoreCase))
            throw new JobException("confirm", $"{id.Server} / {id.Database} thuộc môi trường được bảo vệ \"{env.Name}\". Cần xác nhận bằng cách gõ tên môi trường.", new { env.Name });
        return (id, env);
    }

    /// <summary>Thư mục script cần dựng shadow database: không tạo trên server chỉ xem.</summary>
    public static void CheckShadow(ConnInfo server)
    {
        var b = new SqlConnectionStringBuilder(server.Build("master"));
        var env = Load().FirstOrDefault(r => r.Mode == "readonly" && r.Database == "*" && Wild(r.Server, Host(b.DataSource)));
        if (env != null) throw new JobException("readonly", $"Cần dựng shadow database nhưng server {b.DataSource} thuộc môi trường chỉ xem \"{env.Name}\". Hãy nhập một SQL Server khác cho thư mục script.");
    }
}
