using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace SqlSync.Core;

/// <summary>Nguồn so sánh: database live, snapshot (.snp.json) hoặc thư mục script (source control).</summary>
public class SourceSpec
{
    public string Kind { get; set; } = "db";      // db | snapshot | scripts
    /// <summary>db: kết nối DB. scripts: SQL Server dùng để dựng shadow DB (database bỏ qua).</summary>
    public ConnInfo Conn { get; set; }
    /// <summary>snapshot: đường dẫn file. scripts: đường dẫn thư mục.</summary>
    public string Path { get; set; }

    public string Display() => Kind switch
    {
        "snapshot" => "Snapshot " + System.IO.Path.GetFileName(Path),
        "scripts" => "Scripts folder " + Path,
        _ => Conn?.Display()
    };
}

public static class ModelLoader
{
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task<DbModel> LoadAsync(SourceSpec spec, SourceSpec other, Job job, CancellationToken ct)
    {
        switch (spec.Kind)
        {
            case "snapshot":
                job.Log($"Đọc snapshot {spec.Path}");
                return LoadSnapshot(spec.Path);
            case "scripts":
                var shadow = !string.IsNullOrWhiteSpace(spec.Conn?.Server) || !string.IsNullOrWhiteSpace(spec.Conn?.ConnectionString)
                    ? spec.Conn : other?.Kind == "db" ? other.Conn : null;
                if (shadow == null) throw new Exception("Thư mục script cần 1 SQL Server để dựng shadow database – nhập Server ở ô kết nối.");
                Guard.CheckShadow(shadow);
                return await ScriptFolder.ReadAsync(spec.Path, shadow, job, ct);
            default:
                if (spec.Conn == null) throw new Exception("Thiếu thông tin kết nối.");
                return await SchemaReader.ReadAsync(spec.Conn, ct, job.Log);
        }
    }

    public static DbModel LoadSnapshot(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Không tìm thấy snapshot: " + path);
        var m = JsonSerializer.Deserialize<DbModel>(File.ReadAllText(path), Json) ?? throw new Exception("Snapshot không hợp lệ");
        m.Normalize();
        m.SourceKind = "snapshot"; m.SourcePath = path;
        return m;
    }

    public static string SaveSnapshot(DbModel m, string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var copy = m.SourceKind; m.SourceKind = "db";
        File.WriteAllText(path, JsonSerializer.Serialize(m, Json), new UTF8Encoding(false));
        m.SourceKind = copy;
        return path;
    }
}

