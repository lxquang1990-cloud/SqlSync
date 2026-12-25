using System.Data;
using System.Diagnostics;
using System.Text;
using Microsoft.Data.SqlClient;

namespace SqlSync.Core;

public class DataCompareOptions
{
    /// <summary>Danh sách bảng (key "schema.name"); null = tất cả bảng có ở cả 2 bên.</summary>
    public List<string> Tables { get; set; }
    /// <summary>Khóa tùy chọn cho bảng không có PK/Unique: key -> danh sách cột.</summary>
    public Dictionary<string, List<string>> CustomKeys { get; set; }
    public bool DisableTriggers { get; set; } = true;
    public bool DisableForeignKeys { get; set; } = true;
    public bool ReseedIdentity { get; set; } = true;
    public bool SyncInserts { get; set; } = true;
    public bool SyncUpdates { get; set; } = true;
    public bool SyncDeletes { get; set; } = true;
    public int BatchSize { get; set; } = 500;
    /// <summary>Số dòng mẫu trả kèm kết quả (mặc định 0: xem dòng qua /api/data/rows).</summary>
    public int SampleRows { get; set; }
    /// <summary>bulk (mặc định: INSERT bằng SqlBulkCopy khi đồng bộ trực tiếp) | script</summary>
    public string ApplyMode { get; set; } = "bulk";
    public int BulkBatchSize { get; set; } = 5000;
    /// <summary>Sinh script rollback dữ liệu trước khi đồng bộ.</summary>
    public bool GenerateRollback { get; set; } = true;
    /// <summary>Điều kiện lọc dòng (WHERE) theo bảng – áp dụng cho cả Source và Target.</summary>
    public Dictionary<string, string> RowFilters { get; set; } = new();
    /// <summary>Chọn từng dòng khi đồng bộ: bảng -> loại (insert|update|delete) -> lựa chọn.</summary>
    public Dictionary<string, Dictionary<string, RowSel>> RowSelections { get; set; } = new();

    internal static T Get<T>(Dictionary<string, T> d, string key) where T : class =>
        d == null ? null : d.TryGetValue(key, out var v) ? v : d.FirstOrDefault(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Value;
    /// <summary>Quy tắc theo cột: "*.UpdatedAt = ignore", "dbo.Customers.Email = email". Xem ColumnRule.</summary>
    public List<string> ColumnRules { get; set; } = new();
    /// <summary>Bộ lọc bảng (dùng chung kiểu với so sánh cấu trúc).</summary>
    public ObjectFilter Filter { get; set; } = new();
}

/// <summary>Lựa chọn dòng: Base = mặc định chọn tất cả? Except = các dòng ngoại lệ (theo id khóa).</summary>
public class RowSel
{
    public bool Base { get; set; } = true;
    public List<string> Except { get; set; } = new();
}

public class RowSample
{
    public string Id { get; set; }
    public string Kind { get; set; } // insert | update | delete
    public string[] Source { get; set; }
    public string[] Target { get; set; }
    public int[] DiffCols { get; set; }
}

public class TableDataResult
{
    public string Key { get; set; }
    public string Schema { get; set; }
    public string Name { get; set; }
    public string Status { get; set; } // Identical | Different | NoKey | Error | Skipped
    public string Message { get; set; }
    public string RowFilter { get; set; }
    public bool CanSelectRows { get; set; }
    /// <summary>Dấu vân tay của toàn bộ thay đổi lúc so sánh: dùng để biết dữ liệu có đổi trước khi đồng bộ.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public ulong Fingerprint { get; set; }
    internal DiffStore Store;
    public List<string> Columns { get; set; } = new();
    public List<string> KeyColumns { get; set; } = new();
    public long SourceRows { get; set; }
    public long TargetRows { get; set; }
    public long Identical { get; set; }
    public long Different { get; set; }
    public long OnlyInSource { get; set; }
    public long OnlyInTarget { get; set; }
    public bool HashMode { get; set; }
    public double Seconds { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<RowSample> Samples { get; set; } = new();
    public bool HasChanges => OnlyInSource + OnlyInTarget + Different > 0;
}

public class DataCompareResult : IDisposable
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ConnInfo Source { get; set; }
    public ConnInfo Target { get; set; }
    public DataCompareOptions Options { get; set; }
    public List<TableDataResult> Tables { get; set; } = new();
    internal DbModel SourceModel;
    internal DbModel TargetModel;
    /// <summary>Xóa file tạm của các bảng.</summary>
    public void Dispose() { lock (Tables) foreach (var t in Tables) t.Store?.Dispose(); }
}

internal interface IRowSink
{
    void Reset();
    void Insert(object[] src);
    void Update(object[] src, object[] tgt, int[] diffCols);
    void Delete(object[] tgt);
    void Same();
}

internal class TableSpec
{
    public TableDef S, T;
    public List<ColumnDef> Cols = new();   // cột source (thứ tự trong SELECT)
    public List<ColumnDef> TCols = new();  // cột target tương ứng
    public int[] KeyIdx;
    /// <summary>Bảng không có khóa: so sánh toàn dòng (multiset), đồng bộ bằng xóa & chèn lại toàn bộ.</summary>
    public bool FullRow;
    public string Error;
    public List<string> Warnings = new();
    public string FullName => T.FullName;

    static string Sel(ColumnDef c) => c.IsClrType ? $"CAST({Ddl.Q(c.Name)} AS varbinary(max)) AS {Ddl.Q(c.Name)}"
        : c.TypeName == "xml" ? $"CAST({Ddl.Q(c.Name)} AS nvarchar(max)) AS {Ddl.Q(c.Name)}" : Ddl.Q(c.Name);

    public string Query(bool source, bool ordered)
    {
        var cols = source ? Cols : TCols;
        var t = source ? S : T;
        var sql = $"SELECT {string.Join(", ", cols.Select(Sel))} FROM {t.FullName} WITH (NOLOCK)";
        if (!string.IsNullOrWhiteSpace(Where)) sql += $" WHERE ({Where})";
        if (ordered)
            sql += " ORDER BY " + string.Join(", ", KeyIdx.Select(i => Ddl.Q(cols[i].Name) + (cols[i].IsString ? " COLLATE Latin1_General_100_BIN2" : "")));
        return sql;
    }

    public string Where;
    /// <summary>Khóa do người dùng chọn: không chắc là duy nhất.</summary>
    public bool CustomKey;
    /// <summary>Cột được bỏ qua khi so sánh và khi UPDATE (vẫn có trong INSERT).</summary>
    public bool[] Ignored;
    Func<object, object>[] _mask;
    bool[] _bigS, _bigT;
    /// <summary>Các cột tham gia so sánh.</summary>
    public int[] CmpIdx => _cmp ??= Enumerable.Range(0, Cols.Count).Where(i => Ignored == null || !Ignored[i]).ToArray();
    int[] _cmp;
    static bool Big(ColumnDef c) => c.TypeName is "decimal" or "numeric" && c.Precision > 28;   // System.Decimal chỉ chứa được 28 chữ số

    public object[] Read(SqlDataReader r, bool source)
    {
        var big = source ? _bigS ??= Cols.Select(Big).ToArray() : _bigT ??= TCols.Select(Big).ToArray();
        var v = new object[Cols.Count];
        for (int i = 0; i < v.Length; i++)
        {
            v[i] = r.IsDBNull(i) ? null : big[i] ? r.GetSqlDecimal(i) : r.GetValue(i);
            if (source && _mask?[i] != null) v[i] = _mask[i](v[i]);
        }
        return v;
    }

    public string RowId(object[] row) => SqlValue.KeyString(row, KeyIdx);

