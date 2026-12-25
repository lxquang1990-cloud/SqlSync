using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using SqlSync.Core;

var contentRoot = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")) ? AppContext.BaseDirectory : Directory.GetCurrentDirectory();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = contentRoot });
if (string.IsNullOrEmpty(builder.Configuration["urls"]) && Environment.GetEnvironmentVariable("ASPNETCORE_URLS") == null)
    builder.WebHost.UseUrls("http://localhost:5080");

var outDir = Path.Combine(contentRoot, "output");
var snapDir = Path.Combine(outDir, "snapshots");
var projDir = Path.Combine(outDir, "projects");
var reportDir = Path.Combine(outDir, "reports");
foreach (var d in new[] { outDir, snapDir, projDir, reportDir }) Directory.CreateDirectory(d);

// Khóa mã hóa mật khẩu trong project: lưu theo user profile (Windows: thêm DPAPI)
var dp = builder.Services.AddDataProtection().SetApplicationName("SqlSync")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SqlSync", "keys")));
if (OperatingSystem.IsWindows()) dp.ProtectKeysWithDpapi();

builder.Services.AddSingleton<JobManager>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton(sp => new ProjectStore(projDir, sp.GetRequiredService<IDataProtectionProvider>()));
builder.Logging.SetMinimumLevel(LogLevel.Warning);

var app = builder.Build();
app.UseDefaultFiles();
// no-cache = luôn hỏi lại server (ETag -> 304), để không dùng giao diện cũ sau khi nâng cấp
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });

