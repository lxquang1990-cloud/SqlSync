using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace SqlSync.Core;

/// <summary>Project: cặp nguồn so sánh + tùy chọn + bộ lọc (giống file .scp của Redgate).</summary>
public class Project
{
    public string Name { get; set; }
    public SourceSpec Source { get; set; }
    public SourceSpec Target { get; set; }
    public CompareOptions SchemaOptions { get; set; } = new();
    public DataCompareOptions DataOptions { get; set; } = new();
    public DateTime SavedAt { get; set; }
}

public class ProjectStore
{
    readonly string _dir;
    readonly IDataProtector _p;
    const string Prefix = "enc:";

    public ProjectStore(string dir, IDataProtectionProvider dp)
    {
        _dir = dir; Directory.CreateDirectory(dir);
        _p = dp.CreateProtector("SqlSync.ProjectPasswords.v1");
    }

    static string FileName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim() + ".sqlsync.json";

    public IEnumerable<object> List() =>
        Directory.GetFiles(_dir, "*.sqlsync.json").Select(f =>
        {
            try
            {
                var p = JsonSerializer.Deserialize<Project>(File.ReadAllText(f), ModelLoader.Json);
                return (object)new { name = p.Name, source = p.Source?.Display(), target = p.Target?.Display(), savedAt = p.SavedAt };
            }
            catch { return null; }
        }).Where(x => x != null).OrderByDescending(x => ((dynamic)x).savedAt);

    public void Save(Project p)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) throw new Exception("Thiếu tên project");
        p.SavedAt = DateTime.Now;
        var copy = JsonSerializer.Deserialize<Project>(JsonSerializer.Serialize(p, ModelLoader.Json), ModelLoader.Json);
        foreach (var c in new[] { copy.Source?.Conn, copy.Target?.Conn })
        {
            if (c == null) continue;
            if (c.Remember && !string.IsNullOrEmpty(c.Password)) c.Password = Prefix + _p.Protect(c.Password); else c.Password = null;
            if (!string.IsNullOrEmpty(c.ConnectionString)) c.ConnectionString = Prefix + _p.Protect(c.ConnectionString);
        }
        File.WriteAllText(Path.Combine(_dir, FileName(p.Name)), JsonSerializer.Serialize(copy, ModelLoader.Json), new UTF8Encoding(false));
    }

    public Project Load(string name)
    {
        var f = Path.Combine(_dir, FileName(name));
        if (!File.Exists(f)) return null;
        var p = JsonSerializer.Deserialize<Project>(File.ReadAllText(f), ModelLoader.Json);
        foreach (var c in new[] { p.Source?.Conn, p.Target?.Conn })
        {
            if (c == null) continue;
            c.Password = Unprotect(c.Password);
            c.ConnectionString = Unprotect(c.ConnectionString);
        }
        return p;
    }

    string Unprotect(string v)
    {
        if (string.IsNullOrEmpty(v) || !v.StartsWith(Prefix)) return v;
        try { return _p.Unprotect(v[Prefix.Length..]); } catch { return null; } // khóa khác máy -> nhập lại
    }

    public void Delete(string name)
    {
        var f = Path.Combine(_dir, FileName(name));
        if (File.Exists(f)) File.Delete(f);
    }
}