    public static TableSpec Build(TableDef s, TableDef t, DataCompareOptions o)
    {
        var sp = new TableSpec { S = s, T = t, Where = DataCompareOptions.Get(o.RowFilters, s.Key) };
        foreach (var sc in s.Columns.OrderBy(c => c.Ordinal))
        {
            var tc = t.Col(sc.Name);
            if (sc.IsComputed || sc.IsRowVersion || sc.GeneratedAlways > 0) continue;
            if (tc == null) { sp.Warnings.Add($"Cột {sc.Name} chỉ có ở Source – bỏ qua (hãy đồng bộ cấu trúc trước)"); continue; }
            if (tc.IsComputed || tc.IsRowVersion || tc.GeneratedAlways > 0) continue;
            if (sc.IsEncrypted || tc.IsEncrypted) { sp.Warnings.Add($"Cột {sc.Name} dùng Always Encrypted – bỏ qua"); continue; }
            if (sc.MaskBlocked || tc.MaskBlocked)
            {   // đọc ra giá trị giả: so sánh sai, và chép sang sẽ ghi đè dữ liệu thật
                sp.Error = $"Cột {sc.Name} bị data masking và tài khoản {(sc.MaskBlocked ? "Source" : "Target")} không có quyền UNMASK – chỉ đọc được giá trị đã che. Cấp quyền UNMASK hoặc dùng tài khoản khác.";
                return sp;
            }
            if (Ddl.TypeOf(sc) != Ddl.TypeOf(tc)) sp.Warnings.Add($"Cột {sc.Name} khác kiểu: {Ddl.TypeOf(sc)} ↔ {Ddl.TypeOf(tc)}");
            if (sc.TypeName is "text" or "ntext" or "image") { }
            sp.Cols.Add(sc); sp.TCols.Add(tc);
        }
        if (s.HasRowSecurity || t.HasRowSecurity) sp.Warnings.Add($"Bảng ở {(s.HasRowSecurity ? t.HasRowSecurity ? "cả hai bên" : "Source" : "Target")} có row-level security: tài khoản có thể chỉ thấy một phần dòng, DELETE / INSERT có thể sai.");
        if (t.IsTemporal) sp.Warnings.Add("Bảng temporal: chỉ đồng bộ dữ liệu hiện tại. Lịch sử của Source không được chép; Target tự ghi lịch sử cho lần đồng bộ này.");
        foreach (var tc in t.Columns.Where(c => s.Col(c.Name) == null && !c.IsComputed && !c.IsRowVersion && c.GeneratedAlways == 0))
            sp.Warnings.Add($"Cột {tc.Name} chỉ có ở Target – bỏ qua");

        var rules = ColumnRule.ParseAll(o.ColumnRules);
        for (int i = 0; i < sp.Cols.Count && rules.Count > 0; i++)
        {
            var rule = rules.FirstOrDefault(r => r.Match(s, sp.Cols[i].Name));
            if (rule == null) continue;
            if (rule.Action == "ignore") { (sp.Ignored ??= new bool[sp.Cols.Count])[i] = true; sp.Warnings.Add($"Cột {sp.Cols[i].Name}: bỏ qua theo quy tắc cột"); continue; }
            (sp._mask ??= new Func<object, object>[sp.Cols.Count])[i] = rule.Build(sp.Cols[i], sp.TCols[i], out var err);
            if (err != null) { sp.Error = $"Quy tắc cột {sp.Cols[i].Name} = {rule.Action}: {err}"; return sp; }   // không được âm thầm chép dữ liệu chưa che
            sp.Warnings.Add($"Cột {sp.Cols[i].Name}: giá trị của Source được che ({rule.Action})");
        }

        List<string> key = null;
        if (o.CustomKeys != null && o.CustomKeys.TryGetValue(s.Key, out var ck) && ck?.Count > 0) { key = ck; sp.CustomKey = true; }
        else if (s.PrimaryKey != null) key = s.PrimaryKey.KeyColumns.Select(k => k.Name).ToList();
        else
        {
            var uq = s.Indexes.Where(i => i.IsUnique && string.IsNullOrEmpty(i.Filter) && !i.IsColumnstore)
                .OrderBy(i => i.KeyColumns.Any(k => s.Col(k.Name)?.Nullable == true) ? 1 : 0).ThenBy(i => i.KeyColumns.Count).FirstOrDefault();
            if (uq != null) key = uq.KeyColumns.Select(k => k.Name).ToList();
        }
        if (key == null)
        {
            if (sp.Cols.Count == 0) { sp.Error = "Không có cột nào để so sánh"; return sp; }
            sp.FullRow = true;
            sp.KeyIdx = sp.CmpIdx;
            sp.Warnings.Add("Không có PK/Unique: so sánh toàn dòng; nếu khác sẽ đồng bộ bằng cách XÓA & CHÈN LẠI toàn bộ bảng (có thể chọn cột khóa để so sánh chi tiết).");
            return sp;
        }
        var idx = new List<int>();
        foreach (var k in key)
        {
            int i = sp.Cols.FindIndex(c => string.Equals(c.Name, k, StringComparison.OrdinalIgnoreCase));
            if (i < 0) { sp.Error = $"Cột khóa {k} không có ở cả 2 bên"; return sp; }
            if (sp.Cols[i].IsLob || sp.Cols[i].TypeName is "text" or "ntext" or "image" or "xml") { sp.Error = $"Cột khóa {k} có kiểu LOB – không dùng làm khóa được"; return sp; }
            if (sp.Ignored?[i] == true || sp._mask?[i] != null) { sp.Error = $"Cột khóa {k} không thể áp dụng quy tắc cột"; return sp; }
            idx.Add(i);
        }
        sp.KeyIdx = idx.ToArray();
        return sp;
    }
}

internal class OrderViolationException : Exception { public OrderViolationException(string m) : base(m) { } }

public static class DataComparer
{
    public static async Task<DataCompareResult> CompareAsync(ConnInfo src, ConnInfo tgt, DataCompareOptions o, Job job, CancellationToken ct)
    {
        var res = new DataCompareResult { Source = src, Target = tgt, Options = o };
        res.SourceModel = await SchemaReader.ReadAsync(src, ct, job.Log);
        res.TargetModel = await SchemaReader.ReadAsync(tgt, ct, job.Log);
        var keys = (o.Tables?.Count > 0 ? o.Tables : res.SourceModel.Tables.Keys.Where(res.TargetModel.Tables.ContainsKey).ToList())
            .Where(k => o.Filter == null || !res.SourceModel.Tables.TryGetValue(k, out var tt) || o.Filter.Match("Table", tt.Schema, tt.Name))
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

        int n = 0;
        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            job.Progress = (double)n++ / Math.Max(1, keys.Count);
            job.Message = $"So sánh dữ liệu {key} ({n}/{keys.Count})";
            res.Tables.Add(await CompareTableAsync(res, key, job, ct));
        }
        job.Progress = 1;
        return res;
    }

    public static async Task<TableDataResult> CompareTableAsync(DataCompareResult res, string key, Job job, CancellationToken ct)
    {
        var o = res.Options; var src = res.Source; var tgt = res.Target;
        res.SourceModel.Tables.TryGetValue(key, out var s); res.TargetModel.Tables.TryGetValue(key, out var t);
        var r = new TableDataResult { Key = key, Schema = (s ?? t)?.Schema, Name = (s ?? t)?.Name };
        if (s == null || t == null) { r.Status = "Skipped"; r.Message = "Bảng không có ở cả 2 bên – đồng bộ cấu trúc trước"; return r; }
        var sw = Stopwatch.StartNew();
        var sp = TableSpec.Build(s, t, o);
        r.Columns = sp.Cols.Select(c => c.Name).ToList();
        r.KeyColumns = sp.FullRow ? new() : sp.KeyIdx?.Select(i => sp.Cols[i].Name).ToList() ?? new();
        r.RowFilter = sp.Where; r.CanSelectRows = sp.Error == null && !sp.FullRow;
        r.Warnings.AddRange(sp.Warnings);
        if (sp.Error != null) { r.Status = "NoKey"; r.Message = sp.Error; r.SourceRows = s.RowCount; r.TargetRows = t.RowCount; return r; }
        r.Store = new DiffStore();
        var sink = new TeeSink(new List<IRowSink> { new StatsSink(r, o.SampleRows, sp), r.Store });
        try
        {
            r.HashMode = await RunAsync(src, tgt, sp, sink, ct);
            r.Store.Complete();
            r.Status = r.HasChanges ? "Different" : "Identical";
            if (r.HashMode && !sp.FullRow) r.Warnings.Add("Thứ tự khóa giữa 2 server không khớp (collation) – đã dùng chế độ so sánh hash (tốn RAM hơn).");
        }
        catch (OperationCanceledException) { r.Store.Dispose(); throw; }
        catch (Exception ex) { r.Store.Dispose(); r.Store = null; r.Status = "Error"; r.Message = ex.Message; job.Log($"  Lỗi {key}: {ex.Message}"); }
        r.Seconds = Math.Round(sw.Elapsed.TotalSeconds, 2);
        job.Log($"  {key}: S={r.SourceRows:N0} T={r.TargetRows:N0} | khác={r.Different:N0} +{r.OnlyInSource:N0} -{r.OnlyInTarget:N0} ({r.Seconds}s)");
        return r;
    }

