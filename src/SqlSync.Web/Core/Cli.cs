using System.Text;
using System.Text.Json;

namespace SqlSync.Core;

/// <summary>Chế độ dòng lệnh: so sánh, đồng bộ, snapshot, xuất script, lịch sử, rollback. Dùng cho lịch chạy tự động và CI.</summary>
public static class Cli
{
    const int Same = 0, Differ = 1, Failed = 2, Blocked = 3;

    const string Help = """
        SqlSync – so sánh và đồng bộ database SQL Server

        Cách dùng: SqlSync <lệnh> [tùy chọn]      (không có lệnh: mở giao diện web)

        Lệnh
          compare    So sánh, không ghi gì
          sync       So sánh rồi đồng bộ Target theo Source (cần --yes để ghi)
          snapshot   Lưu cấu trúc của --source vào file --out
          export     Xuất --source ra thư mục script --out
          history    Xem các lần đã đồng bộ
          rollback   Hoàn tác một lần đồng bộ: --id <mã> --target <kết nối>

        Nguồn
          --source, --target   Connection string, file .snp.json, thư mục script,
                               hoặc env:TEN_BIEN để đọc từ biến môi trường (nên dùng, tránh lộ mật khẩu)
          --project <tên>      Lấy Source, Target và tùy chọn từ project đã lưu
          --shadow <kết nối>   SQL Server để dựng shadow database khi dùng thư mục script

        Phạm vi
          --schema | --data    Chỉ cấu trúc hoặc chỉ dữ liệu (mặc định: cả hai)
          --tables a,b         Chỉ các bảng này          --exclude p1,p2   Bỏ qua theo wildcard
          --where "bảng=điều kiện"        Lọc dòng (lặp lại được)
          --rule "*.UpdatedAt = ignore"   Quy tắc cột (lặp lại được)
          --options <file.json>           { "schema": {…}, "data": {…} } như trong API

        Khi đồng bộ
          --yes                Cho phép ghi vào Target
          --allow-data-loss    Chạy cả khi có cảnh báo nghiêm trọng (DROP bảng có dữ liệu…)
          --no-delete          Không xóa dòng thừa ở Target
          --backup <kiểu>      snapshot (mặc định) | full | none
          --ack <tên>          Xác nhận môi trường được bảo vệ
          --force              Ghi cả khi Target vừa thay đổi sau lúc so sánh

        Khác
          --report <file>      Ghi báo cáo .html, .xlsx hoặc .json
          --out <đường dẫn>    File snapshot hoặc thư mục xuất
          --quiet              Chỉ in kết quả           --lang vi|en

        Mã thoát: 0 giống nhau hoặc thành công · 1 có khác biệt · 2 lỗi · 3 bị chặn vì lý do an toàn
        """;

    static readonly HashSet<string> Flags = new() { "schema", "data", "yes", "allow-data-loss", "no-delete", "force", "quiet", "help" };
    static readonly HashSet<string> Values = new() { "source", "target", "project", "shadow", "tables", "exclude", "where", "rule", "options", "backup", "ack", "report", "out", "id", "lang", "limit" };

    class Usage : Exception { public Usage(string m) : base(m) { } }

    public static async Task<int> RunAsync(string[] args, string outDir, string snapDir, ProjectStore projects)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Tr.UseCli(Environment.GetEnvironmentVariable("SQLSYNC_LANG") ?? (args.Contains("--lang=en") || Array.IndexOf(args, "--lang") is >= 0 and var li && args.ElementAtOrDefault(li + 1) == "en" ? "en" : null));   // để cả lỗi cú pháp cũng đúng ngôn ngữ
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        var ct = cts.Token;
        try
        {
            var a = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--")) throw new Usage($"Tham số không hiểu: {args[i]}");
                var k = args[i][2..]; string v = null;
                if (k.Contains('=')) { v = k[(k.IndexOf('=') + 1)..]; k = k[..k.IndexOf('=')]; }
                if (Flags.Contains(k)) v ??= "1";
                else if (!Values.Contains(k)) throw new Usage($"Tùy chọn không hiểu: --{k}");   // gõ sai --no-delete không được bị bỏ qua âm thầm
                else if (v == null) { if (i + 1 >= args.Length) throw new Usage($"--{k} cần có giá trị"); v = args[++i]; }
                if (!a.TryGetValue(k, out var l)) a[k] = l = new(); l.Add(v);
            }
            string Get(string k) => a.TryGetValue(k, out var l) ? l[^1] : null;
            bool Has(string k) => a.ContainsKey(k);
            Tr.UseCli(Get("lang") ?? Environment.GetEnvironmentVariable("SQLSYNC_LANG"));
            void Say(string s = "") => Console.WriteLine(Tr.T(s));
            var job = new Job { Kind = "cli", OnLog = Has("quiet") ? null : l => Console.Error.WriteLine("  " + Tr.T(l.TrimEnd())) };
            var op = new Operations(outDir, snapDir) { Via = "cli" };

