using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace SqlSync.Core;

/// <summary>An toàn triển khai: backup / snapshot trước khi chạy và sinh script rollback.</summary>
public static class DeploySafety
{
    public static DbModel Clone(DbModel m)
    {
        var c = JsonSerializer.Deserialize<DbModel>(JsonSerializer.Serialize(m, ModelLoader.Json), ModelLoader.Json).Normalize();
        c.SourceKind = m.SourceKind; c.SourcePath = m.SourcePath;
        return c;
    }

    /// <summary>Backup Target theo tùy chọn. Trả về mô tả (đường dẫn file).</summary>
    public static async Task<string> BackupAsync(string mode, ConnInfo target, string snapDir, Job job, CancellationToken ct)
    {
        mode = (mode ?? "snapshot").ToLowerInvariant();
        if (mode == "none") { job.Log("Bỏ qua backup (tùy chọn = none)."); return null; }
        if (mode == "full")
        {
            await using var cn = new SqlConnection(target.Build());
            await cn.OpenAsync(ct);
            var db = cn.Database;
            await using var cmd = new SqlCommand(@"
DECLARE @dir nvarchar(4000) = CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(4000));
DECLARE @sep nchar(1) = CASE WHEN CHARINDEX(N'\', @dir) > 0 THEN N'\' ELSE N'/' END;
IF RIGHT(@dir, 1) NOT IN (N'\', N'/') SET @dir = @dir + @sep;
DECLARE @file nvarchar(4000) = @dir + @db + N'_SqlSync_' + FORMAT(SYSDATETIME(), 'yyyyMMdd_HHmmss') + N'.bak';
DECLARE @sql nvarchar(max) = N'BACKUP DATABASE ' + QUOTENAME(@db) + N' TO DISK = @f WITH COPY_ONLY, INIT, CHECKSUM';
EXEC sp_executesql @sql, N'@f nvarchar(4000)', @f = @file;
SELECT @file;", cn) { CommandTimeout = 0 };
            cmd.Parameters.AddWithValue("@db", db);
            job.Message = "Backup database Target (COPY_ONLY)…";
            var file = (string)await cmd.ExecuteScalarAsync(ct);
            job.Log($"Đã backup Target: {file} (trên server Target)");
            return file;
        }
        var m = await SchemaReader.ReadAsync(target, ct);
        var path = Path.Combine(snapDir, $"{Safe(m.ServerName)}_{Safe(m.Database)}_before_deploy_{DateTime.Now:yyyyMMdd_HHmmss}.snp.json");
        ModelLoader.SaveSnapshot(m, path);
        job.Log($"Đã lưu snapshot cấu trúc Target trước khi triển khai: {Path.GetFileName(path)}");
        return path;
    }

    static string Safe(string s) => string.Concat((s ?? "db").Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_'));

    /// <summary>Sinh script rollback cấu trúc: đưa Target từ trạng thái "sau triển khai" về trạng thái hiện tại.</summary>
    public static string SchemaRollback(SchemaCompareResult r, ICollection<string> forwardIds)
    {
        var before = r.RealTarget ?? r.Target;            // trạng thái Target hiện tại (đích của rollback)
        var after = Clone(r.Source);                      // trạng thái Target sau triển khai ≈ Source
        after.Database = before.Database; after.ServerName = before.ServerName; after.ProductVersion = before.ProductVersion;
        var o = JsonSerializer.Deserialize<CompareOptions>(JsonSerializer.Serialize(r.Options, ModelLoader.Json), ModelLoader.Json);
        o.DetectRenames = false;
        o.RenameMap = r.Renames.Select(x => x.Kind == "table" ? $"{x.Schema}.{x.NewName} -> {x.OldSchema}.{x.OldName}" : $"{x.Schema}.{x.Table}.{x.NewName} -> {x.OldName}")
            .ToList();
        // cột đổi tên trên bảng đổi tên: tên bảng phía rollback là tên cũ
        for (int i = 0; i < o.RenameMap.Count; i++)
        {
            var x = r.Renames[i];
            if (x.Kind != "column") continue;
            var tr = r.Renames.FirstOrDefault(t => t.Kind == "table" && string.Equals(t.TableKey, x.TableKey, StringComparison.OrdinalIgnoreCase));
            if (tr != null) o.RenameMap[i] = $"{tr.OldSchema}.{tr.OldName}.{x.NewName} -> {x.OldName}";
        }
        var rev = SchemaComparer.Compare(before, after, o);
        var map = r.Renames.Where(x => x.Kind == "table").ToDictionary(x => "Table:" + x.TableKey, x => "Table:" + Keys.Of(x.OldSchema, x.OldName), StringComparer.OrdinalIgnoreCase);
        var ids = forwardIds.Select(id => map.TryGetValue(id, out var o2) ? o2 : id).ToList();
        var script = SchemaComparer.GenerateScript(rev, ids);
        var head = new StringBuilder();
        head.AppendLine("/*  ========================  SCRIPT ROLLBACK  ========================");
        head.AppendLine("    Chạy trên TARGET để đưa CẤU TRÚC về trạng thái TRƯỚC khi triển khai.");
        head.AppendLine("    Lưu ý: dữ liệu của bảng/cột đã bị DROP không khôi phục được bằng script này –");
        head.AppendLine("    hãy dùng bản backup (nếu bật tùy chọn backup đầy đủ).");
        head.AppendLine("*/");
        return head + script;
    }
}