    /// <summary>Chạy so sánh merge-join; nếu thứ tự không khớp thì fallback hash. Trả về true nếu dùng hash.</summary>
    internal static async Task<bool> RunAsync(ConnInfo src, ConnInfo tgt, TableSpec sp, IRowSink sink, CancellationToken ct)
    {
        if (sp.FullRow) { await FullRowAsync(src, tgt, sp, sink, ct); return true; }
        try { await MergeAsync(src, tgt, sp, sink, ct); return false; }
        catch (OrderViolationException)
        {
            sink.Reset();
            await HashAsync(src, tgt, sp, sink, ct);
            return true;
        }
    }

    static int CompareKeys(object[] a, object[] b, int[] keyIdx)
    {
        foreach (var i in keyIdx) { int c = SqlValue.CompareKey(a[i], b[i]); if (c != 0) return c; }
        return 0;
    }

    static int[] DiffCols(object[] a, object[] b, TableSpec sp)
    {
        List<int> d = null;
        foreach (var i in sp.CmpIdx)
            if (!SqlValue.ValueEquals(a[i], b[i])) (d ??= new()).Add(i);
        return d?.ToArray();
    }

    /// <summary>Hai dòng cùng khóa. Khóa chỉ khác khoảng trắng cuối: SQL coi là bằng nhau nên phải xóa rồi chèn lại mới đổi được.</summary>
    static void Pair(object[] s, object[] t, TableSpec sp, IRowSink sink)
    {
        foreach (var i in sp.KeyIdx)
            if (s[i] is string a && t[i] is string b && a != b) { sink.Delete(t); sink.Insert(s); return; }
        var d = DiffCols(s, t, sp);
        if (d == null) sink.Same(); else sink.Update(s, t, d);
    }

    static async Task<(SqlConnection, SqlDataReader)> OpenReader(ConnInfo ci, string sql, CancellationToken ct)
    {
        var cn = new SqlConnection(ci.Build());
        await cn.OpenAsync(ct);
        var cmd = new SqlCommand(sql, cn) { CommandTimeout = 0 };
        var r = await cmd.ExecuteReaderAsync(System.Data.CommandBehavior.Default, ct);
        return (cn, r);
    }

    static async Task MergeAsync(ConnInfo src, ConnInfo tgt, TableSpec sp, IRowSink sink, CancellationToken ct)
    {
        var (cs, rs) = await OpenReader(src, sp.Query(true, true), ct);
        var (ctn, rt) = await OpenReader(tgt, sp.Query(false, true), ct);
        try
        {
            var k = sp.KeyIdx;
            object[] s = await rs.ReadAsync(ct) ? sp.Read(rs, true) : null;
            object[] t = await rt.ReadAsync(ct) ? sp.Read(rt, false) : null;
            object[] ps = null, pt = null;
            while (s != null || t != null)
            {
                int c = s == null ? 1 : t == null ? -1 : CompareKeys(s, t, k);
                if (c <= 0)
                {
                    if (c < 0) sink.Insert(s);
                    else Pair(s, t, sp, sink);
                    ps = s; s = await rs.ReadAsync(ct) ? sp.Read(rs, true) : null;
                    if (s != null && CompareKeys(ps, s, k) >= 0) throw new OrderViolationException("source");
                }
                if (c >= 0)
                {
                    if (c > 0) sink.Delete(t);
                    pt = t; t = await rt.ReadAsync(ct) ? sp.Read(rt, false) : null;
                    if (t != null && CompareKeys(pt, t, k) >= 0) throw new OrderViolationException("target");
                }
            }
        }
        finally
        {
            try { cs.Close(); } catch { }
            try { ctn.Close(); } catch { }
            await rs.DisposeAsync(); await rt.DisposeAsync(); await cs.DisposeAsync(); await ctn.DisposeAsync();
        }
    }

    static async Task FullRowAsync(ConnInfo src, ConnInfo tgt, TableSpec sp, IRowSink sink, CancellationToken ct)
    {
        var k = sp.KeyIdx;
        var target = new Dictionary<string, List<object[]>>();
        var (ctn, rt) = await OpenReader(tgt, sp.Query(false, false), ct);
        await using (ctn) await using (rt)
            while (await rt.ReadAsync(ct))
            {
                var row = sp.Read(rt, false); var key = SqlValue.ExactString(row, k);
                if (!target.TryGetValue(key, out var l)) target[key] = l = new List<object[]>();
                l.Add(row);
            }
        var (cs, rs) = await OpenReader(src, sp.Query(true, false), ct);
        await using (cs) await using (rs)
            while (await rs.ReadAsync(ct))
            {
                var s = sp.Read(rs, true); var key = SqlValue.ExactString(s, k);
                if (target.TryGetValue(key, out var l) && l.Count > 0) { l.RemoveAt(l.Count - 1); sink.Same(); }
                else sink.Insert(s);
            }
        foreach (var l in target.Values) foreach (var t in l) sink.Delete(t);
    }

    static Exception DupKey(string side) => new($"Khóa so sánh không duy nhất ở {side}: có nhiều dòng trùng khóa. Hãy chọn cột khóa khác.");

    static async Task HashAsync(ConnInfo src, ConnInfo tgt, TableSpec sp, IRowSink sink, CancellationToken ct)
    {
        var k = sp.KeyIdx;
        var target = new Dictionary<string, object[]>();
        var (ctn, rt) = await OpenReader(tgt, sp.Query(false, false), ct);
        await using (ctn) await using (rt)
            while (await rt.ReadAsync(ct)) 
            {
                var row = sp.Read(rt, false);
                if (!target.TryAdd(SqlValue.KeyString(row, k), row)) throw DupKey("Target");
            }
        var seen = new HashSet<string>();
        var (cs, rs) = await OpenReader(src, sp.Query(true, false), ct);
        await using (cs) await using (rs)
            while (await rs.ReadAsync(ct))
            {
                var s = sp.Read(rs, true);
                var key = SqlValue.KeyString(s, k);
                if (!seen.Add(key)) throw DupKey("Source");
                if (target.Remove(key, out var t)) Pair(s, t, sp, sink);
                else sink.Insert(s);
            }
        foreach (var t in target.Values) sink.Delete(t);
    }

    // =========================================================================== SYNC ENGINE
    /// <summary>1 bảng đã được chuẩn bị: script DELETE/UPDATE(/INSERT) + file dòng cho bulk insert.</summary>
    class TableUnit
    {
        public TableSpec Spec;
        public string ChunkFile;   // script của bảng (không gồm header)
        public string BulkFile;    // dòng cần INSERT bằng SqlBulkCopy (null = không dùng bulk)
        public long BulkRows;
        public string UpdFile, DelFile; // set-based UPDATE / DELETE qua bảng tạm
        public long UpdRows, DelRows;
        public decimal? Reseed;
        public bool Partial;
        public long Ins, Upd, Del;
        public bool ReplaceAll;
    }

    static bool Bulkable(TableSpec sp) => sp.Cols.All(c => !c.IsClrType);

    /// <summary>Sinh script đồng bộ dữ liệu ra file (stream – không giữ toàn bộ trong RAM). rollbackPath: kèm script khôi phục.</summary>
    public static async Task<string> GenerateScriptAsync(DataCompareResult cmp, List<string> tables, string path, Job job, CancellationToken ct, string rollbackPath = null)
    {
        await RunEngineAsync(cmp, tables, path, rollbackPath, apply: false, useTx: false, job, ct);
        return path;
    }