            var cmd = args[0].ToLowerInvariant();
            if (cmd is "help" or "/?" || Has("help")) { Console.WriteLine(Tr.Block(Help)); return Same; }
            if (cmd is not ("compare" or "sync" or "snapshot" or "export" or "history" or "rollback")) throw new Usage($"Lệnh không hiểu: {args[0]}");

            Project prj = null;
            if (Get("project") is { } pn) prj = projects.Load(pn) ?? throw new Usage($"Không có project \"{pn}\"");
            SourceSpec Spec(string k, bool must = true)
            {
                var v = Get(k);
                if (v == null) { var ps = k == "source" ? prj?.Source : prj?.Target; return ps ?? (must ? throw new Usage($"Thiếu --{k}") : null); }
                if (v.StartsWith("env:", StringComparison.OrdinalIgnoreCase)) v = Environment.GetEnvironmentVariable(v[4..]) ?? throw new Usage($"Biến môi trường {v[4..]} chưa được đặt");
                if (v.EndsWith(".snp.json", StringComparison.OrdinalIgnoreCase)) return File.Exists(v) ? new SourceSpec { Kind = "snapshot", Path = Path.GetFullPath(v) } : throw new Usage($"Không tìm thấy file {v}");
                if (Directory.Exists(v)) return new SourceSpec { Kind = "scripts", Path = Path.GetFullPath(v), Conn = Get("shadow") is { } sh ? Conn(sh) : null };
                if (!v.Contains('=')) throw new Usage($"--{k}: không phải connection string, file .snp.json hay thư mục đang có");
                return new SourceSpec { Kind = "db", Conn = Conn(v) };
            }
            static ConnInfo Conn(string v)
            {
                if (v.StartsWith("env:", StringComparison.OrdinalIgnoreCase)) v = Environment.GetEnvironmentVariable(v[4..]) ?? throw new Usage($"Biến môi trường {v[4..]} chưa được đặt");
                try { _ = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(v); } catch (ArgumentException) { throw new Usage("Connection string không hợp lệ"); }   // không in lại: có thể chứa mật khẩu
                return new ConnInfo { ConnectionString = v };
            }

            switch (cmd)
            {
                case "history":
                {
                    var list = History.List(int.TryParse(Get("limit"), out var n) ? n : 20);
                    if (list.Count == 0) Say("Chưa có lần đồng bộ nào.");
                    foreach (var h in list) Say($"{h.Id}  {h.Time:yyyy-MM-dd HH:mm}  {h.Kind,-8} {h.Status,-5}  {h.Server} / {h.Database}  {h.Summary}{(h.RolledBackBy != null ? "  (đã hoàn tác)" : "")}");
                    return Same;
                }
                case "rollback":
                {
                    var id = Get("id") ?? throw new Usage("Thiếu --id");
                    var t = Spec("target"); if (t.Kind != "db") throw new Usage("--target phải là database");
                    if (!Has("yes")) { Say("Chưa ghi gì. Thêm --yes để hoàn tác."); return Blocked; }
                    await op.RollbackAsync(id, t.Conn, Get("ack"), job, ct); Say("✓ Đã hoàn tác"); return Same;
                }
                case "snapshot":
                {
                    var o = Get("out") ?? throw new Usage("Thiếu --out"); if (!o.EndsWith(".snp.json")) o += ".snp.json";
                    var m = await ModelLoader.LoadAsync(Spec("source"), null, job, ct); ModelLoader.SaveSnapshot(m, Path.GetFullPath(o)); Say($"✓ Đã lưu snapshot: {o}"); return Same;
                }
                case "export":
                {
                    var o = Get("out") ?? throw new Usage("Thiếu --out");
                    var m = await ModelLoader.LoadAsync(Spec("source"), null, job, ct); var n = ScriptFolder.Export(m, o, true); Say($"✓ Đã xuất {n} object ra {o}"); return Same;
                }
            }

