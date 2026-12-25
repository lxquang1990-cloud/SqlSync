using System.Diagnostics;
using System.Text;

namespace SqlSync.Core;

/// <summary>Các thao tác ghi vào Target, dùng chung cho giao diện, API và dòng lệnh: kiểm tra môi trường, kiểm tra drift, backup, chạy, ghi lịch sử.</summary>
public class Operations
{
    public string OutDir { get; }
    public string SnapDir { get; }
    public string Via { get; init; } = "ui";
    public Operations(string outDir, string snapDir) { OutDir = outDir; SnapDir = snapDir; }

    public static string Safe(string s) => string.Concat((s ?? "db").Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_'));
    public string NewFile(string kind, string db, string ext = ".sql")
    {
        var name = $"{kind}_{Safe(db)}_{DateTime.Now:yyyyMMdd_HHmmss}";
        var p = Path.Combine(OutDir, name + ext);
        for (int i = 2; File.Exists(p); i++) p = Path.Combine(OutDir, $"{name}_{i}{ext}");   // hai thao tác trong cùng một giây
        return p;
    }

    async Task<T> Logged<T>(HistoryEntry h, ConnInfo target, string ack, CancellationToken ct, Func<Task<T>> work)
    {
        var (id, env) = await Guard.CheckAsync(target, ack, ct);
        h.Server = id.Server; h.Database = id.Database; h.EnvName = env?.Name; h.Via = Via;
        var sw = Stopwatch.StartNew();
        try { var r = await work(); h.Status = "done"; return r; }
        catch (JobException e) when (e.Code == "drift") { h.Status = null; throw; }   // chưa ghi gì
        catch (Exception e) { h.Status = "error"; h.Error = e is OperationCanceledException ? "Đã hủy" : e.Message; throw; }
        finally { h.Seconds = Math.Round(sw.Elapsed.TotalSeconds, 1); if (h.Status != null) History.Add(h); }
    }

    public record SchemaResult(string mode, string file, long rows, string rollback, string backup, string folder);

    public async Task<SchemaResult> DeploySchemaAsync(SchemaCompareResult res, SourceSpec tgt, ICollection<string> chosen, string file, bool useTx, bool force, string ack, Job job, CancellationToken ct)
    {
        var ids = new HashSet<string>(chosen ?? res.Items.Where(i => i.Status != DiffStatus.Identical).Select(i => i.Id));
        if (res.Options.IncludeDependencies) ids.UnionWith(SchemaComparer.ExpandSelection(res, ids).Keys);
        var items = res.Items.Where(i => ids.Contains(i.Id) && i.Status != DiffStatus.Identical).ToList();
        int N(string st) => items.Count(i => i.Status == st);
        var h = new HistoryEntry
        {
            Kind = "schema", Source = res.Source.Label,
            Summary = $"+{N(DiffStatus.OnlyInSource)} ~{N(DiffStatus.Different)} -{N(DiffStatus.OnlyInTarget)}",
            Items = items.Take(300).Select(i => $"{SchemaReview.ActionOf(i.Status)} {i.Type} {(i.Type == "Schema" ? i.Name : i.Schema + "." + i.Name)}").ToList()
        };
        switch (tgt?.Kind)
        {
            case "scripts":
                foreach (var l in ScriptFolder.Deploy(res, ids, tgt.Path)) job.Log("  " + l);
                h.Server = "(scripts)"; h.Database = tgt.Path; h.Via = Via; h.Status = "done"; History.Add(h);
                return new SchemaResult("scripts", null, 0, null, null, tgt.Path);
            case "db":
                return await Logged(h, tgt.Conn, ack, ct, async () =>
                {
                    if (!force) await Drift.CheckSchemaAsync(res, ids, tgt.Conn, job, ct);
                    string path = file != null ? Path.Combine(OutDir, Path.GetFileName(file)) : null;
                    if (path == null || !File.Exists(path))
                    {
                        path = NewFile("schema_sync", res.Target.Database);
                        File.WriteAllText(path, SchemaComparer.GenerateScript(res, ids), new UTF8Encoding(true));
                    }
                    h.Script = Path.GetFileName(path);
                    if (res.Options.GenerateRollback)
                    {
                        var rb = NewFile("rollback_schema", res.Target.Database);
                        File.WriteAllText(rb, DeploySafety.SchemaRollback(res, ids), new UTF8Encoding(true));
                        h.Rollback = Path.GetFileName(rb);
                        job.Log($"Đã sinh script rollback cấu trúc: {h.Rollback}");
                    }
                    h.Backup = await DeploySafety.BackupAsync(res.Options.BackupBeforeDeploy, tgt.Conn, SnapDir, job, ct);
                    job.Log($"Triển khai {h.Script} lên {tgt.Display()}");
                    var rows = await ScriptExecutor.ExecuteFileAsync(tgt.Conn, path, useTx, job, ct);
                    return new SchemaResult("db", h.Script, rows, h.Rollback, h.Backup, null);
                });
            default: throw new Exception("Target là snapshot – không thể triển khai. Hãy lưu script và chạy trên database thật.");
        }
    }

    public record DataResult(string file, long rows, string rollback);

    public async Task<DataResult> ApplyDataAsync(DataCompareResult res, List<string> tables, bool useTx, bool force, string ack, Job job, CancellationToken ct)
    {
        var picked = res.Tables.Where(t => t.Status == "Different" && (tables == null || tables.Count == 0 || tables.Contains(t.Key, StringComparer.OrdinalIgnoreCase))).ToList();
        var h = new HistoryEntry { Kind = "data", Source = $"{res.SourceModel.ServerName} / {res.SourceModel.Database}", Items = picked.Take(300).Select(t => t.Key).ToList() };
        return await Logged(h, res.Target, ack, ct, async () =>
        {
            var rb = res.Options.GenerateRollback ? NewFile("rollback_data", res.TargetModel.Database) : null;
            var path = NewFile("data_sync", res.TargetModel.Database);
            job.Log($"Chế độ: {(res.Options.ApplyMode == "script" ? "script" : "SqlBulkCopy cho INSERT")}{(rb != null ? " · có sinh script rollback" : "")}");
            h.Script = Path.GetFileName(path); h.Rollback = rb == null ? null : Path.GetFileName(rb);
            var c = await DataComparer.ApplyAsync(res, tables, path, rb, useTx, job, ct, force);
            h.Summary = $"+{c.Ins:N0} ~{c.Upd:N0} -{c.Del:N0}";
            if (rb != null) job.Log($"Script rollback dữ liệu: {h.Rollback}");
            return new DataResult(h.Script, c.Total, h.Rollback);
        });
    }

    public async Task<long> ExecuteAsync(string file, ConnInfo target, SchemaCompareResult schema, bool useTx, bool force, string ack, Job job, CancellationToken ct, string rollbackOf = null)
    {
        var path = Path.Combine(OutDir, Path.GetFileName(file ?? ""));
        if (!File.Exists(path)) throw new Exception("Không tìm thấy file script.");
        var h = new HistoryEntry { Kind = rollbackOf != null ? "rollback" : "script", Script = Path.GetFileName(path), RollbackOf = rollbackOf, Summary = Path.GetFileName(path) };
        return await Logged(h, target, ack, ct, async () =>
        {
            if (!force && schema != null) await Drift.CheckSchemaAsync(schema, null, target, job, ct);
            job.Log($"Thực thi {h.Script} trên {target.Display()}");
            return await ScriptExecutor.ExecuteFileAsync(target, path, useTx, job, ct);
        });
    }

    /// <summary>Hoàn tác một lần đồng bộ trong lịch sử. Target phải đúng là database đã đồng bộ.</summary>
    public async Task<long> RollbackAsync(string historyId, ConnInfo target, string ack, Job job, CancellationToken ct)
    {
        var e = History.Get(historyId) ?? throw new Exception("Không tìm thấy mục lịch sử này.");
        if (e.Rollback == null) throw new Exception("Lần này không có script rollback.");
        if (e.Status != "done") throw new Exception("Lần đồng bộ này không thành công nên không có gì để hoàn tác.");
        if (e.RolledBackBy != null) throw new Exception("Lần đồng bộ này đã được hoàn tác.");
        if (!File.Exists(Path.Combine(OutDir, e.Rollback))) throw new Exception($"Không còn file {e.Rollback} trong thư mục output.");
        var id = await TargetId.ReadAsync(target, ct);
        if (!string.Equals(id.Server, e.Server, StringComparison.OrdinalIgnoreCase) || !string.Equals(id.Database, e.Database, StringComparison.OrdinalIgnoreCase))
            throw new JobException("target", $"Kết nối Target đang là {id.Server} / {id.Database}, còn lần đồng bộ này ghi vào {e.Server} / {e.Database}. Hãy chọn đúng Target rồi thử lại.");
        return await ExecuteAsync(e.Rollback, target, null, true, true, ack, job, ct, historyId);
    }
}