/// <summary>Đọc/ghi thư mục script theo từng object (giống "Scripts folder" của Redgate).</summary>
public static class ScriptFolder
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    static readonly Regex GoRx = new(@"^[ \t]*GO[ \t]*(?:--[^\n]*)?$", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    const string InfoFile = "SqlSyncDatabaseInfo.json";

    static readonly CompareOptions ScriptOpts = new() { IgnoreColumnOrder = false };

    // ------------------------------------------------------------------ path & script per object
    static string SafeName(string s) => string.Concat(s.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    const string DdlTriggerDir = "Database Triggers";
    public static string DefaultPath(string type, string schema, string name) => type switch
    {
        "Schema" => System.IO.Path.Combine("Security", "Schemas", SafeName(name) + ".sql"),
        "Table" => System.IO.Path.Combine("Tables", SafeName($"{schema}.{name}") + ".sql"),
        "View" => System.IO.Path.Combine("Views", SafeName($"{schema}.{name}") + ".sql"),
        "Procedure" => System.IO.Path.Combine("Stored Procedures", SafeName($"{schema}.{name}") + ".sql"),
        "Function" => System.IO.Path.Combine("Functions", SafeName($"{schema}.{name}") + ".sql"),
        "DdlTrigger" => System.IO.Path.Combine(DdlTriggerDir, SafeName(name) + ".sql"),
        "Trigger" => System.IO.Path.Combine("Triggers", SafeName($"{schema}.{name}") + ".sql"),
        "Sequence" => System.IO.Path.Combine("Sequences", SafeName($"{schema}.{name}") + ".sql"),
        "Synonym" => System.IO.Path.Combine("Synonyms", SafeName($"{schema}.{name}") + ".sql"),
        "UserType" => System.IO.Path.Combine("Types", SafeName($"{schema}.{name}") + ".sql"),
        _ => SafeName($"{schema}.{name}") + ".sql"
    };

    static string ObjKey(string type, string schema, string name) => type == "Schema" ? "§" + name : type == "UserType" ? "type:" + Keys.Of(schema, name) : Keys.Of(schema, name);

    /// <summary>Script tạo 1 object, mỗi câu lệnh 1 batch (GO) để dựng lại theo thứ tự bất kỳ.</summary>
    public static string ObjectScript(DbModel m, string type, string schema, string name)
    {
        var key = Keys.Of(schema, name);
        var sb = new StringBuilder();
        void B(string s) => sb.Append(s.TrimEnd()).Append("\nGO\n");
        switch (type)
        {
            case "Schema": B($"CREATE SCHEMA {Ddl.Q(name)}"); break;
            case "Table":
                var t = m.Tables[key];
                B(Ddl.CreateTableOnly(t, ScriptOpts));
                foreach (var s in Ddl.TableConstraints(t, false)) B(s);
                foreach (var f in t.ForeignKeys.OrderBy(f => f.Name, CI)) B(Ddl.AddFk(f, false));
                break;
            case "Sequence": B(Ddl.CreateSequence(m.Sequences[key])); break;
            case "Synonym": B(Ddl.CreateSynonym(m.Synonyms[key])); break;
            case "UserType": B(Ddl.CreateUserType(m.UserTypes[key])); break;
            default:
                var md = m.Modules[key];
                if (md.Definition == null) return $"-- {md.FullName}: WITH ENCRYPTION – không script được\n";
                sb.Append(Ddl.ModuleBatch(md, md.Definition)).Append('\n');
                foreach (var x in Ddl.ViewIndexes(md)) B(x);
                if (md.Type == "DT" && md.IsDisabled) B($"DISABLE TRIGGER {md.FullName} ON DATABASE");
                if (md.Type == "TR" && md.IsDisabled && md.ParentKey != null)
                    B($"DISABLE TRIGGER {md.FullName} ON {Ddl.Q(md.ParentSchema)}.{Ddl.Q(md.ParentName)}");
                break;
        }
        // extended property (MS_Description...) đi kèm object
        var owner = ObjKey(type, schema, name);
        foreach (var e in m.ExtProps.Where(e => CI.Equals(e.OwnerKey, owner)).OrderBy(e => e.Id)) B(Ddl.AddExtProp(e));
        return sb.ToString();
    }

    public static IEnumerable<(string Type, string Schema, string Name)> AllObjects(DbModel m)
    {
        foreach (var s in m.Schemas) yield return ("Schema", s, s);
        foreach (var t in m.Tables.Values) yield return ("Table", t.Schema, t.Name);
        foreach (var x in m.Modules.Values) yield return (x.Kind, x.Schema, x.Name);
        foreach (var x in m.Sequences.Values) yield return ("Sequence", x.Schema, x.Name);
        foreach (var x in m.Synonyms.Values) yield return ("Synonym", x.Schema, x.Name);
        foreach (var x in m.UserTypes.Values) yield return ("UserType", x.Schema, x.Name);
    }

    // ------------------------------------------------------------------ export
    public static int Export(DbModel m, string folder, bool clean)
    {
        Directory.CreateDirectory(folder);
        if (clean)
            foreach (var f in Directory.GetFiles(folder, "*.sql", SearchOption.AllDirectories)) File.Delete(f);
        int n = 0;
        foreach (var (type, schema, name) in AllObjects(m))
        {
            var rel = DefaultPath(type, schema, name);
            var full = System.IO.Path.Combine(folder, rel);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllText(full, ObjectScript(m, type, schema, name), new UTF8Encoding(true));
            n++;
        }
        File.WriteAllText(System.IO.Path.Combine(folder, InfoFile), JsonSerializer.Serialize(new { m.Collation, m.ProductVersion, source = $"{m.ServerName}/{m.Database}", exportedAt = DateTime.Now }, ModelLoader.Json));
        return n;
    }

    /// <summary>Cập nhật thư mục script (Target) theo các mục đã chọn trong kết quả so sánh.</summary>
    public static List<string> Deploy(SchemaCompareResult r, ICollection<string> ids, string folder)
    {
        var log = new List<string>();
        var src = r.Source; var tgt = r.Target;
        var items = r.Items.Where(i => ids.Contains(i.Id) && i.Status != DiffStatus.Identical).ToList();
        // file -> danh sách object (trạng thái sau deploy)
        var fileOf = new Dictionary<string, string>(tgt.ObjectFiles, CI);
        var affectedFiles = new HashSet<string>(CI);
        var finalModel = new Dictionary<string, (DbModel M, string Type, string Schema, string Name)>(CI); // objKey -> nguồn script
        foreach (var (type, schema, name) in AllObjects(tgt)) finalModel[ObjKey(type, schema, name)] = (tgt, type, schema, name);
        foreach (var i in items)
        {
            var k = ObjKey(i.Type, i.Schema, i.Name);
            if (!fileOf.TryGetValue(k, out var file)) fileOf[k] = file = DefaultPath(i.Type, i.Schema, i.Name);
            affectedFiles.Add(file);
            if (i.Status == DiffStatus.OnlyInTarget) finalModel.Remove(k);
            else finalModel[k] = (src, i.Type, i.Schema, i.Name);
        }
        foreach (var file in affectedFiles)
        {
            var full = System.IO.Path.Combine(folder, file);
            var objs = fileOf.Where(kv => CI.Equals(kv.Value, file) && finalModel.ContainsKey(kv.Key)).Select(kv => finalModel[kv.Key]).ToList();
            if (objs.Count == 0)
            {
                if (File.Exists(full)) { File.Delete(full); log.Add("Xóa  " + file); }
                continue;
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            var existed = File.Exists(full);
            File.WriteAllText(full, string.Concat(objs.Select(o => ObjectScript(o.M, o.Type, o.Schema, o.Name))), new UTF8Encoding(true));
            log.Add((existed ? "Cập nhật " : "Tạo mới  ") + file);
        }
        return log;
    }

    // ------------------------------------------------------------------ read via shadow DB
    record Batch(string File, int Index, string Pre, string Sql);

    static List<string> SplitBatches(string text) =>
        GoRx.Split(text.Replace("\r\n", "\n")).Where(x => x != null).ToList();

    public static async Task<DbModel> ReadAsync(string folder, ConnInfo shadowServer, Job job, CancellationToken ct)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Không tìm thấy thư mục: " + folder);
        var files = Directory.GetFiles(folder, "*.sql", SearchOption.AllDirectories)
            .OrderBy(f => f.Contains(DdlTriggerDir, StringComparison.OrdinalIgnoreCase) ? 1 : 0).ThenBy(f => f, CI).ToList();   // DDL trigger tạo sau cùng để không chặn các lệnh khác
        job.Log($"Đọc thư mục script {folder}: {files.Count} file");

        // gom batch; batch chỉ gồm lệnh SET được gắn làm "pre" cho batch kế tiếp
        var batches = new List<Batch>();
        foreach (var f in files)
        {
            var rel = System.IO.Path.GetRelativePath(folder, f);
            string pre = null; int idx = 0;
            foreach (var raw in SplitBatches(File.ReadAllText(f)))
            {
                var b = raw.Trim();
                if (b.Length == 0 || Regex.IsMatch(b, @"^(\s*--[^\n]*\n?)*$")) continue;
                if (Regex.IsMatch(b, @"^(\s*SET\s+[A-Z_]+(\s*,\s*[A-Z_]+)*\s+(ON|OFF)\s*;?\s*)+$", RegexOptions.IgnoreCase)) { pre = (pre == null ? "" : pre + "\n") + b; continue; }
                if (Regex.IsMatch(b, @"^\s*USE\s", RegexOptions.IgnoreCase)) continue;
                batches.Add(new Batch(rel, idx++, pre, b)); pre = null;
            }
        }

        string collation = null;
        var info = System.IO.Path.Combine(folder, InfoFile);
        if (File.Exists(info))
            try { collation = JsonDocument.Parse(File.ReadAllText(info)).RootElement.GetProperty("collation").GetString(); } catch { }

        var shadowDb = "SqlSync_Shadow_" + Guid.NewGuid().ToString("N")[..12];
        var masterCs = shadowServer.Build("master");
        await using (var cn = new SqlConnection(masterCs))
        {
            await cn.OpenAsync(ct);
            await using var cmd = new SqlCommand($"CREATE DATABASE {Ddl.Q(shadowDb)}{(collation != null && Regex.IsMatch(collation, @"^\w+$") ? " COLLATE " + collation : "")}", cn) { CommandTimeout = 300 };
            await cmd.ExecuteNonQueryAsync(ct);
        }
        job.Log($"  Tạo shadow database {shadowDb} trên {shadowServer.Display().Split('/')[0]}");
        try
        {
            var objectFiles = new Dictionary<string, string>(CI);
            await using (var cn = new SqlConnection(shadowServer.Build(shadowDb)))
            {
                await cn.OpenAsync(ct);
                var known = await ObjectSet(cn, ct);
                var pending = batches;
                var errors = new Dictionary<Batch, string>();
                int pass = 0;
                while (pending.Count > 0)
                {
                    pass++;
                    var next = new List<Batch>();
                    foreach (var b in pending)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            if (b.Pre != null) await Exec(cn, b.Pre, ct);
                            await Exec(cn, b.Sql, ct);
                            var now = await ObjectSet(cn, ct);
                            foreach (var k in now.Where(k => !known.Contains(k))) objectFiles.TryAdd(k, b.File);
                            known = now;
                            errors.Remove(b);
                        }
                        catch (SqlException ex) { errors[b] = ex.Message; next.Add(b); }
                    }
                    job.Message = $"Dựng shadow DB: lượt {pass}, còn {next.Count} batch";
                    if (next.Count == pending.Count) break; // không tiến triển
                    pending = next;
                }
                if (errors.Count > 0)
                {
                    var msg = string.Join("\n", errors.Take(10).Select(e => $"  {e.Key.File} (batch {e.Key.Index + 1}): {e.Value}"));
                    throw new Exception($"Không dựng được {errors.Count} batch từ thư mục script:\n{msg}");
                }
                await Exec(cn, "SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON;", ct);
            }
            job.Log($"  Đã chạy {batches.Count} batch từ {files.Count} file");
            var shadowConn = new ConnInfo { ConnectionString = shadowServer.Build(shadowDb) };
            var m = await SchemaReader.ReadAsync(shadowConn, ct, job.Log);
            m.SourceKind = "scripts"; m.SourcePath = folder;
            m.ServerName = "(scripts)"; m.Database = System.IO.Path.GetFileName(folder.TrimEnd('/', '\\'));
            m.ObjectFiles = objectFiles;
            foreach (var t in m.Tables.Values) t.RowCount = 0;
            return m;
        }
        finally
        {
            try
            {
                SqlConnection.ClearAllPools();
                await using var cn = new SqlConnection(masterCs);
                await cn.OpenAsync(CancellationToken.None);
                await using var cmd = new SqlCommand($"ALTER DATABASE {Ddl.Q(shadowDb)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Ddl.Q(shadowDb)};", cn) { CommandTimeout = 300 };
                await cmd.ExecuteNonQueryAsync(CancellationToken.None);
                job.Log($"  Đã xóa shadow database {shadowDb}");
            }
            catch (Exception ex) { job.Log($"  Không xóa được shadow DB {shadowDb}: {ex.Message}"); }
        }
    }

    static async Task Exec(SqlConnection cn, string sql, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(sql, cn) { CommandTimeout = 300 };
        await cmd.ExecuteNonQueryAsync(ct);
    }

    static async Task<HashSet<string>> ObjectSet(SqlConnection cn, CancellationToken ct)
    {
        var set = new HashSet<string>(CI);
        await SchemaReader.Q(cn, @"SELECT s.name + '.' + o.name FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
              WHERE o.is_ms_shipped = 0 AND (o.parent_object_id = 0 OR o.type = 'TR')
            UNION ALL SELECT N'DATABASE.' + name FROM sys.triggers WHERE parent_class = 0
            UNION ALL SELECT N'§' + name FROM sys.schemas WHERE schema_id BETWEEN 5 AND 16383
            UNION ALL SELECT N'type:' + SCHEMA_NAME(schema_id) + '.' + name FROM sys.types WHERE is_user_defined = 1", r => set.Add(r.GetString(0)), ct);
        return set;
    }
}