string Safe(string s) => string.Concat((s ?? "db").Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_'));
string NewFile(string kind, string tgtDb, string ext = ".sql") => Path.Combine(outDir, $"{kind}_{Safe(tgtDb)}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
object FileInfoResult(string path, int previewChars = 300_000)
{
    var fi = new FileInfo(path);
    string preview;
    using (var rd = new StreamReader(path, Encoding.UTF8))
    {
        var buf = new char[previewChars];
        int n = rd.ReadBlock(buf, 0, buf.Length);
        preview = new string(buf, 0, n) + (rd.Peek() >= 0 ? "\n\n-- … (đã cắt bớt bản xem trước, tải file để xem đầy đủ)" : "");
    }
    return new { file = fi.Name, size = fi.Length, preview };
}
object ModelInfo(DbModel m) => new { kind = m.SourceKind, label = m.Label, server = m.ServerName, database = m.Database, version = m.ProductVersion, collation = m.Collation, path = m.SourcePath };
object SchemaPayload(SchemaCompareResult r) => new { compareId = r.Id, source = ModelInfo(r.Source), target = ModelInfo(r.RealTarget ?? r.Target), items = r.Items, notices = r.Notices };
object DataPayload(DataCompareResult r) => new { compareId = r.Id, tables = r.Tables, targetInfo = new { server = r.TargetModel.ServerName, database = r.TargetModel.Database } };
ConnInfo LiveConn(SourceSpec s) => s?.Kind == "db" ? s.Conn : null;

// ------------------------------------------------------------------ Connection
app.MapPost("/api/conn/test", async (ConnInfo ci) =>
{
    try
    {
        await using var cn = new SqlConnection(ci.Build());
        await cn.OpenAsync();
        await using var cmd = new SqlCommand(@"SELECT CAST(@@SERVERNAME AS nvarchar(256)), DB_NAME(), CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(64)),
            CAST(SERVERPROPERTY('Edition') AS nvarchar(128)), CAST(DATABASEPROPERTYEX(DB_NAME(),'Collation') AS nvarchar(128))", cn);
        await using var r = await cmd.ExecuteReaderAsync();
        await r.ReadAsync();
        return Results.Ok(new { ok = true, server = r.GetString(0), database = r.GetString(1), version = r.GetString(2), edition = r.GetString(3), collation = r.IsDBNull(4) ? null : r.GetString(4) });
    }
    catch (Exception ex) { return Results.Ok(new { ok = false, error = ex.Message }); }
});

// Danh sách bảng ở 2 bên để chọn bảng cần so sánh
app.MapPost("/api/tables", async (TablesRequest req, JobManager jm) =>
{
    async Task<Dictionary<string, (string Schema, string Name, long Rows, int Cols, bool HasKey)>> ListAsync(SourceSpec spec, SourceSpec other)
    {
        var d = new Dictionary<string, (string, string, long, int, bool)>(StringComparer.OrdinalIgnoreCase);
        if (spec == null) return d;
        if (spec.Kind == "db")
        {
            await using var cn = new SqlConnection(spec.Conn.Build());
            await cn.OpenAsync();
            await SchemaReader.Q(cn, @"SELECT s.name, t.name,
                    ISNULL((SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1)), 0),
                    (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = t.object_id),
                    CASE WHEN EXISTS (SELECT 1 FROM sys.indexes i WHERE i.object_id = t.object_id AND (i.is_primary_key = 1 OR i.is_unique = 1)) THEN 1 ELSE 0 END
                FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
                WHERE t.is_ms_shipped = 0 AND t.name <> 'sysdiagrams'", r =>
                d[Keys.Of(r.GetString(0), r.GetString(1))] = (r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt32(3), r.GetInt32(4) == 1), CancellationToken.None);
        }
        else
        {
            var m = await ModelLoader.LoadAsync(spec, other, new Job(), CancellationToken.None);
            foreach (var t in m.Tables.Values)
                d[t.Key] = (t.Schema, t.Name, t.RowCount, t.Columns.Count, t.Indexes.Any(i => i.IsPrimaryKey || i.IsUnique));
        }
        return d;
    }
    try
    {
        var s = await ListAsync(req.Source, req.Target);
        var t = await ListAsync(req.Target, req.Source);
        var list = s.Keys.Union(t.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Select(k =>
        {
            bool inS = s.TryGetValue(k, out var a), inT = t.TryGetValue(k, out var b);
            var any = inS ? a : b;
            return new
            {
                key = k, schema = any.Schema, name = any.Name,
                status = inS && inT ? "Both" : inS ? "OnlyInSource" : "OnlyInTarget",
                sourceRows = inS ? a.Rows : (long?)null, targetRows = inT ? b.Rows : (long?)null,
                columns = Math.Max(inS ? a.Cols : 0, inT ? b.Cols : 0),
                hasKey = (inS && a.HasKey) || (inT && b.HasKey)
            };
        }).ToList();
        return Results.Ok(new { ok = true, tables = list });
    }
    catch (Exception ex) { return Results.Ok(new { ok = false, error = ex.Message }); }
});

app.MapPost("/api/conn/databases", async (ConnInfo ci) =>
{
    try
    {
        await using var cn = new SqlConnection(ci.Build("master"));
        await cn.OpenAsync();
        var list = new List<string>();
        await SchemaReader.Q(cn, "SELECT name FROM sys.databases WHERE database_id > 4 AND state = 0 ORDER BY name", r => list.Add(r.GetString(0)), CancellationToken.None);
        return Results.Ok(new { ok = true, databases = list });
    }
    catch (Exception ex) { return Results.Ok(new { ok = false, error = ex.Message }); }
});

// ------------------------------------------------------------------ Jobs
app.MapGet("/api/jobs/{id}", (string id, int? log, JobManager jm) =>
{
    var j = jm.Get(id);
    if (j == null) return Results.NotFound();
    return Results.Ok(new
    {
        j.Id, j.Kind, j.Status, j.Progress, j.Message, j.Error, j.ErrorCode, j.ErrorData,
        log = j.LogSince(log ?? 0), logCount = j.LogCount,
        result = j.Status == "done" ? j.Result : null
    });
});
app.MapPost("/api/jobs/{id}/cancel", (string id, JobManager jm) => { jm.Get(id)?.Cts.Cancel(); return Results.Ok(); });

// ------------------------------------------------------------------ Phiên so sánh còn giữ trong bộ nhớ (khôi phục sau khi F5)
app.MapGet("/api/session/schema/{id}", (string id, SessionStore st) => st.Schema.TryGetValue(id, out var r) ? Results.Ok(SchemaPayload(r)) : Results.NotFound());
app.MapGet("/api/session/data/{id}", (string id, SessionStore st) => st.Data.TryGetValue(id, out var r) ? Results.Ok(DataPayload(r)) : Results.NotFound());

// ------------------------------------------------------------------ Snapshot / Scripts folder
app.MapGet("/api/snapshots", () => Results.Ok(new DirectoryInfo(snapDir).GetFiles("*.snp.json").OrderByDescending(f => f.LastWriteTime)
    .Select(f => new { name = f.Name, path = f.FullName, size = f.Length, date = f.LastWriteTime })));

app.MapPost("/api/snapshot", (SnapshotRequest req, JobManager jm) =>
{
    var job = jm.Start("snapshot", async (job, ct) =>
    {
        var m = await ModelLoader.LoadAsync(req.Source, null, job, ct);
        var path = string.IsNullOrWhiteSpace(req.Path) ? Path.Combine(snapDir, $"{Safe(m.ServerName)}_{Safe(m.Database)}_{DateTime.Now:yyyyMMdd_HHmmss}.snp.json") : req.Path;
        ModelLoader.SaveSnapshot(m, path);
        job.Log($"Đã lưu snapshot: {path}");
        return new { path, name = Path.GetFileName(path), tables = m.Tables.Count, modules = m.Modules.Count };
    });
    return Results.Ok(new { jobId = job.Id });
});
app.MapGet("/api/snapshots/download", (string path) =>
    File.Exists(path) && path.EndsWith(".snp.json") ? Results.File(path, "application/json", Path.GetFileName(path)) : Results.NotFound());

app.MapPost("/api/scripts/export", (ExportRequest req, JobManager jm) =>
{
    if (string.IsNullOrWhiteSpace(req.Folder)) return Results.BadRequest(new { error = "Nhập đường dẫn thư mục." });
    var job = jm.Start("export", async (job, ct) =>
    {
        var m = await ModelLoader.LoadAsync(req.Source, null, job, ct);
        var n = ScriptFolder.Export(m, req.Folder, req.Clean);
        job.Log($"Đã xuất {n} object ra {req.Folder}");
        return new { count = n, folder = req.Folder };
    });
    return Results.Ok(new { jobId = job.Id });
});

// ------------------------------------------------------------------ Schema
app.MapPost("/api/schema/compare", (SchemaCompareRequest req, JobManager jm, SessionStore st) =>
{
    var job = jm.Start("schema-compare", async (job, ct) =>
    {
        job.Message = "Đọc Source";
        var src = await ModelLoader.LoadAsync(req.Source, req.Target, job, ct); job.Progress = 0.4;
        job.Message = "Đọc Target";
        var tgt = await ModelLoader.LoadAsync(req.Target, req.Source, job, ct); job.Progress = 0.8;
        job.Message = "So sánh";
        var res = SchemaComparer.Compare(src, tgt, req.Options ?? new CompareOptions());
        st.Add(res, req.Source, req.Target);
        var stats = res.Items.GroupBy(i => i.Status).ToDictionary(g => g.Key, g => g.Count());
        job.Log($"So sánh xong: {string.Join(", ", stats.Select(kv => kv.Key + "=" + kv.Value))}");
        return SchemaPayload(res);
    });
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/schema/script", (SchemaScriptRequest req, SessionStore st) =>
{
    if (!st.Schema.TryGetValue(req.CompareId ?? "", out var res)) return Results.BadRequest(new { error = "Phiên so sánh không còn – hãy so sánh lại." });
    var script = SchemaComparer.GenerateScript(res, req.Ids);
    var path = NewFile("schema_sync", res.Target.Database);
    File.WriteAllText(path, script, new UTF8Encoding(true));
    return Results.Ok(FileInfoResult(path));
});

app.MapPost("/api/schema/review", (SchemaScriptRequest req, JobManager jm, SessionStore st) =>
{
    if (!st.Schema.TryGetValue(req.CompareId ?? "", out var res)) return Results.BadRequest(new { error = "Phiên so sánh không còn – hãy so sánh lại." });
    st.SchemaSpecs.TryGetValue(res.Id, out var specs);
    var job = jm.Start("schema-review", async (job, ct) =>
    {
        job.Message = "Phân tích thay đổi";
        var review = await SchemaReview.BuildAsync(res, req.Ids, LiveConn(specs.Tgt), job, ct);
        object script = null;
        if (res.Target.SourceKind != "scripts")
        {
            var path = NewFile("schema_sync", res.Target.Database);
            File.WriteAllText(path, SchemaComparer.GenerateScript(res, review.FinalIds), new UTF8Encoding(true));
            script = FileInfoResult(path);
        }
        return new { review.Items, review.Warnings, review.FinalIds, review.DataChecked, script, targetKind = res.Target.SourceKind, target = ModelInfo(res.Target) };
    });
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/schema/deploy", (DeployRequest req, JobManager jm, SessionStore st) =>
{
    if (!st.Schema.TryGetValue(req.CompareId ?? "", out var res)) return Results.BadRequest(new { error = "Phiên so sánh không còn – hãy so sánh lại." });
    st.SchemaSpecs.TryGetValue(res.Id, out var specs);
    if (req.Backup != null) res.Options.BackupBeforeDeploy = req.Backup;
    if (req.Rollback != null) res.Options.GenerateRollback = req.Rollback.Value;
    var job = jm.Start("schema-deploy", async (job, ct) =>
    {
        var ids = new HashSet<string>(req.Ids ?? res.Items.Where(i => i.Status != DiffStatus.Identical).Select(i => i.Id));
        if (res.Options.IncludeDependencies) ids.UnionWith(SchemaComparer.ExpandSelection(res, ids).Keys);
        switch (specs.Tgt?.Kind)
        {
            case "scripts":
                foreach (var l in ScriptFolder.Deploy(res, ids, specs.Tgt.Path)) job.Log("  " + l);
                return new { mode = "scripts", folder = specs.Tgt.Path };
            case "db":
                if (!req.Force) await Drift.CheckSchemaAsync(res, ids, specs.Tgt.Conn, job, ct);
                string path = req.File != null ? Path.Combine(outDir, Path.GetFileName(req.File)) : null;
                if (path == null || !File.Exists(path))
                {
                    path = NewFile("schema_sync", res.Target.Database);
                    File.WriteAllText(path, SchemaComparer.GenerateScript(res, ids), new UTF8Encoding(true));
                }
                string rollback = null, backup = null;
                if (res.Options.GenerateRollback)
                {
                    var rb = NewFile("rollback_schema", res.Target.Database);
                    File.WriteAllText(rb, DeploySafety.SchemaRollback(res, ids), new UTF8Encoding(true));
                    rollback = Path.GetFileName(rb);
                    job.Log($"Đã sinh script rollback cấu trúc: {rollback}");
                }
                backup = await DeploySafety.BackupAsync(res.Options.BackupBeforeDeploy, specs.Tgt.Conn, snapDir, job, ct);
                job.Log($"Triển khai {Path.GetFileName(path)} lên {specs.Tgt.Display()}");
                var rows = await ScriptExecutor.ExecuteFileAsync(specs.Tgt.Conn, path, req.UseTransaction, job, ct);
                return new { mode = "db", file = Path.GetFileName(path), rows, rollback, backup };
            default:
                throw new Exception("Target là snapshot – không thể triển khai. Hãy lưu script và chạy trên database thật.");
        }
    });
    return Results.Ok(new { jobId = job.Id });
});

app.MapGet("/api/schema/report/{compareId}", (string compareId, string format, bool? identical, SessionStore st) =>
{
    if (!st.Schema.TryGetValue(compareId, out var res)) return Results.NotFound();
    var baseName = $"schema_report_{Safe(res.Source.Database)}_vs_{Safe(res.Target.Database)}_{DateTime.Now:yyyyMMdd_HHmm}";
    if (format == "xlsx")
        return Results.File(Reports.SchemaXlsx(res), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", baseName + ".xlsx");
    return Results.File(Encoding.UTF8.GetBytes(Reports.SchemaHtml(res, identical ?? false)), "text/html", baseName + ".html");
});

// ------------------------------------------------------------------ Execute (script đã sinh)
app.MapPost("/api/execute", (ExecuteRequest req, JobManager jm, SessionStore st) =>
{
    var path = Path.Combine(outDir, Path.GetFileName(req.File ?? ""));
    if (!File.Exists(path)) return Results.BadRequest(new { error = "Không tìm thấy file script." });
    ConnInfo target = req.Target;
    if (target == null && req.CompareId != null)
    {
        if (st.SchemaSpecs.TryGetValue(req.CompareId, out var c)) target = LiveConn(c.Tgt);
        else if (st.Data.TryGetValue(req.CompareId, out var d)) target = d.Target;
    }
    if (target == null) return Results.BadRequest(new { error = "Target không phải database live – chỉ có thể lưu script." });
    var job = jm.Start("execute", async (job, ct) =>
    {
        if (!req.Force && req.CompareId != null && st.Schema.TryGetValue(req.CompareId, out var sres)) await Drift.CheckSchemaAsync(sres, null, target, job, ct);
        job.Log($"Thực thi {Path.GetFileName(path)} trên {target.Display()}");
        var rows = await ScriptExecutor.ExecuteFileAsync(target, path, req.UseTransaction, job, ct);
        return new { rows };
    });
    return Results.Ok(new { jobId = job.Id });
});

// ------------------------------------------------------------------ Data
app.MapPost("/api/data/compare", (DataCompareRequest req, JobManager jm, SessionStore st) =>
{
    if (LiveConn(req.Source) == null || LiveConn(req.Target) == null)
        return Results.BadRequest(new { error = "So sánh dữ liệu cần cả Source và Target là database live." });
    var job = jm.Start("data-compare", async (job, ct) =>
    {
        var res = await DataComparer.CompareAsync(req.Source.Conn, req.Target.Conn, req.Options ?? new DataCompareOptions(), job, ct);
        st.Add(res);
        return DataPayload(res);
    });
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/data/recompare", (DataRecompareRequest req, JobManager jm, SessionStore st) =>
{
    if (!st.Data.TryGetValue(req.CompareId ?? "", out var res)) return Results.BadRequest(new { error = "Phiên so sánh không còn – hãy so sánh lại." });
    res.Options.CustomKeys ??= new(StringComparer.OrdinalIgnoreCase);
    if (req.KeyColumns?.Count > 0) res.Options.CustomKeys[req.Table] = req.KeyColumns; else res.Options.CustomKeys.Remove(req.Table);
    if (req.RowFilter != null)
    {
        res.Options.RowFilters = new(res.Options.RowFilters ?? new(), StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(req.RowFilter)) res.Options.RowFilters.Remove(req.Table); else res.Options.RowFilters[req.Table] = req.RowFilter.Trim();
    }
    var job = jm.Start("data-recompare", async (job, ct) =>
    {
        var t = await DataComparer.CompareTableAsync(res, req.Table, job, ct);
        lock (res.Tables)
        {
            var i = res.Tables.FindIndex(x => string.Equals(x.Key, req.Table, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) { res.Tables[i].Store?.Dispose(); res.Tables[i] = t; } else res.Tables.Add(t);
        }
        return t;
    });
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/data/rows", async (DataRowsRequest req, SessionStore st) =>
{
    if (!st.Data.TryGetValue(req.CompareId ?? "", out var res)) return Results.BadRequest(new { error = "Phiên so sánh không còn – hãy so sánh lại." });
    try { return Results.Ok(await DataComparer.PageRowsAsync(res, req.Table, req.Kind ?? "update", req.Q, req.Offset, req.Limit <= 0 ? 100 : req.Limit, CancellationToken.None)); }
    catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
});

app.MapPost("/api/data/script", (DataScriptRequest req, JobManager jm, SessionStore st) =>
{
    if (!st.Data.TryGetValue(req.CompareId ?? "", out var res)) return Results.BadRequest(new { error = "Phiên so sánh không còn – hãy so sánh lại." });
    ApplyOverrides(res, req);
    var job = jm.Start("data-script", async (job, ct) =>
    {
        var rb = res.Options.GenerateRollback ? NewFile("rollback_data", res.TargetModel.Database) : null;
        var path = await DataComparer.GenerateScriptAsync(res, req.Tables, NewFile("data_sync", res.TargetModel.Database), job, ct, rb);
        if (rb != null) job.Log($"Script rollback dữ liệu: {Path.GetFileName(rb)}");
        return FileInfoResult(path, 200_000);
    });
    return Results.Ok(new { jobId = job.Id });
});

app.MapPost("/api/data/apply", (DataScriptRequest req, JobManager jm, SessionStore st) =>
{
    if (!st.Data.TryGetValue(req.CompareId ?? "", out var res)) return Results.BadRequest(new { error = "Phiên so sánh không còn – hãy so sánh lại." });
    ApplyOverrides(res, req);
    var job = jm.Start("data-apply", async (job, ct) =>
    {
        var rb = res.Options.GenerateRollback ? NewFile("rollback_data", res.TargetModel.Database) : null;
        var path = NewFile("data_sync", res.TargetModel.Database);
        job.Log($"Chế độ: {(res.Options.ApplyMode == "script" ? "script" : "SqlBulkCopy cho INSERT")}{(rb != null ? " · có sinh script rollback" : "")}");
        var rows = await DataComparer.ApplyAsync(res, req.Tables, path, rb, req.UseTransaction, job, ct, req.Force);
        if (rb != null) job.Log($"Script rollback dữ liệu: {Path.GetFileName(rb)}");
        return new { file = Path.GetFileName(path), rows, rollback = rb == null ? null : Path.GetFileName(rb) };
    });
    return Results.Ok(new { jobId = job.Id });
});

app.MapGet("/api/data/report/{compareId}", (string compareId, string format, SessionStore st) =>
{
    if (!st.Data.TryGetValue(compareId, out var res)) return Results.NotFound();
    var baseName = $"data_report_{Safe(res.SourceModel.Database)}_vs_{Safe(res.TargetModel.Database)}_{DateTime.Now:yyyyMMdd_HHmm}";
    if (format == "xlsx")
        return Results.File(Reports.DataXlsx(res), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", baseName + ".xlsx");
    return Results.File(Encoding.UTF8.GetBytes(Reports.DataHtml(res)), "text/html", baseName + ".html");
});

static void ApplyOverrides(DataCompareResult res, DataScriptRequest req)
{
    if (req.Options == null) return;
    var o = res.Options;
    o.DisableTriggers = req.Options.DisableTriggers;
    o.DisableForeignKeys = req.Options.DisableForeignKeys;
    o.ReseedIdentity = req.Options.ReseedIdentity;
    o.SyncInserts = req.Options.SyncInserts;
    o.SyncUpdates = req.Options.SyncUpdates;
    o.SyncDeletes = req.Options.SyncDeletes;
    if (req.Options.BatchSize > 0) o.BatchSize = req.Options.BatchSize;
    if (!string.IsNullOrEmpty(req.Options.ApplyMode)) o.ApplyMode = req.Options.ApplyMode;
    if (req.Options.BulkBatchSize > 0) o.BulkBatchSize = req.Options.BulkBatchSize;
    o.GenerateRollback = req.Options.GenerateRollback;
    o.RowSelections = req.Options.RowSelections ?? new();
}

// ------------------------------------------------------------------ Projects
app.MapGet("/api/projects", (ProjectStore ps) => Results.Ok(ps.List()));
app.MapGet("/api/projects/{name}", (string name, ProjectStore ps) => ps.Load(name) is { } p ? Results.Ok(p) : Results.NotFound());
app.MapPost("/api/projects", (Project p, ProjectStore ps) =>
{
    try { ps.Save(p); return Results.Ok(new { ok = true }); }
    catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
});
app.MapDelete("/api/projects/{name}", (string name, ProjectStore ps) => { ps.Delete(name); return Results.Ok(); });

// ------------------------------------------------------------------ Files
app.MapGet("/api/files/{name}", (string name) =>
{
    var path = Path.Combine(outDir, Path.GetFileName(name));
    return File.Exists(path) ? Results.File(path, "application/sql", Path.GetFileName(path)) : Results.NotFound();
});

DiffStore.Cleanup(all: false);
app.Lifetime.ApplicationStopped.Register(() => DiffStore.Cleanup(all: true));
app.Lifetime.ApplicationStarted.Register(() =>
{
    var url = app.Urls.FirstOrDefault() ?? "http://localhost:5080";
    Console.WriteLine($"\n  SqlSync đang chạy tại: {url}\n  Script/snapshot/project lưu ở: {outDir}\n  Nhấn Ctrl+C để dừng.\n");
    if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("SQLSYNC_NO_BROWSER") == null)
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
});

app.Run();

record TablesRequest(SourceSpec Source, SourceSpec Target);
record SchemaCompareRequest(SourceSpec Source, SourceSpec Target, CompareOptions Options);
record SchemaScriptRequest(string CompareId, List<string> Ids);
record DeployRequest(string CompareId, List<string> Ids, string File, bool UseTransaction = true, string Backup = null, bool? Rollback = null, bool Force = false);
record ExecuteRequest(string File, string CompareId, ConnInfo Target, bool UseTransaction = true, bool Force = false);
record DataCompareRequest(SourceSpec Source, SourceSpec Target, DataCompareOptions Options);
record DataRecompareRequest(string CompareId, string Table, List<string> KeyColumns, string RowFilter = null);
record DataRowsRequest(string CompareId, string Table, string Kind, string Q, int Offset, int Limit);
record DataScriptRequest(string CompareId, List<string> Tables, DataCompareOptions Options, bool UseTransaction = true, bool Force = false);
record SnapshotRequest(SourceSpec Source, string Path);
record ExportRequest(SourceSpec Source, string Folder, bool Clean);