            // ---------------------------------------------------------------- compare / sync
            var src = Spec("source"); var tgt = Spec("target");
            bool doSchema = Has("schema") || !Has("data"), doData = Has("data") || !Has("schema");
            if (doData && (src.Kind != "db" || tgt.Kind != "db")) { if (Has("data")) throw new Usage("So sánh dữ liệu cần cả Source và Target là database"); doData = false; }
            var so = prj?.SchemaOptions ?? new CompareOptions(); var dto = prj?.DataOptions ?? new DataCompareOptions();
            if (Get("options") is { } of)
            {
                var rootEl = JsonDocument.Parse(await File.ReadAllTextAsync(of, ct)).RootElement;
                var jo = new JsonSerializerOptions(ModelLoader.Json) { PropertyNameCaseInsensitive = true };
                if (rootEl.TryGetProperty("schema", out var e1)) so = e1.Deserialize<CompareOptions>(jo);
                if (rootEl.TryGetProperty("data", out var e2)) dto = e2.Deserialize<DataCompareOptions>(jo);
            }
            static List<string> Csv(string v) => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            so.Filter ??= new(); dto.Filter ??= new(); dto.RowFilters ??= new(); dto.ColumnRules ??= new();
            if (Get("tables") is { } tb) { so.Filter.Tables = Csv(tb); so.Filter.Types = new() { "Table" }; dto.Tables = Csv(tb); }
            if (Get("exclude") is { } ex) { so.Filter.Exclude.AddRange(Csv(ex)); dto.Filter.Exclude.AddRange(Csv(ex)); }
            foreach (var w in a.GetValueOrDefault("where") ?? new())
            {
                var i = w.IndexOf('='); if (i <= 0) throw new Usage("--where cần dạng \"dbo.Orders=OrderId > 100\"");
                dto.RowFilters[w[..i].Trim()] = w[(i + 1)..].Trim();
            }
            if (a.TryGetValue("rule", out var rules)) dto.ColumnRules.AddRange(rules);
            ColumnRule.ParseAll(dto.ColumnRules);
            if (Has("no-delete")) dto.SyncDeletes = false;
            if (Get("backup") is { } bk) so.BackupBeforeDeploy = bk is "snapshot" or "full" or "none" ? bk : throw new Usage("--backup: snapshot, full hoặc none");
            bool sync = cmd == "sync", write = sync && Has("yes");
            bool differs = false, blocked = false;
            var report = new Dictionary<string, object>();

