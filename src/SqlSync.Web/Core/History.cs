using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlSync.Core;

public class HistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public DateTime Time { get; set; } = DateTime.Now;
    public double Seconds { get; set; }
    public string User { get; set; } = Environment.UserName;
    public string Machine { get; set; } = Environment.MachineName;
    public string Via { get; set; } = "ui";        // ui | cli
    public string Kind { get; set; }               // schema | data | script | rollback
    public string Status { get; set; }             // done | error
    public string Error { get; set; }
    public string Source { get; set; }
    public string Server { get; set; }
    public string Database { get; set; }
    [JsonPropertyName("environment")] public string EnvName { get; set; }
    public string Summary { get; set; }
    public List<string> Items { get; set; } = new();
    public string Script { get; set; }
    public string Rollback { get; set; }
    public string Backup { get; set; }
    public string RollbackOf { get; set; }
    /// <summary>Mã lần rollback đã hoàn tác mục này (tính khi đọc).</summary>
    public string RolledBackBy { get; set; }
}

/// <summary>Nhật ký mọi lần ghi vào Target: mỗi dòng một JSON, chỉ ghi thêm. Không chứa mật khẩu.</summary>
public static class History
{
    static string _file;
    static readonly object Lock = new();
    static readonly JsonSerializerOptions J = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static void Init(string file) => _file = file;

    public static void Add(HistoryEntry e)
    {
        var line = JsonSerializer.Serialize(e, J) + "\n";
        lock (Lock)
            for (int i = 0; ; i++)   // giao diện và dòng lệnh có thể ghi cùng lúc
                try { File.AppendAllText(_file, line); return; }
                catch (IOException) when (i < 20) { Thread.Sleep(50); }
    }

    public static List<HistoryEntry> List(int limit = 500)
    {
        if (!File.Exists(_file)) return new();
        string[] lines;
        using (var fs = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var rd = new StreamReader(fs)) lines = rd.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var all = new List<HistoryEntry>();
        foreach (var l in lines) try { all.Add(JsonSerializer.Deserialize<HistoryEntry>(l, J)); } catch (JsonException) { }
        foreach (var r in all.Where(x => x.RollbackOf != null && x.Status == "done"))
            if (all.FirstOrDefault(x => x.Id == r.RollbackOf) is { } o) o.RolledBackBy = r.Id;
        all.Reverse();
        return all.Take(limit).ToList();
    }
    public static HistoryEntry Get(string id) => List(int.MaxValue).FirstOrDefault(x => x.Id == id);
}