    /// <summary>Đồng bộ trực tiếp: DELETE/UPDATE bằng script, INSERT bằng SqlBulkCopy (nếu ApplyMode = bulk), trong 1 transaction.</summary>
    public record Counts(long Ins, long Upd, long Del) { public long Total => Ins + Upd + Del; }

    public static async Task<Counts> ApplyAsync(DataCompareResult cmp, List<string> tables, string logPath, string rollbackPath, bool useTx, Job job, CancellationToken ct, bool force = false)
        => await RunEngineAsync(cmp, tables, logPath, rollbackPath, apply: true, useTx, job, ct, force);

    static async Task<Counts> RunEngineAsync(DataCompareResult cmp, List<string> tables, string path, string rollbackPath, bool apply, bool useTx, Job job, CancellationToken ct, bool force = false)
    {
        var o = cmp.Options;
        bool bulk = apply && !string.Equals(o.ApplyMode, "script", StringComparison.OrdinalIgnoreCase);
        var src = cmp.SourceModel; var tgt = cmp.TargetModel;
        var sel = (tables?.Count > 0 ? tables : cmp.Tables.Where(t => t.Status == "Different").Select(t => t.Key).ToList())
            .Where(k => src.Tables.ContainsKey(k) && tgt.Tables.ContainsKey(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        sel = OrderByFk(sel, src);
        var selSet = new HashSet<string>(sel, StringComparer.OrdinalIgnoreCase);
        var fks = o.DisableForeignKeys
            ? tgt.Tables.Values.SelectMany(t => t.ForeignKeys).Where(f => !f.IsDisabled && (selSet.Contains(f.TableKey) || selSet.Contains(f.RefKey))).ToList()
            : new List<ForeignKeyDef>();
        var trgs = o.DisableTriggers
            ? tgt.Modules.Values.Where(m => m.Type == "TR" && !m.IsDisabled && m.ParentKey != null && selSet.Contains(m.ParentKey)).ToList()
            : new List<ModuleDef>();
        string Header(string title) =>
            $"/*\n  SqlSync – {title}\n  Source : {src.ServerName} / {src.Database}\n  Target : {tgt.ServerName} / {tgt.Database}\n  Tạo lúc: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n  Bảng   : {sel.Count}\n" +
            (title.StartsWith("ROLLBACK") ? "  Chạy trên TARGET để đưa DỮ LIỆU các bảng trên về trạng thái TRƯỚC khi đồng bộ.\n" : "  Chạy trên TARGET. Nên đồng bộ CẤU TRÚC trước khi đồng bộ DỮ LIỆU.\n") +
            $"*/\nUSE {Ddl.Q(tgt.Database)};\nGO\nSET NOCOUNT ON;\nSET XACT_ABORT ON;\nSET ANSI_NULLS ON;\nSET QUOTED_IDENTIFIER ON;\nSET ANSI_WARNINGS ON;\nSET ARITHABORT ON;\nGO";
        string Disable() => fks.Count + trgs.Count == 0 ? "" : "\n-- Tạm tắt FOREIGN KEY / TRIGGER\n" +
            string.Concat(fks.Select(f => $"ALTER TABLE {Ddl.Q(f.Schema)}.{Ddl.Q(f.Table)} NOCHECK CONSTRAINT {Ddl.Q(f.Name)};\n")) +
            string.Concat(trgs.Select(t => $"DISABLE TRIGGER {t.FullName} ON {tgt.Tables[t.ParentKey].FullName};\n")) + "GO";
        string Enable() => fks.Count + trgs.Count == 0 ? "" : "\n-- Bật lại FOREIGN KEY (kiểm tra dữ liệu) / TRIGGER\n" +
            string.Concat(fks.Select(f => $"ALTER TABLE {Ddl.Q(f.Schema)}.{Ddl.Q(f.Table)} WITH {(f.IsNotTrusted ? "NOCHECK" : "CHECK")} CHECK CONSTRAINT {Ddl.Q(f.Name)};\n")) +
            string.Concat(trgs.Select(t => $"ENABLE TRIGGER {t.FullName} ON {tgt.Tables[t.ParentKey].FullName};\n")) + "GO";

        async Task<Dictionary<string, decimal?>> IdentAsync(ConnInfo ci)
        {
            var d = new Dictionary<string, decimal?>(StringComparer.OrdinalIgnoreCase);
            await using var cn = new SqlConnection(ci.Build());
            await cn.OpenAsync(ct);
            await SchemaReader.Q(cn, @"SELECT s.name, t.name, CAST(ic.last_value AS decimal(38,0))
                FROM sys.identity_columns ic JOIN sys.tables t ON t.object_id = ic.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
                WHERE ic.last_value IS NOT NULL", r => d[Keys.Of(r.GetString(0), r.GetString(1))] = r.GetDecimal(2), ct);
            return d;
        }
        var identSrc = o.ReseedIdentity ? await IdentAsync(cmp.Source) : new();
        var identTgt = o.ReseedIdentity && rollbackPath != null ? await IdentAsync(cmp.Target) : new();

        var tmpDir = Path.Combine(Path.GetDirectoryName(path)!, ".tmp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        StreamWriter rw = null;
        try
        {
            // ---------------- Pha 1: đọc & so sánh (chỉ đọc) -> chunk script + file bulk + script rollback
            if (rollbackPath != null)
            {
                rw = new StreamWriter(rollbackPath, false, new UTF8Encoding(true)) { NewLine = "\n" };
                await rw.WriteLineAsync(Header("ROLLBACK DATA SCRIPT")); await rw.WriteLineAsync(Disable());
            }
            var units = new List<TableUnit>();
            var drift = new List<object>();
            var oMain = Clone(o); if (bulk) { oMain.SyncInserts = false; oMain.SyncUpdates = false; oMain.SyncDeletes = false; }
            var oRb = Clone(o); oRb.SyncInserts = o.SyncDeletes; oRb.SyncDeletes = o.SyncInserts;
            int n = 0;
            foreach (var key in sel)
            {
                ct.ThrowIfCancellationRequested();
                job.Progress = (apply ? 0.5 : 1.0) * n++ / Math.Max(1, sel.Count);
                job.Message = $"Phân tích dữ liệu {key} ({n}/{sel.Count})";
                var sp = TableSpec.Build(src.Tables[key], tgt.Tables[key], o);
                var u = new TableUnit { Spec = sp, ChunkFile = Path.Combine(tmpDir, $"{n}.sql") };
                if (sp.Error != null) { File.WriteAllText(u.ChunkFile, $"\n-- BỎ QUA {key}: {sp.Error}\n"); units.Add(u); continue; }
                bool useBulk = bulk && Bulkable(sp);
                var now = new TableDataResult(); var stats = new StatsSink(now, 0, sp);
                using var main = new ScriptSink(sp, useBulk ? oMain : o, tmpDir);
                using var rb = rw != null ? new ScriptSink(sp, oRb, tmpDir) : null;
                RowFile bf = useBulk ? new RowFile(u.BulkFile = Path.Combine(tmpDir, $"{n}.rows")) : null;
                RowFile uf = useBulk && !sp.FullRow ? new RowFile(u.UpdFile = Path.Combine(tmpDir, $"{n}.upd")) : null;
                RowFile df = useBulk && !sp.FullRow ? new RowFile(u.DelFile = Path.Combine(tmpDir, $"{n}.del")) : null;
                try
                {
                    if (sp.FullRow)
                    {
                        await RunAsync(cmp.Source, cmp.Target, sp, stats, ct);
                        if (now.HasChanges)
                        {
                            main.ReplaceAll = true; u.ReplaceAll = true;
                            var (cs, rs) = await OpenReader(cmp.Source, sp.Query(true, false), ct);
                            await using (cs) await using (rs)
                                while (await rs.ReadAsync(ct)) { var row = sp.Read(rs, true); if (bf != null && o.SyncInserts) bf.Write(row); else main.Insert(row); }
                            if (rb != null)
                            {
                                rb.ReplaceAll = true;
                                var (ct2, rt) = await OpenReader(cmp.Target, sp.Query(false, false), ct);
                                await using (ct2) await using (rt)
                                    while (await rt.ReadAsync(ct)) rb.Insert(sp.Read(rt, false));
                            }
                        }
                    }
                    else
                    {
                        var sinks = new List<IRowSink> { main };
                        if (bf != null) sinks.Add(new BulkSink(sp, o, bf, uf, df));
                        if (rb != null) sinks.Add(new InverseSink(rb));
                        IRowSink tee = new TeeSink(sinks);
                        var rsel = DataCompareOptions.Get(o.RowSelections, key);
                        if (rsel != null && rsel.Count > 0) tee = new SelectionSink(sp, rsel, tee);
                        tee = new TeeSink(new List<IRowSink> { stats, tee });
                        await RunAsync(cmp.Source, cmp.Target, sp, tee, ct);
                    }
                }
                finally { bf?.Dispose(); uf?.Dispose(); df?.Dispose(); }
                var before = cmp.Tables.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
                if (before != null && before.Status is "Different" or "Identical" && before.Fingerprint != now.Fingerprint)
                {
                    string C(TableDataResult r) => $"~{r.Different:N0} +{r.OnlyInSource:N0} -{r.OnlyInTarget:N0}";
                    drift.Add(new { table = key, before = C(before), now = C(now) + (C(before) == C(now) ? " (nội dung dòng đã đổi)" : "") });
                    job.Log($"  ⚠ {key}: dữ liệu đã thay đổi sau lần so sánh ({C(before)} → {C(now)})");
                }
                identSrc.TryGetValue(key, out var rv);
                bool partial = !o.SyncInserts || !o.SyncDeletes || !string.IsNullOrWhiteSpace(sp.Where) || DataCompareOptions.Get(o.RowSelections, key)?.Count > 0;
                bool hasIdent = o.ReseedIdentity && sp.T.Columns.Any(c => c.IsIdentity);
                u.Reseed = hasIdent ? rv : null;
                u.BulkRows = bf?.Count ?? 0; u.UpdRows = uf?.Count ?? 0; u.DelRows = df?.Count ?? 0;
                u.Ins = main.Inserts + u.BulkRows; u.Upd = main.Updates + u.UpdRows; u.Del = main.Deletes + u.DelRows;
                await using (var cw = new StreamWriter(u.ChunkFile, false, new UTF8Encoding(false)) { NewLine = "\n" })
                {
                    // reseed chạy sau bulk insert -> không đưa vào chunk khi dùng bulk
                    bool setBased = u.BulkRows + u.UpdRows + u.DelRows > 0;
                    var changed = await main.FlushToAsync(cw, setBased || u.Reseed == null ? null : ReseedSql(sp, u.Reseed.Value, partial), ct);
                    if (setBased)
                        await cw.WriteLineAsync($"-- {sp.FullName}: set-based DELETE {u.DelRows:N0} · UPDATE {u.UpdRows:N0} · BULK INSERT {u.BulkRows:N0} dòng (SqlBulkCopy){(u.Reseed != null ? $", sau đó RESEED {u.Reseed}" : "")}");
                    if (changed == 0 && !setBased) u.Reseed = null;
                    u.Partial = partial;
                }
                if (rb != null)
                {
                    identTgt.TryGetValue(key, out var tv);
                    await rb.FlushToAsync(rw, hasIdent && (u.Ins + u.Upd + u.Del > 0 || u.ReplaceAll) && tv != null ? ReseedSql(sp, tv.Value, false) : null, ct);
                }
                job.Log($"  {key}: +{u.Ins:N0} ~{u.Upd:N0} -{u.Del:N0}{(u.BulkRows > 0 ? " (bulk)" : "")}");
                units.Add(u);
            }
            if (rw != null) { await rw.WriteLineAsync(Enable()); await rw.WriteLineAsync("\n-- Hoàn tất rollback"); await rw.FlushAsync(); rw.Dispose(); rw = null; }

            if (apply && drift.Count > 0 && !force)
            {
                try { if (rollbackPath != null) File.Delete(rollbackPath); } catch { }
                throw new JobException("drift", $"Dữ liệu của {drift.Count} bảng đã thay đổi sau lần so sánh. Chưa ghi gì vào Target. Hãy so sánh lại để xem thay đổi mới.", drift);
            }
            // ---------------- File script / nhật ký đầy đủ
            await using (var w = new StreamWriter(path, false, new UTF8Encoding(true)) { NewLine = "\n" })
            {
                await w.WriteLineAsync(Header(apply && bulk ? "DATA SYNC (đã áp dụng – INSERT bằng SqlBulkCopy)" : "DATA SYNC SCRIPT"));
                await w.WriteLineAsync(Disable());
                foreach (var u in units) await w.WriteAsync(await File.ReadAllTextAsync(u.ChunkFile, ct));
                await w.WriteLineAsync(Enable());
                await w.WriteLineAsync($"\n-- Hoàn tất: INSERT {units.Sum(u => u.Ins):N0}, UPDATE {units.Sum(u => u.Upd):N0}, DELETE {units.Sum(u => u.Del):N0}");
            }
            var counts = new Counts(units.Sum(u => u.Ins), units.Sum(u => u.Upd), units.Sum(u => u.Del));
            if (!apply) { job.Progress = 1; return counts; }

            // ---------------- Pha 2: áp dụng trên Target (1 kết nối, 1 transaction)
            await using var cn = new SqlConnection(cmp.Target.Build());
            cn.InfoMessage += (_, e) => { foreach (SqlError er in e.Errors) job.Log("  MSG: " + er.Message); };
            await cn.OpenAsync(ct);
            var tx = useTx ? (SqlTransaction)await cn.BeginTransactionAsync(ct) : null;
            job.Log($"Áp dụng lên {cn.DataSource}/{cn.Database}{(useTx ? " (transaction)" : "")}{(bulk ? " – INSERT bằng SqlBulkCopy" : "")}");
            try
            {
                async Task Exec(string sql) { using var rd = new StringReader(sql); await ScriptExecutor.ExecuteBatchesAsync(cn, tx, rd, job, ct); }
                await Exec("SET NOCOUNT ON; SET XACT_ABORT ON; SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;");
                if (tx != null)   // giữ khóa bảng đến khi commit: không ai chen thay đổi vào giữa lúc ghi
                    foreach (var u in units.Where(u => u.Spec.Error == null && (u.Ins + u.Upd + u.Del > 0 || u.ReplaceAll)))
                        await Exec($"DECLARE @x int; SELECT TOP (1) @x = 1 FROM {u.Spec.FullName} WITH (TABLOCKX, HOLDLOCK);");
                await Exec(Disable());
                int k = 0;
                foreach (var u in units)
                {
                    job.Progress = 0.5 + 0.5 * k++ / Math.Max(1, units.Count);
                    job.Message = $"Áp dụng {u.Spec.FullName} ({k}/{units.Count})";
                    var swu = Stopwatch.StartNew();
                    using (var rd = new StreamReader(u.ChunkFile)) await ScriptExecutor.ExecuteBatchesAsync(cn, tx, rd, job, ct);
                    var tScript = swu.Elapsed.TotalSeconds;
                    if (u.DelRows > 0) await SetBasedAsync(cn, tx, u.Spec, u.DelFile, delete: true, u.DelRows, o, ct);
                    if (u.UpdRows > 0) await SetBasedAsync(cn, tx, u.Spec, u.UpdFile, delete: false, u.UpdRows, o, ct);
                    if (u.BulkRows > 0) await BulkInsertAsync(cn, tx, u.Spec, u.BulkFile, o, ct);
                    if (u.BulkRows + u.UpdRows + u.DelRows > 0)
                    {
                        job.Log($"  {u.Spec.FullName}: -{u.DelRows:N0} ~{u.UpdRows:N0} +{u.BulkRows:N0} (set-based/bulk) {swu.Elapsed.TotalSeconds:0.0}s");
                        if (u.Reseed != null)
                            await Exec(ReseedSql(u.Spec, u.Reseed.Value, u.Partial));
                    }
                }
                await Exec(Enable());
                if (tx != null) await tx.CommitAsync(ct);
                job.Log($"Hoàn tất: INSERT {units.Sum(u => u.Ins):N0} (bulk {units.Sum(u => u.BulkRows):N0}), UPDATE {units.Sum(u => u.Upd):N0}, DELETE {units.Sum(u => u.Del):N0}{(tx != null ? " – đã COMMIT" : "")}");
                job.Progress = 1;
                return counts;
            }
            catch (Exception ex)
            {
                if (tx != null) { try { await tx.RollbackAsync(CancellationToken.None); job.Log("Đã ROLLBACK toàn bộ thay đổi."); } catch { } }
                bool partial = (o.RowSelections?.Count ?? 0) > 0 || (o.RowFilters?.Count ?? 0) > 0;
                if (partial && ex.Message.Contains("FOREIGN KEY"))
                    throw new Exception(ex.Message + "\n\nGợi ý: đang lọc / chọn từng dòng nên thiếu bản ghi cha hoặc còn bản ghi con tham chiếu. " +
                        "Hãy chọn thêm các dòng liên quan ở bảng cha/con (hoặc nới điều kiện lọc). Không có thay đổi nào được ghi (đã rollback).", ex);
                throw;
            }
        }
        finally
        {
            rw?.Dispose();
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    /// <summary>
    /// Đặt lại IDENTITY theo Source nhưng không bao giờ thấp hơn giá trị lớn nhất đang có trong bảng (tránh trùng khóa ở lần INSERT sau).
    /// Đồng bộ một phần: cũng không hạ xuống dưới giá trị hiện tại của Target.
    /// </summary>
    static string ReseedSql(TableSpec sp, decimal value, bool partial)
    {
        var id = sp.T.Columns.First(c => c.IsIdentity);
        bool desc = id.Increment < 0;
        var name = sp.FullName.Replace("'", "''");
        string cmpOp = desc ? "<" : ">";
        var v = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var cur = partial ? $" SET @cur = IDENT_CURRENT(N'{name}'); IF @cur {cmpOp} @id SET @id = @cur;" : "";
        return $"DECLARE @id decimal(38,0) = {v}, @cur decimal(38,0) = (SELECT {(desc ? "MIN" : "MAX")}({Ddl.Q(id.Name)}) FROM {sp.FullName}); IF @cur {cmpOp} @id SET @id = @cur;{cur} DBCC CHECKIDENT (N'{name}', RESEED, @id) WITH NO_INFOMSGS;";
    }

    static DataCompareOptions Clone(DataCompareOptions o) =>
        System.Text.Json.JsonSerializer.Deserialize<DataCompareOptions>(System.Text.Json.JsonSerializer.Serialize(o));

    static async Task BulkInsertAsync(SqlConnection cn, SqlTransaction tx, TableSpec sp, string file, DataCompareOptions o, CancellationToken ct)
    {
        var opts = SqlBulkCopyOptions.KeepIdentity | SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.CheckConstraints;
        if (!o.DisableTriggers) opts |= SqlBulkCopyOptions.FireTriggers;
        using var bc = new SqlBulkCopy(cn, opts, tx) { DestinationTableName = sp.FullName, BatchSize = Math.Max(100, o.BulkBatchSize), BulkCopyTimeout = 0 };
        var dt = new DataTable();
        foreach (var c in sp.TCols) { dt.Columns.Add(c.Name, typeof(object)); bc.ColumnMappings.Add(c.Name, c.Name); }
        int chunk = Math.Max(1000, o.BulkBatchSize);
        foreach (var row in RowFile.Read(file))
        {
            dt.Rows.Add(row.Select(v => v ?? (object)DBNull.Value).ToArray());
            if (dt.Rows.Count >= chunk) { await bc.WriteToServerAsync(dt, ct); dt.Clear(); }
        }
        if (dt.Rows.Count > 0) await bc.WriteToServerAsync(dt, ct);
    }

    /// <summary>Chỉ cho qua các dòng người dùng đã chọn (theo id khóa, từng loại INSERT/UPDATE/DELETE).</summary>
    class SelectionSink : IRowSink
    {
        readonly TableSpec sp; readonly IRowSink inner;
        readonly Dictionary<string, (bool Base, HashSet<string> Except)> sel = new(StringComparer.OrdinalIgnoreCase);
        public SelectionSink(TableSpec sp, Dictionary<string, RowSel> s, IRowSink inner)
        {
            this.sp = sp; this.inner = inner;
            foreach (var kv in s) sel[kv.Key] = (kv.Value.Base, new HashSet<string>(kv.Value.Except ?? new()));
        }
        bool Ok(string kind, object[] row) => !sel.TryGetValue(kind, out var x) || (x.Base != x.Except.Contains(sp.RowId(row)));
        public void Reset() => inner.Reset();
        public void Insert(object[] r) { if (Ok("insert", r)) inner.Insert(r); }
        public void Update(object[] a, object[] b, int[] d) { if (Ok("update", a)) inner.Update(a, b, d); }
        public void Delete(object[] r) { if (Ok("delete", r)) inner.Delete(r); }
        public void Same() => inner.Same();
    }

    /// <summary>Lấy 1 trang dòng khác biệt (để xem / chọn dòng trên UI).</summary>
    class PageSink : IRowSink
    {
        readonly TableSpec sp; readonly string kind, q; readonly int offset, limit;
        public long Total; public List<RowSample> Rows = new();
        public PageSink(TableSpec sp, string kind, string q, int offset, int limit) { this.sp = sp; this.kind = kind; this.q = q?.Trim(); this.offset = offset; this.limit = limit; }
        static string[] D(object[] row) => row?.Select(SqlValue.Display).ToArray();
        bool Match(object[] a, object[] b)
        {
            if (string.IsNullOrEmpty(q)) return true;
            bool Has(object[] r) => r != null && r.Any(v => SqlValue.Display(v)?.Contains(q, StringComparison.OrdinalIgnoreCase) == true);
            return Has(a) || Has(b);
        }
        void Add(string k, object[] s, object[] t, int[] d, object[] keyRow)
        {
            if (k != kind || !Match(s, t)) return;
            if (Total >= offset && Rows.Count < limit) Rows.Add(new RowSample { Kind = k, Id = sp.RowId(keyRow), Source = D(s), Target = D(t), DiffCols = d });
            Total++;
        }
        public void Reset() { Total = 0; Rows.Clear(); }
        public void Insert(object[] r) => Add("insert", r, null, null, r);
        public void Update(object[] a, object[] b, int[] d) => Add("update", a, b, d, a);
        public void Delete(object[] r) => Add("delete", null, r, null, r);
        public void Same() { }
    }

    public static async Task<object> PageRowsAsync(DataCompareResult cmp, string table, string kind, string q, int offset, int limit, CancellationToken ct)
    {
        var src = cmp.SourceModel.Tables[table]; var tgt = cmp.TargetModel.Tables[table];
        var sp = TableSpec.Build(src, tgt, cmp.Options);
        if (sp.Error != null) throw new Exception(sp.Error);
        offset = Math.Max(0, offset); limit = Math.Clamp(limit, 1, 1000);
        if (kind is not ("insert" or "update" or "delete")) throw new Exception("kind phải là insert, update hoặc delete");
        var store = cmp.Tables.FirstOrDefault(t => string.Equals(t.Key, table, StringComparison.OrdinalIgnoreCase))?.Store;
        if (store is { Overflow: false } && string.IsNullOrWhiteSpace(q))
        {
            var page = new PageSink(sp, kind, null, 0, limit);
            store.Replay(kind, page, offset, limit);
            return new { total = (long)store.Count(kind), rows = page.Rows, offset, limit };
        }
        var sink = new PageSink(sp, kind, q, offset, limit);
        if (store is { Overflow: false }) store.Replay(kind, sink); else await RunAsync(cmp.Source, cmp.Target, sp, sink, ct);
        return new { total = sink.Total, rows = sink.Rows, offset, limit };
    }

    class TeeSink : IRowSink
    {
        readonly List<IRowSink> s; public TeeSink(List<IRowSink> s) { this.s = s; }
        public void Reset() { foreach (var x in s) x.Reset(); }
        public void Insert(object[] r) { foreach (var x in s) x.Insert(r); }
        public void Update(object[] a, object[] b, int[] d) { foreach (var x in s) x.Update(a, b, d); }
        public void Delete(object[] r) { foreach (var x in s) x.Delete(r); }
        public void Same() { foreach (var x in s) x.Same(); }
    }
    /// <summary>Đảo chiều sự kiện để sinh script rollback: INSERT ↔ DELETE, UPDATE về giá trị Target.</summary>
    class InverseSink : IRowSink
    {
        readonly IRowSink i; public InverseSink(IRowSink i) { this.i = i; }
        public void Reset() => i.Reset();
        public void Insert(object[] src) => i.Delete(src);
        public void Delete(object[] tgt) => i.Insert(tgt);
        public void Update(object[] s, object[] t, int[] d) => i.Update(t, s, d);
        public void Same() { }
    }
    class BulkSink : IRowSink
    {
        readonly TableSpec sp; readonly DataCompareOptions o; readonly RowFile ins, upd, del;
        public BulkSink(TableSpec sp, DataCompareOptions o, RowFile ins, RowFile upd, RowFile del) { this.sp = sp; this.o = o; this.ins = ins; this.upd = upd; this.del = del; }
        public void Reset() { ins.Reset(); upd?.Reset(); del?.Reset(); }
        public void Insert(object[] r) { if (o.SyncInserts) ins.Write(r); }
        public void Update(object[] s, object[] t, int[] d)
        {
            if (!o.SyncUpdates || upd == null) return;
            if (!d.Any(i => !sp.KeyIdx.Contains(i) && !sp.TCols[i].IsIdentity)) return;
            upd.Write(s);
        }
        public void Delete(object[] t) { if (o.SyncDeletes && del != null) del.Write(sp.KeyIdx.Select(i => t[i]).ToArray()); }
        public void Same() { }
    }

    /// <summary>Kiểu cột cho bảng tạm (alias type -> kiểu gốc, giữ collation của Target).</summary>
    static string TempType(ColumnDef c, bool collate = true)
    {
        var baseType = Ddl.TypeOf(new ColumnDef { TypeName = c.TypeName, MaxLength = c.MaxLength, Precision = c.Precision, Scale = c.Scale });
        if (baseType is "text") baseType = "varchar(max)"; else if (baseType is "ntext") baseType = "nvarchar(max)"; else if (baseType is "image") baseType = "varbinary(max)";
        else if (baseType is "timestamp" or "rowversion") baseType = "binary(8)";
        return baseType + (collate && c.IsString && c.TypeName is not ("text" or "ntext") && c.Collation != null ? " COLLATE " + c.Collation : "");
    }

    /// <summary>DELETE / UPDATE hàng loạt: bulk copy vào bảng tạm rồi 1 câu lệnh JOIN (tránh compile hàng chục nghìn câu lệnh lẻ).</summary>
    static async Task SetBasedAsync(SqlConnection cn, SqlTransaction tx, TableSpec sp, string file, bool delete, long rows, DataCompareOptions o, CancellationToken ct)
    {
        var cols = delete ? sp.KeyIdx.Select(i => sp.TCols[i]).ToList() : sp.TCols;
        var tmp = delete ? "#sqlsync_del" : "#sqlsync_upd";
        async Task Exec(string q) { await using var cmd = new SqlCommand(q, cn, tx) { CommandTimeout = 0 }; await cmd.ExecuteNonQueryAsync(ct); }
        await Exec($"IF OBJECT_ID('tempdb..{tmp}') IS NOT NULL DROP TABLE {tmp}; CREATE TABLE {tmp} ({string.Join(", ", cols.Select(c => $"{Ddl.Q(c.Name)} {TempType(c)} NULL"))});");
        using (var bc = new SqlBulkCopy(cn, SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.TableLock, tx) { DestinationTableName = tmp, BatchSize = Math.Max(100, o.BulkBatchSize), BulkCopyTimeout = 0 })
        {
            var dt = new DataTable();
            foreach (var c in cols) { dt.Columns.Add(c.Name, typeof(object)); bc.ColumnMappings.Add(c.Name, c.Name); }
            foreach (var row in RowFile.Read(file))
            {
                dt.Rows.Add(row.Select(v => v ?? (object)DBNull.Value).ToArray());
                if (dt.Rows.Count >= Math.Max(1000, o.BulkBatchSize)) { await bc.WriteToServerAsync(dt, ct); dt.Clear(); }
            }
            if (dt.Rows.Count > 0) await bc.WriteToServerAsync(dt, ct);
        }
        var on = string.Join(" AND ", sp.KeyIdx.Select(i =>
        {
            var c = Ddl.Q(sp.TCols[i].Name);
            return sp.TCols[i].Nullable ? $"(t.{c} = x.{c} OR (t.{c} IS NULL AND x.{c} IS NULL))" : $"t.{c} = x.{c}";
        }));
        async Task Expect(string q)
        {
            await using var cmd = new SqlCommand(q + $" SELECT @@ROWCOUNT; DROP TABLE {tmp};", cn, tx) { CommandTimeout = 0 };
            var n = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            if (n != rows && o.DisableForeignKeys && o.DisableTriggers && !sp.CustomKey)
                throw new JobException("drift", $"{sp.FullName}: dự kiến {(delete ? "DELETE" : "UPDATE")} {rows:N0} dòng nhưng chỉ khớp {n:N0}. Dữ liệu Target vừa bị thay đổi trong lúc đồng bộ.");
        }
        if (!delete) await Exec($"CREATE UNIQUE CLUSTERED INDEX cx ON {tmp} ({string.Join(", ", sp.KeyIdx.Select(i => Ddl.Q(sp.TCols[i].Name)))});");
        if (delete)
            await Expect($"DELETE t FROM {sp.FullName} t JOIN {tmp} x ON {on};");
        else
        {
            var set = sp.TCols.Where((c, i) => !sp.KeyIdx.Contains(i) && !c.IsIdentity && sp.Ignored?[i] != true).Select(c => $"{Ddl.Q(c.Name)} = x.{Ddl.Q(c.Name)}").ToList();
            if (set.Count == 0) await Exec($"DROP TABLE {tmp};");
            else await Expect($"UPDATE t SET {string.Join(", ", set)} FROM {sp.FullName} t JOIN {tmp} x ON {on};");
        }
    }

    static List<string> OrderByFk(List<string> keys, DbModel m)
    {
        var set = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(); var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string k, HashSet<string> stack)
        {
            if (visited.Contains(k) || stack.Contains(k)) return;
            stack.Add(k);
            if (m.Tables.TryGetValue(k, out var t))
                foreach (var f in t.ForeignKeys) if (set.Contains(f.RefKey)) Visit(f.RefKey, stack);
            stack.Remove(k); visited.Add(k); result.Add(k);
        }
        foreach (var k in keys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) Visit(k, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return result;
    }

    // =========================================================================== SINKS
    class StatsSink : IRowSink
    {
        readonly TableDataResult r; readonly int max; int ni, nu, nd; readonly TableSpec sp;
        public StatsSink(TableDataResult r, int max, TableSpec sp = null) { this.r = r; this.max = max; this.sp = sp; }
        string Id(object[] row) => sp?.KeyIdx == null ? null : sp.RowId(row);
        void F(string k, object[] a, object[] b) => r.Fingerprint += SqlValue.Fnv(k + (a == null ? "" : SqlValue.ExactString(a, sp?.CmpIdx)) + "\u0002" + (b == null ? "" : SqlValue.ExactString(b, sp?.CmpIdx)));
        public void Reset() { r.Fingerprint = 0; r.SourceRows = r.TargetRows = r.Identical = r.Different = r.OnlyInSource = r.OnlyInTarget = 0; r.Samples.Clear(); ni = nu = nd = 0; }
        static string[] D(object[] row) => row?.Select(SqlValue.Display).ToArray();
        public void Same() { r.Identical++; r.SourceRows++; r.TargetRows++; }
        public void Insert(object[] s) { F("i", s, null); r.OnlyInSource++; r.SourceRows++; if (ni++ < max) r.Samples.Add(new RowSample { Kind = "insert", Id = Id(s), Source = D(s) }); }
        public void Delete(object[] t) { F("d", null, t); r.OnlyInTarget++; r.TargetRows++; if (nd++ < max) r.Samples.Add(new RowSample { Kind = "delete", Id = Id(t), Target = D(t) }); }
        public void Update(object[] s, object[] t, int[] d) { F("u", s, t); r.Different++; r.SourceRows++; r.TargetRows++; if (nu++ < max) r.Samples.Add(new RowSample { Kind = "update", Id = Id(s), Source = D(s), Target = D(t), DiffCols = d }); }
    }

    class ScriptSink : IRowSink, IDisposable
    {
        readonly TableSpec sp; readonly DataCompareOptions o; readonly string dir;
        StreamWriter wi, wu, wd; string fi, fu, fd;
        public long Inserts, Updates, Deletes;
        public bool ReplaceAll;
        readonly List<string> pendingValues = new();
        readonly string insertHead;
        readonly bool identity;
        const int RowsPerInsert = 100;

        public ScriptSink(TableSpec sp, DataCompareOptions o, string dir)
        {
            this.sp = sp; this.o = o; this.dir = dir;
            identity = sp.TCols.Any(c => c.IsIdentity);
            insertHead = $"INSERT INTO {sp.FullName} ({string.Join(", ", sp.TCols.Select(c => Ddl.Q(c.Name)))}) VALUES";
            Open();
        }
        void Open()
        {
            var id = Guid.NewGuid().ToString("N");
            fi = Path.Combine(dir, id + ".i"); fu = Path.Combine(dir, id + ".u"); fd = Path.Combine(dir, id + ".d");
            wi = new StreamWriter(fi, false, Encoding.UTF8); wu = new StreamWriter(fu, false, Encoding.UTF8); wd = new StreamWriter(fd, false, Encoding.UTF8);
            wi.NewLine = wu.NewLine = wd.NewLine = "\n";
        }
        public void Reset() { Dispose(); Inserts = Updates = Deletes = 0; pendingValues.Clear(); Open(); }

        string Lit(object v, int i) => SqlValue.Literal(v, sp.TCols[i]);
        string Where(object[] row) => string.Join(" AND ", sp.KeyIdx.Select(i => $"{Ddl.Q(sp.TCols[i].Name)} = {Lit(row[i], i)}"));
        string WhereP(object[] t) => string.Join(" AND ", sp.KeyIdx.Select(i => t[i] == null ? $"{Ddl.Q(sp.TCols[i].Name)} IS NULL" : $"{Ddl.Q(sp.TCols[i].Name)} = @{{{i + 10000}}}"));
        IEnumerable<(int, object)> KeyVals(object[] t) => sp.KeyIdx.Where(i => t[i] != null).Select(i => (i + 10000, t[i]));

        /// <summary>
        /// Câu lệnh tham số hóa qua sp_executesql để SQL Server tái sử dụng execution plan
        /// (tránh compile hàng chục nghìn câu lệnh lẻ – rất chậm với bảng có indexed view).
        /// Placeholder @{n}: n &lt; 10000 = cột n (giá trị mới), n ≥ 10000 = khóa (cột n-10000).
        /// </summary>
        string Param(string template, List<(int Ph, object V)> vals)
        {
            var lits = vals.Select(x => Lit(x.V, x.Ph % 10000)).ToList();
            string Plain() { var q = template; for (int k = 0; k < vals.Count; k++) q = q.Replace($"@{{{vals[k].Ph}}}", lits[k]); return q + ";"; }
            if (sp.TCols.Any(c => c.IsClrType) || lits.Any(l => l.StartsWith("CAST(", StringComparison.Ordinal))) return Plain();
            var stmt = template; var decl = new List<string>();
            for (int k = 0; k < vals.Count; k++)
            {
                stmt = stmt.Replace($"@{{{vals[k].Ph}}}", $"@p{k}");
                decl.Add($"@p{k} {TempType(sp.TCols[vals[k].Ph % 10000], false)}");
            }
            return $"EXEC sp_executesql N'{stmt.Replace("'", "''")}', N'{string.Join(", ", decl)}', {string.Join(", ", lits)};";
        }

        public void Same() { }
        public void Insert(object[] s)
        {
            if (!o.SyncInserts) return;
            Inserts++;
            pendingValues.Add("(" + string.Join(", ", s.Select((v, i) => Lit(v, i))) + ")");
            if (pendingValues.Count >= RowsPerInsert) FlushInsert();
        }
        void FlushInsert()
        {
            if (pendingValues.Count == 0) return;
            wi.WriteLine(insertHead);
            wi.WriteLine(string.Join(",\n", pendingValues) + ";");
            pendingValues.Clear();
            wi.WriteLine("\u0001"); // marker: kết thúc 1 câu lệnh
        }
        public void Update(object[] s, object[] t, int[] d)
        {
            if (!o.SyncUpdates) return;
            var set = d.Where(i => !sp.KeyIdx.Contains(i) && !sp.TCols[i].IsIdentity).ToList();
            if (set.Count == 0) return; // chỉ khác trailing-space/case ở khóa
            Updates++;
            wu.WriteLine(Param($"UPDATE {sp.FullName} SET {string.Join(", ", set.Select(i => $"{Ddl.Q(sp.TCols[i].Name)} = @{{{i}}}"))} WHERE {WhereP(t)}",
                set.Select(i => (i, s[i])).Concat(KeyVals(t)).ToList()));
            wu.WriteLine("\u0001");
        }
        public void Delete(object[] t)
        {
            if (!o.SyncDeletes) return;
            Deletes++;
            wd.WriteLine(Param($"DELETE FROM {sp.FullName} WHERE {WhereP(t)}", KeyVals(t).ToList()));
            wd.WriteLine("\u0001");
        }

        public async Task<long> FlushToAsync(StreamWriter w, string reseed, CancellationToken ct)
        {
            FlushInsert();
            wi.Flush(); wu.Flush(); wd.Flush();
            Dispose();
            if (Inserts + Updates + Deletes == 0 && !ReplaceAll) return 0;
            await w.WriteLineAsync($"\n-- {sp.FullName}: INSERT {Inserts:N0}, UPDATE {Updates:N0}, DELETE {(ReplaceAll ? "TOÀN BỘ (bảng không có khóa)" : Deletes.ToString("N0"))}");
            if (ReplaceAll) { await w.WriteLineAsync($"DELETE FROM {sp.FullName};"); Deletes++; }
            int batch = Math.Max(1, o.BatchSize); int cnt = 0;
            async Task Copy(string file, int weight)
            {
                using var rd = new StreamReader(file, Encoding.UTF8);
                string line;
                while ((line = await rd.ReadLineAsync(ct)) != null)
                {
                    if (line == "\u0001") { cnt += weight; if (cnt >= batch) { await w.WriteLineAsync("GO"); cnt = 0; } continue; }
                    await w.WriteLineAsync(line);
                }
            }
            await Copy(fd, 1);
            await Copy(fu, 1);
            if (Inserts > 0)
            {
                if (cnt > 0) { await w.WriteLineAsync("GO"); cnt = 0; }
                if (identity) await w.WriteLineAsync($"SET IDENTITY_INSERT {sp.FullName} ON;");
                await Copy(fi, RowsPerInsert);
                if (identity) await w.WriteLineAsync($"SET IDENTITY_INSERT {sp.FullName} OFF;");
            }
            if (reseed != null)
            {
                await w.WriteLineAsync("-- đồng bộ giá trị IDENTITY hiện tại theo Source");
                await w.WriteLineAsync("GO");
                await w.WriteLineAsync(reseed);
            }
            await w.WriteLineAsync("GO");
            return Inserts + Updates + Deletes;
        }

        public void Dispose()
        {
            wi?.Dispose(); wu?.Dispose(); wd?.Dispose(); wi = wu = wd = null;
        }
    }
}