            if (doSchema)
            {
                async Task<SchemaCompareResult> Cmp() => SchemaComparer.Compare(await ModelLoader.LoadAsync(src, tgt, job, ct), await ModelLoader.LoadAsync(tgt, src, job, ct), so);
                var r = await Cmp();
                var items = r.Items.Where(i => i.Status != DiffStatus.Identical).ToList();
                Say($"CẤU TRÚC  {r.Source.Label}  →  {r.Target.Label}");
                foreach (var i in items) Say($"  {SchemaReview.ActionOf(i.Status),-7}{i.Type,-11}{(i.Type == "Schema" ? i.Name : i.Schema + "." + i.Name)}");
                foreach (var n in r.Notices) Say($"  ⚠ {n.Object}: {n.Message}");
                Say(items.Count == 0 ? "  Giống nhau" : $"  {items.Count} đối tượng khác nhau");
                WriteReport(Get("report"), doData ? "schema" : null, () => Reports.SchemaHtml(r, false), () => Reports.SchemaXlsx(r));
                report["schema"] = items.Select(i => new { i.Type, i.Schema, i.Name, i.Status, i.Details });
                differs = items.Count > 0;
                if (sync && items.Count > 0)
                {
                    var rv = await SchemaReview.BuildAsync(r, null, tgt.Kind == "db" ? tgt.Conn : null, job, ct);
                    var high = rv.Warnings.Where(w => w.Level == "high").ToList();
                    foreach (var w in high) Say($"  NGHIÊM TRỌNG  {w.Object}: {w.Message}");
                    if (high.Count > 0 && !Has("allow-data-loss")) { Say("  Dừng: có cảnh báo nghiêm trọng. Kiểm tra lại, rồi thêm --allow-data-loss nếu chấp nhận."); blocked = true; }
                    else if (write)
                    {
                        var d = await op.DeploySchemaAsync(r, tgt, rv.FinalIds, null, true, Has("force"), Get("ack"), job, ct);
                        Say($"  ✓ Đã triển khai cấu trúc{(d.rollback != null ? $" · rollback: {d.rollback}" : "")}");
                        var left = (await Cmp()).Items.Count(i => i.Status != DiffStatus.Identical);
                        Say(left == 0 ? "  Kiểm tra lại: giống nhau" : $"  Kiểm tra lại: còn {left} đối tượng khác nhau"); differs = left > 0;
                    }
                }
            }
            if (doData && blocked) Say("DỮ LIỆU  bỏ qua vì cấu trúc chưa được đồng bộ");
            else if (doData)
            {
                using var r = await DataComparer.CompareAsync(src.Conn, tgt.Conn, dto, job, ct);
                Say($"DỮ LIỆU  {src.Display()}  →  {tgt.Display()}");
                foreach (var t in r.Tables.Where(t => t.Status != "Identical")) Say($"  {t.Key,-40} {(t.Status == "Different" ? $"INSERT {t.OnlyInSource:N0} · UPDATE {t.Different:N0} · DELETE {t.OnlyInTarget:N0}" : $"{t.Status}: {t.Message}")}");
                var bad = r.Tables.Where(t => t.Status is "Error" or "NoKey").ToList(); var diff = r.Tables.Where(t => t.Status == "Different").ToList();
                Say(diff.Count + bad.Count == 0 ? $"  Giống nhau ({r.Tables.Count} bảng)" : $"  {diff.Count} bảng khác nhau{(bad.Count > 0 ? $", {bad.Count} bảng không so sánh được" : "")}");
                WriteReport(Get("report"), doSchema ? "data" : null, () => Reports.DataHtml(r), () => Reports.DataXlsx(r));
                report["data"] = r.Tables.Select(t => new { t.Key, t.Status, t.Message, t.SourceRows, t.TargetRows, t.Different, t.OnlyInSource, t.OnlyInTarget });
                bool left = diff.Count > 0;
                if (write && diff.Count > 0)
                {
                    var d = await op.ApplyDataAsync(r, diff.Select(t => t.Key).ToList(), true, Has("force"), Get("ack"), job, ct);
                    Say($"  ✓ Đã đồng bộ {d.rows:N0} dòng{(d.rollback != null ? $" · rollback: {d.rollback}" : "")}");
                    using var again = await DataComparer.CompareAsync(src.Conn, tgt.Conn, dto, job, ct);
                    bool Rest(TableDataResult t) => t.Different + t.OnlyInSource > 0 || (dto.SyncDeletes && t.OnlyInTarget > 0);
                    var n = again.Tables.Count(Rest); left = n > 0;
                    Say(n == 0 ? "  Kiểm tra lại: giống nhau" : $"  Kiểm tra lại: còn {n} bảng khác nhau");
                }
                differs |= left;
                if (bad.Count > 0) { SaveJson(); return Failed; }
            }
            SaveJson();
            void SaveJson() { if (Get("report") is { } f && f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) File.WriteAllText(f, JsonSerializer.Serialize(report, ModelLoader.Json)); }
            if (blocked) return Blocked;
            if (sync && !write && differs) Say("Chưa ghi gì. Thêm --yes để đồng bộ.");
            return differs ? Differ : Same;
        }
        catch (Usage e) { Console.Error.WriteLine(Tr.T(e.Message)); Console.Error.WriteLine(Tr.T("Xem hướng dẫn: SqlSync help")); return Failed; }
        catch (JobException e) { Console.Error.WriteLine(Tr.T(e.Message)); return Blocked; }
        catch (OperationCanceledException) { Console.Error.WriteLine(Tr.T("Đã hủy.")); return Failed; }
        catch (Exception e) { Console.Error.WriteLine(Tr.T("LỖI: " + e.Message)); return Failed; }
    }

    /// <summary>Khi so cả cấu trúc và dữ liệu, mỗi phần một file: bao-cao.schema.html, bao-cao.data.html.</summary>
    static void WriteReport(string file, string part, Func<string> html, Func<byte[]> xlsx)
    {
        if (file == null) return;
        var ext = Path.GetExtension(file).ToLowerInvariant();
        var f = part == null ? file : Path.Combine(Path.GetDirectoryName(file) ?? "", $"{Path.GetFileNameWithoutExtension(file)}.{part}{ext}");
        if (ext == ".html") File.WriteAllText(f, Tr.Current?.Html(html()) ?? html(), new UTF8Encoding(false));
        else if (ext == ".xlsx") File.WriteAllBytes(f, Tr.Current?.Xlsx(xlsx()) ?? xlsx());
        else if (ext != ".json") throw new Exception("--report: đuôi file phải là .html, .xlsx hoặc .json");
    }
}
