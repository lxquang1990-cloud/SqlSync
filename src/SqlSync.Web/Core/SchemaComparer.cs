using System.Text;
using System.Text.RegularExpressions;

namespace SqlSync.Core;

public class CompareOptions
{
    public bool IgnoreCollation { get; set; }
    public bool IgnoreWhitespace { get; set; } = true;
    public bool IgnoreCase { get; set; }
    public bool IgnoreColumnOrder { get; set; } = true;
    public bool IgnoreIdentitySeed { get; set; } = true;
    public bool NoCheckNewConstraints { get; set; }
    public bool RefreshViews { get; set; } = true;
    // --- mở rộng (tương tự Redgate SQL Compare)
    public bool IgnoreComments { get; set; }
    public bool IgnoreIndexes { get; set; }
    public bool IgnoreForeignKeys { get; set; }
    public bool IgnoreChecks { get; set; }
    public bool IgnoreConstraintNames { get; set; }
    public bool IgnoreTriggerState { get; set; }
    /// <summary>Bỏ qua nén dữ liệu và fill factor.</summary>
    public bool IgnoreStorage { get; set; }
    public bool IncludeDependencies { get; set; } = true;
    // --- đổi tên
    /// <summary>Tự phát hiện đổi tên bảng/cột (giữ dữ liệu bằng sp_rename thay vì DROP + ADD).</summary>
    public bool DetectRenames { get; set; } = true;
    /// <summary>Khai báo tay: "schema.old -> new" (bảng), "schema.table.oldCol -> newCol" (cột).</summary>
    public List<string> RenameMap { get; set; } = new();
    // --- đối tượng mở rộng
    public bool CompareUserTypes { get; set; } = true;
    public bool CompareExtendedProperties { get; set; } = true;
    public bool ComparePermissions { get; set; }
    public bool CompareUsersRoles { get; set; }
    /// <summary>Cấp lại quyền / extended property của Target cho object bị drop &amp; tạo lại (rebuild bảng...).</summary>
    public bool PreservePermissions { get; set; } = true;
    // --- an toàn triển khai
    /// <summary>none | snapshot | full (BACKUP DATABASE COPY_ONLY)</summary>
    public string BackupBeforeDeploy { get; set; } = "snapshot";
    public bool GenerateRollback { get; set; } = true;
    public ObjectFilter Filter { get; set; } = new();
}

/// <summary>Bộ lọc object: theo loại, schema, wildcard tên (schema.name).</summary>
public class ObjectFilter
{
    /// <summary>Loại được so sánh (Table, View, Procedure, Function, Trigger, Sequence, Synonym, Schema). Rỗng = tất cả.</summary>
    public List<string> Types { get; set; } = new();
    public List<string> IncludeSchemas { get; set; } = new();
    public List<string> ExcludeSchemas { get; set; } = new();
    /// <summary>Wildcard * ? trên "schema.name", vd: dbo.tbl_*, *.Audit*</summary>
    public List<string> Include { get; set; } = new();
    public List<string> Exclude { get; set; } = new();
    /// <summary>Danh sách bảng được chọn để so sánh ("schema.name"). Rỗng = tất cả bảng.</summary>
    public List<string> Tables { get; set; } = new();

    static bool Wild(string pattern, string text)
    {
        var rx = "^" + Regex.Escape(pattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        if (!pattern.Contains('.')) text = text[(text.IndexOf('.') + 1)..]; // pattern không có schema -> so tên
        return Regex.IsMatch(text, rx, RegexOptions.IgnoreCase);
    }
    static IEnumerable<string> Clean(List<string> l) => (l ?? new()).Select(x => x?.Trim()).Where(x => !string.IsNullOrEmpty(x));

    public bool IsEmpty => !Clean(Types).Any() && !Clean(IncludeSchemas).Any() && !Clean(ExcludeSchemas).Any() && !Clean(Include).Any() && !Clean(Exclude).Any() && !Clean(Tables).Any();

    public bool Match(string type, string schema, string name)
    {
        var types = Clean(Types).ToList();
        if (types.Count > 0 && !types.Contains(type, StringComparer.OrdinalIgnoreCase)) return false;
        if (type == "Table")
        {
            var tables = Clean(Tables).ToList();
            if (tables.Count > 0 && !tables.Contains(schema + "." + name, StringComparer.OrdinalIgnoreCase)) return false;
        }
        var inc = Clean(IncludeSchemas).ToList();
        if (inc.Count > 0 && !inc.Contains(schema, StringComparer.OrdinalIgnoreCase)) return false;
        if (Clean(ExcludeSchemas).Contains(schema, StringComparer.OrdinalIgnoreCase)) return false;
        if (type == "Schema")
        {
            var pats = Clean(Include).Where(p => p.Contains('.')).ToList();
            return pats.Count == 0 || Clean(Include).Any(p => !p.Contains('.')) || pats.Any(p => Wild(p[..p.IndexOf('.')] + ".x", name + ".x"));
        }
        var full = schema + "." + name;
        var incl = Clean(Include).ToList();
        if (incl.Count > 0 && !incl.Any(p => Wild(p, full))) return false;
        if (Clean(Exclude).Any(p => Wild(p, full))) return false;
        return true;
    }
}

public static class DiffStatus
{
    public const string Identical = "Identical";
    public const string Different = "Different";
    public const string OnlyInSource = "OnlyInSource";
    public const string OnlyInTarget = "OnlyInTarget";
}

public class DiffItem
{
    public string Id { get; set; }
    public string Type { get; set; }
    public string Schema { get; set; }
    public string Name { get; set; }
    public string Status { get; set; }
    public string SourceDdl { get; set; }
    public string TargetDdl { get; set; }
    public List<string> Details { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public long? SourceRows { get; set; }
    public long? TargetRows { get; set; }
    /// <summary>Tên cũ ở Target (khi được nhận diện là đổi tên bảng).</summary>
    public string TargetName { get; set; }
}

/// <summary>Kế hoạch thay đổi 1 bảng có ở cả 2 bên.</summary>
public class TablePlan
{
    public TableDef S, T;
    public List<ColumnDef> Add = new(), Drop = new();
    public List<(ColumnDef S, ColumnDef T)> Alter = new(), Recreate = new();
    public bool Rebuild; public string RebuildReason;
    public List<IndexDef> DropIdx = new(), AddIdx = new();
    public List<CheckDef> DropChk = new(), AddChk = new();
    public List<DefaultDef> DropDef = new(), AddDef = new();
    public List<string> Details = new();
    public List<string> Warnings = new();
    /// <summary>Index giữ nguyên định nghĩa, chỉ khác disable / nén / fill factor.</summary>
    public List<(IndexDef S, IndexDef T)> IdxState = new();
    public bool HeapCompression;
    public List<(ColumnDef Col, bool Drop)> Mask = new();
    /// <summary>on: thêm period + bật versioning | off: tắt versioning, bỏ period | set: đổi bảng lịch sử / retention.</summary>
    public string Temporal;
    /// <summary>Không thể tự động hóa an toàn: script bỏ qua bảng này.</summary>
    public string Blocked;
    /// <summary>Cột đổi tên (sp_rename trong bước ALTER TABLE, sau khi drop CHECK/computed phụ thuộc).</summary>
    public List<RenameOp> ColRenames = new();
    public bool HasChanges => Rebuild || Add.Count + Drop.Count + Alter.Count + Recreate.Count + DropIdx.Count + AddIdx.Count
                              + DropChk.Count + AddChk.Count + DropDef.Count + AddDef.Count
                              + IdxState.Count + Mask.Count > 0 || HeapCompression || Temporal != null || Blocked != null;
}

public class SchemaCompareResult
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DbModel Source { get; set; }
    public DbModel Target { get; set; }
    public CompareOptions Options { get; set; }
    public List<DiffItem> Items { get; set; } = new();
    public Dictionary<string, TablePlan> Plans { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<RenameOp> Renames { get; set; } = new();
    public Dictionary<string, ExtDiff> ExtDiffs { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Model Target thật (trước khi áp dụng đổi tên ảo).</summary>
    public DbModel RealTarget { get; set; }
    /// <summary>Những thứ không được so sánh / cần biết.</summary>
    public List<Notice> Notices { get; set; } = new();
}

public static partial class SchemaComparer
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;

    public static SchemaCompareResult Compare(DbModel src, DbModel tgt, CompareOptions o)
    {
        var hints = new Dictionary<string, List<string>>(CI);
        var renames = DetectRenames(src, tgt, o, hints);
        var realTgt = tgt;
        if (renames.Count > 0) tgt = ApplyVirtualRenames(tgt, renames);
        var res = new SchemaCompareResult { Source = src, Target = tgt, Options = o, Renames = renames, RealTarget = realTgt };
        foreach (var g in src.Notices.Select(n => (n, side: "Source")).Concat(realTgt.Notices.Select(n => (n, side: "Target"))).GroupBy(x => (x.n.Object, x.n.Message)))
            res.Notices.Add(new Notice { Object = g.Key.Object, Message = g.Key.Message, Side = g.Select(x => x.side).Distinct().Count() > 1 ? "Both" : g.First().side });

        // Schemas
        foreach (var s in src.Schemas.Union(tgt.Schemas, CI).OrderBy(x => x, CI))
        {
            bool inS = src.Schemas.Contains(s, CI), inT = tgt.Schemas.Contains(s, CI);
            res.Items.Add(new DiffItem
            {
                Id = "Schema:" + s, Type = "Schema", Schema = s, Name = s,
                Status = inS && inT ? DiffStatus.Identical : inS ? DiffStatus.OnlyInSource : DiffStatus.OnlyInTarget,
                SourceDdl = inS ? $"CREATE SCHEMA {Ddl.Q(s)};" : "", TargetDdl = inT ? $"CREATE SCHEMA {Ddl.Q(s)};" : ""
            });
        }

        // Tables
        foreach (var key in src.Tables.Keys.Union(tgt.Tables.Keys, CI).OrderBy(x => x, CI))
        {
            src.Tables.TryGetValue(key, out var s); tgt.Tables.TryGetValue(key, out var t);
            var any = s ?? t;
            var item = new DiffItem
            {
                Id = "Table:" + key, Type = "Table", Schema = any.Schema, Name = any.Name,
                SourceDdl = s == null ? "" : Ddl.ScriptTableFull(s, o), TargetDdl = t == null ? "" : Ddl.ScriptTableFull(t, o),
                SourceRows = s?.RowCount, TargetRows = t?.RowCount
            };
            if (s != null && t != null)
            {
                var plan = AnalyzeTable(s, t, o);
                res.Plans[key] = plan;
                var fkDiff = o.IgnoreForeignKeys ? new List<string>() : FkDetails(s, t, o);
                item.Details.AddRange(plan.Details); item.Details.AddRange(fkDiff);
                item.Warnings.AddRange(plan.Warnings);
                item.Status = plan.HasChanges || fkDiff.Count > 0 ? DiffStatus.Different : DiffStatus.Identical;
            }
            else
            {
                item.Status = s != null ? DiffStatus.OnlyInSource : DiffStatus.OnlyInTarget;
                if (t != null && t.RowCount > 0) item.Warnings.Add($"Bảng ở Target đang có {t.RowCount:N0} dòng sẽ bị DROP.");
            }
            res.Items.Add(item);
        }

        // Modules
        foreach (var key in src.Modules.Keys.Union(tgt.Modules.Keys, CI).OrderBy(x => x, CI))
        {
            src.Modules.TryGetValue(key, out var s); tgt.Modules.TryGetValue(key, out var t);
            var any = s ?? t;
            var item = new DiffItem
            {
                Id = "Module:" + key, Type = any.Kind, Schema = any.Schema, Name = any.Name,
                SourceDdl = Ddl.ModuleDisplay(s), TargetDdl = Ddl.ModuleDisplay(t)
            };
            if (s != null && t != null)
            {
                bool diff = Ddl.NormalizeModule(s.Definition, o) != Ddl.NormalizeModule(t.Definition, o)
                            || s.AnsiNulls != t.AnsiNulls || s.QuotedIdentifier != t.QuotedIdentifier || s.Type != t.Type;
                if (s.Type is "TR" or "DT" && !o.IgnoreTriggerState && s.IsDisabled != t.IsDisabled) { diff = true; item.Details.Add($"Trạng thái trigger: {(s.IsDisabled ? "DISABLED" : "ENABLED")}"); }
                if (s.AnsiNulls != t.AnsiNulls || s.QuotedIdentifier != t.QuotedIdentifier) item.Details.Add("Khác SET ANSI_NULLS / QUOTED_IDENTIFIER");
                if (s.Type != t.Type) item.Details.Add($"Đổi loại {t.TypeDesc} → {s.TypeDesc} (DROP + CREATE)");
                if (Ddl.NormalizeModule(s.Definition, o) != Ddl.NormalizeModule(t.Definition, o)) item.Details.Insert(0, "~ Định nghĩa (code) khác nhau");
                if (s.IsSchemaBound != t.IsSchemaBound) item.Details.Add($"~ SCHEMABINDING: {(t.IsSchemaBound ? "có" : "không")} → {(s.IsSchemaBound ? "có" : "không")}");
                if (Ddl.ViewIndexSig(s, o) != Ddl.ViewIndexSig(t, o))
                {
                    diff = true;
                    foreach (var ix in s.Indexes.Where(x => !t.Indexes.Any(y => y.Name.Equals(x.Name, StringComparison.OrdinalIgnoreCase) && Ddl.ViewIdxSig(y, o) == Ddl.ViewIdxSig(x, o)))) item.Details.Add($"+ INDEX {ix.Name} trên view");
                    foreach (var ix in t.Indexes.Where(x => !s.Indexes.Any(y => y.Name.Equals(x.Name, StringComparison.OrdinalIgnoreCase) && Ddl.ViewIdxSig(y, o) == Ddl.ViewIdxSig(x, o)))) item.Details.Add($"- INDEX {ix.Name} trên view");
                }
                item.Status = diff ? DiffStatus.Different : DiffStatus.Identical;
            }
            else item.Status = s != null ? DiffStatus.OnlyInSource : DiffStatus.OnlyInTarget;
            if (s != null && t != null && (s.Definition == null || t.Definition == null))
            {   // không đọc được nội dung -> không được kết luận là "giống nhau"
                item.Status = DiffStatus.Different; item.Details.Clear();
                item.Details.Add("? Không đọc được định nghĩa (mã hóa hoặc thiếu quyền) – không xác định được hai bên có giống nhau");
            }
            if (s != null && s.Definition == null) item.Warnings.Add("Module ở Source bị mã hóa (WITH ENCRYPTION) – không script được.");
            res.Items.Add(item);
        }

        // Sequences
        foreach (var key in src.Sequences.Keys.Union(tgt.Sequences.Keys, CI).OrderBy(x => x, CI))
        {
            src.Sequences.TryGetValue(key, out var s); tgt.Sequences.TryGetValue(key, out var t);
            var any = s ?? t;
            res.Items.Add(new DiffItem
            {
                Id = "Sequence:" + key, Type = "Sequence", Schema = any.Schema, Name = any.Name,
                SourceDdl = s == null ? "" : Ddl.CreateSequence(s), TargetDdl = t == null ? "" : Ddl.CreateSequence(t),
                Status = s != null && t != null ? (Ddl.SequenceSig(s) == Ddl.SequenceSig(t) ? DiffStatus.Identical : DiffStatus.Different)
                       : s != null ? DiffStatus.OnlyInSource : DiffStatus.OnlyInTarget
            });
        }

        // Synonyms
        foreach (var key in src.Synonyms.Keys.Union(tgt.Synonyms.Keys, CI).OrderBy(x => x, CI))
        {
            src.Synonyms.TryGetValue(key, out var s); tgt.Synonyms.TryGetValue(key, out var t);
            var any = s ?? t;
            res.Items.Add(new DiffItem
            {
                Id = "Synonym:" + key, Type = "Synonym", Schema = any.Schema, Name = any.Name,
                SourceDdl = s == null ? "" : Ddl.CreateSynonym(s), TargetDdl = t == null ? "" : Ddl.CreateSynonym(t),
                Status = s != null && t != null ? (string.Equals(s.Base, t.Base, StringComparison.OrdinalIgnoreCase) ? DiffStatus.Identical : DiffStatus.Different)
                       : s != null ? DiffStatus.OnlyInSource : DiffStatus.OnlyInTarget
            });
        }

        foreach (var it in res.Items.Where(i => i.Type == "Table"))
        {
            var k = Keys.Of(it.Schema, it.Name);
            var tr = renames.FirstOrDefault(r => r.Kind == "table" && CI.Equals(r.TableKey, k));
            var cr = renames.Where(r => r.Kind == "column" && CI.Equals(r.TableKey, k)).ToList();
            if (tr != null) { it.TargetName = $"{tr.OldSchema}.{tr.OldName}"; it.Details.Insert(0, $"⇄ Đổi tên bảng {tr.OldSchema}.{tr.OldName} → {tr.Schema}.{tr.NewName} (giữ dữ liệu){(tr.Auto ? " – tự phát hiện" : "")}"); }
            foreach (var c in cr) it.Details.Insert(tr != null ? 1 : 0, $"⇄ Đổi tên cột [{c.OldName}] → [{c.NewName}] (giữ dữ liệu){(c.Auto ? " – tự phát hiện" : "")}");
            if ((tr != null || cr.Count > 0) && it.Status == DiffStatus.Identical) it.Status = DiffStatus.Different;
            if (hints.TryGetValue(k, out var hl)) it.Warnings.AddRange(hl);
            if (cr.Count > 0 && res.Plans.TryGetValue(k, out var plan)) AttachColumnRenames(plan, cr);
        }
        AddExtraItems(res);

        var f = o.Filter ?? new ObjectFilter();
        if (!f.IsEmpty)
        {
            res.Items = res.Items.Where(i => f.Match(i.Type, i.Schema, i.Name)).ToList();
            foreach (var k in res.Plans.Keys.ToList())
                if (!res.Items.Any(i => i.Id == "Table:" + k)) res.Plans.Remove(k);
        }
        return res;
    }

    // ===================================================================== TABLE ANALYSIS
    static string IdxKey(IndexDef i, CompareOptions o) => i.IsPrimaryKey ? "PK" : (i.IsSystemNamed || (o.IgnoreConstraintNames && i.IsConstraint)) ? "S:" + Ddl.IndexSig(i) : "N:" + i.Name.ToLowerInvariant();
    static string ChkKey(CheckDef c, CompareOptions o) => c.IsSystemNamed || o.IgnoreConstraintNames ? "S:" + Ddl.CheckSig(c) : "N:" + c.Name.ToLowerInvariant();
    public static string FkKey(ForeignKeyDef f, CompareOptions o) => f.IsSystemNamed || o.IgnoreConstraintNames ? "S:" + Ddl.FkSig(f) : "N:" + f.Name.ToLowerInvariant();

    static bool SameStorage(IndexDef a, IndexDef b, CompareOptions o) =>
        a.IsDisabled == b.IsDisabled && (o.IgnoreStorage || a.IsDisabled || Ddl.StorageSig(a) == Ddl.StorageSig(b));

    static bool SameName(bool sysA, string a, bool sysB, string b, CompareOptions o, bool isConstraint = true) =>
        (o.IgnoreConstraintNames && isConstraint) || (sysA && sysB) || (!sysA && !sysB && string.Equals(a, b, StringComparison.OrdinalIgnoreCase));

    static bool Mentions(string expr, HashSet<string> cols) =>
        !string.IsNullOrEmpty(expr) && cols.Any(c => Regex.IsMatch(expr, @"\[" + Regex.Escape(c.Replace("]", "]]")) + @"\]", RegexOptions.IgnoreCase));

    public static TablePlan AnalyzeTable(TableDef s, TableDef t, CompareOptions o)
    {
        var p = new TablePlan { S = s, T = t };
        var sigOpt = o;
        string Sig(ColumnDef c)
        {
            var sig = Ddl.ColumnSig(c, sigOpt);
            if (o.IgnoreIdentitySeed && c.IsIdentity) sig = Regex.Replace(sig, @"I\([^,]+,", "I(*,");
            return sig;
        }

        foreach (var sc in s.Columns.OrderBy(c => c.Ordinal))
        {
            var tc = t.Col(sc.Name);
            if (tc == null) { p.Add.Add(sc); p.Details.Add($"+ Cột {Ddl.ColumnDefinition(sc, o)}"); continue; }
            if (sc.MaskFunction != tc.MaskFunction)
            {
                p.Mask.Add((sc, sc.MaskFunction == null));
                p.Details.Add($"~ Cột {Ddl.Q(sc.Name)}: MASK {tc.MaskFunction ?? "(không)"} → {sc.MaskFunction ?? "(không)"}");
            }
            if (Sig(sc) == Sig(tc)) continue;
            p.Details.Add($"~ Cột {Ddl.Q(sc.Name)}: {Ddl.ColumnDefinition(tc, o)}  →  {Ddl.ColumnDefinition(sc, o)}");
            if (sc.IsComputed || tc.IsComputed) p.Recreate.Add((sc, tc));
            else if (sc.IsIdentity != tc.IsIdentity || (sc.IsIdentity && (sc.Increment != tc.Increment || (!o.IgnoreIdentitySeed && sc.Seed != tc.Seed))))
            { p.Rebuild = true; p.RebuildReason = $"thay đổi IDENTITY cột {sc.Name}"; }
            else if (sc.IsRowVersion != tc.IsRowVersion || sc.IsRowGuid != tc.IsRowGuid || sc.IsSparse != tc.IsSparse)
            { p.Rebuild = true; p.RebuildReason = $"thay đổi thuộc tính đặc biệt cột {sc.Name}"; }
            else p.Alter.Add((sc, tc));
        }
        foreach (var tc in t.Columns.Where(c => s.Col(c.Name) == null))
        {
            p.Drop.Add(tc); p.Details.Add($"- Cột {Ddl.ColumnDefinition(tc, o)}");
            if (t.RowCount > 0 && !tc.IsComputed) p.Warnings.Add($"DROP cột {tc.Name} sẽ mất dữ liệu cột này ({t.RowCount:N0} dòng).");
        }

        PlanTemporal(p);
        if (!o.IgnoreColumnOrder && !p.Rebuild)
        {
            var expected = t.Columns.OrderBy(c => c.Ordinal).Where(c => s.Col(c.Name) != null).Select(c => c.Name.ToLowerInvariant())
                .Concat(p.Add.Select(c => c.Name.ToLowerInvariant())).ToList();
            var actual = s.Columns.OrderBy(c => c.Ordinal).Select(c => c.Name.ToLowerInvariant()).ToList();
            if (!expected.SequenceEqual(actual))
            {
                p.Rebuild = true; p.RebuildReason = "khác thứ tự cột";
                p.Details.Add("~ Thứ tự cột khác nhau");
            }
        }

        // Cột bị ảnh hưởng (drop/alter/recreate) -> các index/constraint/computed phụ thuộc phải drop & tạo lại
        var affected = new HashSet<string>(p.Drop.Select(c => c.Name).Concat(p.Alter.Select(a => a.T.Name)).Concat(p.Recreate.Select(a => a.T.Name)), CI);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var tc in t.Columns.Where(c => c.IsComputed && !affected.Contains(c.Name) && Mentions(c.ComputedDef, affected)))
            {
                affected.Add(tc.Name); changed = true;
                var sc = s.Col(tc.Name);
                if (sc != null) p.Recreate.Add((sc, tc)); // nếu không có ở source thì đã nằm trong Drop
            }
        }

        if (p.Rebuild)
        {
            if (s.IsTemporal || t.IsTemporal) p.Blocked = $"Bảng temporal cần rebuild ({p.RebuildReason}): làm tự động sẽ mất liên kết với lịch sử.";
            p.Details.Insert(0, $"⟳ Rebuild bảng ({p.RebuildReason})");
            if (t.RowCount > 0) p.Warnings.Add($"Bảng sẽ được rebuild (copy {t.RowCount:N0} dòng sang bảng mới).");
        }

        // Indexes / PK / UQ
        bool IdxIgnored(IndexDef i) => o.IgnoreIndexes && !i.IsConstraint;
        var droppedCols = new HashSet<string>(p.Drop.Select(c => c.Name), CI);
        var sIdx = s.Indexes.Where(i => !IdxIgnored(i)).GroupBy(i => IdxKey(i, o)).ToDictionary(g => g.Key, g => g.First());
        var tIdxKeys = new HashSet<string>();
        foreach (var ti in t.Indexes)
        {
            bool touch = Mentions(ti.Filter, affected) || ti.AllColumns.Any(affected.Contains);
            if (IdxIgnored(ti))
            {   // bỏ qua so sánh, nhưng nếu chạm cột bị đổi thì drop & tạo lại bản của Target
                if (touch) { p.DropIdx.Add(ti); if (!ti.AllColumns.Any(droppedCols.Contains)) p.AddIdx.Add(ti); }
                continue;
            }
            var k = IdxKey(ti, o); tIdxKeys.Add(k);
            sIdx.TryGetValue(k, out var si);
            bool same = si != null && Ddl.IndexSig(si) == Ddl.IndexSig(ti) && SameName(si.IsSystemNamed, si.Name, ti.IsSystemNamed, ti.Name, o, ti.IsConstraint);
            if (!same)
            {
                p.DropIdx.Add(ti);
                p.Details.Add(si == null ? $"- {IdxLabel(ti)}" : $"~ {IdxLabel(si)}");
                if (si != null) p.AddIdx.Add(si);
            }
            else if (touch) { p.DropIdx.Add(ti); p.AddIdx.Add(si); }
            else if (!SameStorage(si, ti, o))
            {
                p.IdxState.Add((si, ti));
                string St(IndexDef i) => i.IsDisabled ? "DISABLED" : $"nén {i.Compression ?? "NONE"}, fill factor {(i.FillFactor == 0 ? 100 : i.FillFactor)}";
                p.Details.Add($"~ {IdxLabel(ti)}: {St(ti)} → {St(si)}");
            }
        }
        foreach (var si in s.Indexes.Where(i => !IdxIgnored(i) && !tIdxKeys.Contains(IdxKey(i, o))))
        {
            p.AddIdx.Add(si); p.Details.Add($"+ {IdxLabel(si)}");
        }

        // XML index phụ thuộc clustered PK và primary XML index
        if (p.DropIdx.Any(i => i.IsPrimaryKey || (i.IsXml && i.XmlPrimary == null)))
            foreach (var xi in t.Indexes.Where(i => i.IsXml && !p.DropIdx.Contains(i)).ToList())
            {
                p.DropIdx.Add(xi); p.IdxState.RemoveAll(x => x.T == xi);
                var keep = o.IgnoreIndexes ? xi : s.Indexes.FirstOrDefault(i => IdxKey(i, o) == IdxKey(xi, o));
                if (keep != null && !p.AddIdx.Contains(keep) && !keep.AllColumns.Any(droppedCols.Contains)) p.AddIdx.Add(keep);
            }
        if (!o.IgnoreStorage && s.Compression != t.Compression && !s.Indexes.Concat(t.Indexes).Any(i => i.TypeDesc.StartsWith("CLUSTERED")))
        {
            p.HeapCompression = true; p.Details.Add($"~ Nén dữ liệu (heap): {t.Compression ?? "NONE"} → {s.Compression ?? "NONE"}");
        }

        // Check
        var sChk = o.IgnoreChecks ? new Dictionary<string, CheckDef>() : s.Checks.GroupBy(c => ChkKey(c, o)).ToDictionary(g => g.Key, g => g.First());
        var tChkKeys = new HashSet<string>();
        foreach (var tc in t.Checks)
        {
            if (o.IgnoreChecks)
            {
                if (Mentions(tc.Definition, affected)) { p.DropChk.Add(tc); if (!Mentions(tc.Definition, droppedCols)) p.AddChk.Add(tc); }
                continue;
            }
            var k = ChkKey(tc, o); tChkKeys.Add(k);
            sChk.TryGetValue(k, out var sc);
            bool same = sc != null && Ddl.CheckSig(sc) == Ddl.CheckSig(tc);
            if (!same) { p.DropChk.Add(tc); p.Details.Add(sc == null ? $"- CHECK {tc.Name}" : $"~ CHECK {sc.Name}"); if (sc != null) p.AddChk.Add(sc); }
            else if (Mentions(tc.Definition, affected)) { p.DropChk.Add(tc); p.AddChk.Add(sc); }
        }
        foreach (var sc in s.Checks.Where(c => !o.IgnoreChecks && !tChkKeys.Contains(ChkKey(c, o)))) { p.AddChk.Add(sc); p.Details.Add($"+ CHECK {sc.Definition}"); }

        // Default (theo cột)
        var addCols = new HashSet<string>(p.Add.Select(c => c.Name), CI);
        foreach (var td in t.Defaults)
        {
            var sd = s.DefaultFor(td.Column);
            bool same = sd != null && Ddl.DefaultSig(sd) == Ddl.DefaultSig(td) && SameName(sd.IsSystemNamed, sd.Name, td.IsSystemNamed, td.Name, o);
            if (!same)
            {
                p.DropDef.Add(td);
                p.Details.Add(sd == null ? $"- DEFAULT {td.Definition} cho {Ddl.Q(td.Column)}" : $"~ DEFAULT cho {Ddl.Q(td.Column)}: {td.Definition} → {sd.Definition}");
                if (sd != null && s.Col(sd.Column) != null) p.AddDef.Add(sd);
            }
            else if (affected.Contains(td.Column)) { p.DropDef.Add(td); if (!p.Drop.Any(c => CI.Equals(c.Name, td.Column))) p.AddDef.Add(sd); }
        }
        foreach (var sd in s.Defaults.Where(d => t.DefaultFor(d.Column) == null && !addCols.Contains(d.Column)))
        {
            p.AddDef.Add(sd); p.Details.Add($"+ DEFAULT {sd.Definition} cho {Ddl.Q(sd.Column)}");
        }
        return p;
    }

    static void PlanTemporal(TablePlan p)
    {
        var s = p.S; var t = p.T;
        if (!s.IsTemporal && !t.IsTemporal) return;
        if (s.IsTemporal && t.IsTemporal)
        {
            if (!CI.Equals(s.PeriodStart, t.PeriodStart) || !CI.Equals(s.PeriodEnd, t.PeriodEnd)) { p.Blocked = "Hai bên dùng cột period khác nhau."; return; }
            if (!CI.Equals(s.HistoryFullName, t.HistoryFullName)) { p.Blocked = $"Bảng lịch sử khác tên ({t.HistorySchema}.{t.HistoryTable} → {s.HistorySchema}.{s.HistoryTable})."; return; }
            if (s.Retention != t.Retention) { p.Temporal = "set"; p.Details.Add($"~ Thời hạn lưu lịch sử: {t.Retention ?? "vô hạn"} → {s.Retention ?? "vô hạn"}"); }
            return;
        }
        if (t.IsTemporal)
        {
            p.Temporal = "off"; p.Details.Add($"- SYSTEM_VERSIONING (bảng lịch sử {t.HistorySchema}.{t.HistoryTable} được giữ lại như bảng thường)");
            return;
        }
        p.Details.Add($"+ SYSTEM_VERSIONING (bảng lịch sử {s.HistorySchema}.{s.HistoryTable})");
        if (t.Col(s.PeriodStart) != null || t.Col(s.PeriodEnd) != null) { p.Blocked = $"Target đã có cột {s.PeriodStart} / {s.PeriodEnd} dạng thường: cần chuyển sang temporal thủ công."; return; }
        p.Temporal = "on";
        p.Add.RemoveAll(c => c.GeneratedAlways > 0);   // thêm cùng PERIOD trong một lệnh
    }

    /// <summary>CHECK / computed column tham chiếu cột đổi tên chặn sp_rename -> drop trước, tạo lại sau.</summary>
    static void AttachColumnRenames(TablePlan p, List<RenameOp> cr)
    {
        p.ColRenames.AddRange(cr);
        if (p.Rebuild) return;
        var names = new HashSet<string>(cr.Select(x => x.NewName), CI);
        foreach (var chk in p.T.Checks.Where(c => Mentions(c.Definition, names) && !p.DropChk.Contains(c)).ToList())
        {
            p.DropChk.Add(chk);
            if (!p.AddChk.Any(a => CI.Equals(a.Name, chk.Name) || Ddl.CheckSig(a) == Ddl.CheckSig(chk)))
                p.AddChk.Add(p.S.Checks.FirstOrDefault(c => Ddl.CheckSig(c) == Ddl.CheckSig(chk)) ?? chk);
        }
        foreach (var tc in p.T.Columns.Where(c => c.IsComputed && Mentions(c.ComputedDef, names)).ToList())
        {
            if (p.Recreate.Any(x => CI.Equals(x.T.Name, tc.Name)) || p.Drop.Any(x => CI.Equals(x.Name, tc.Name))) continue;
            var sc = p.S.Col(tc.Name);
            if (sc != null) p.Recreate.Add((sc, tc));
        }
    }

    static string IdxLabel(IndexDef i) =>
        (i.IsXml ? "XML INDEX" : i.IsPrimaryKey ? "PRIMARY KEY" : i.IsUniqueConstraint ? "UNIQUE" : (i.IsUnique ? "UNIQUE INDEX" : "INDEX")) +
        (i.IsSystemNamed ? "" : " " + i.Name) + " (" + string.Join(", ", i.KeyColumns.Select(k => k.Name)) + ")";

    static List<string> FkDetails(TableDef s, TableDef t, CompareOptions o)
    {
        var list = new List<string>();
        var sMap = s.ForeignKeys.GroupBy(f => FkKey(f, o)).ToDictionary(g => g.Key, g => g.First());
        var tKeys = new HashSet<string>();
        foreach (var tf in t.ForeignKeys)
        {
            var k = FkKey(tf, o); tKeys.Add(k);
            if (!sMap.TryGetValue(k, out var sf)) list.Add($"- FOREIGN KEY {tf.Name}");
            else if (Ddl.FkSig(sf) != Ddl.FkSig(tf)) list.Add($"~ FOREIGN KEY {sf.Name}");
        }
        foreach (var sf in s.ForeignKeys.Where(f => !tKeys.Contains(FkKey(f, o)))) list.Add($"+ FOREIGN KEY {(sf.IsSystemNamed ? "" : sf.Name + " ")}→ {sf.RefSchema}.{sf.RefTable}");
        return list;
    }

    // ===================================================================== SCRIPT GENERATION
    public static string GenerateScript(SchemaCompareResult r, ICollection<string> selectedIds)
    {
        var o = r.Options; var src = r.Source; var tgt = r.Target;
        var sel = new HashSet<string>(selectedIds ?? r.Items.Where(i => i.Status != DiffStatus.Identical).Select(i => i.Id), CI);
        if (o.IncludeDependencies) sel.UnionWith(ExpandSelection(r, sel).Keys);
        var items = r.Items.Where(i => sel.Contains(i.Id) && i.Status != DiffStatus.Identical).ToList();

        var sb = new StringBuilder();
        void Sec(string title) => sb.Append("\n-- ").Append(new string('=', 70)).Append("\n-- ").Append(title).Append("\n-- ").Append(new string('=', 70)).Append('\n');
        void L(string s) => sb.Append(s).Append('\n');
        void Go() => sb.Append("GO\n");

        L("/*");
        L("  SqlSync – SCHEMA SYNC SCRIPT");
        L($"  Source : {src.Label}  (SQL {src.ProductVersion})");
        L($"  Target : {tgt.Label}  (SQL {tgt.ProductVersion})");
        L($"  Đối tượng: {items.Count}");
        L($"  Tạo lúc: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        L("  Chạy script này trên TARGET để cấu trúc Target giống Source.");
        L("  Lưu ý: backup Target trước khi chạy.");
        L("*/");
        L($"USE {Ddl.Q(tgt.Database)};");
        Go();
        L("SET NOCOUNT ON;");
        L("SET XACT_ABORT ON;");
        L("SET ANSI_NULLS ON;");
        L("SET QUOTED_IDENTIFIER ON;");
        L("SET ANSI_PADDING ON;");
        L("SET ANSI_WARNINGS ON;");
        L("SET CONCAT_NULL_YIELDS_NULL ON;");
        L("SET ARITHABORT ON;");
        Go();

        // --- 0. Đổi tên (sp_rename) – chạy trước mọi bước khác
        var selTableIds = new HashSet<string>(items.Where(i => i.Type == "Table").Select(i => Keys.Of(i.Schema, i.Name)), CI);
        var ren = r.Renames.Where(x => x.Kind == "table" && selTableIds.Contains(x.TableKey)).ToList();
        if (ren.Count > 0)
        {
            Sec("0. ĐỔI TÊN (giữ nguyên dữ liệu)");
            foreach (var x in ren.Where(x => x.Kind == "table"))
            {
                L(Ddl.RenameTable(x.OldSchema, x.OldName, x.NewName));
                if (!CI.Equals(x.OldSchema, x.Schema))
                {
                    L($"IF SCHEMA_ID(N'{x.Schema.Replace("'", "''")}') IS NULL EXEC(N'CREATE SCHEMA {Ddl.Q(x.Schema).Replace("'", "''")}');");
                    L($"ALTER SCHEMA {Ddl.Q(x.Schema)} TRANSFER {Ddl.Q(x.OldSchema)}.{Ddl.Q(x.NewName)};");
                }
            }
            Go();
        }

        // --- phân loại bảng
        var tablesCreate = items.Where(i => i.Type == "Table" && i.Status == DiffStatus.OnlyInSource).Select(i => src.Tables[Keys.Of(i.Schema, i.Name)]).ToList();
        var tablesDrop = items.Where(i => i.Type == "Table" && i.Status == DiffStatus.OnlyInTarget).Select(i => tgt.Tables[Keys.Of(i.Schema, i.Name)]).ToList();
        var tablesAlter = items.Where(i => i.Type == "Table" && i.Status == DiffStatus.Different).Select(i => r.Plans[Keys.Of(i.Schema, i.Name)]).ToList();
        var blocked = tablesAlter.Where(p => p.Blocked != null).ToList();
        tablesAlter.RemoveAll(p => p.Blocked != null);

        var dropKeys = new HashSet<string>(tablesDrop.Select(t => t.Key), CI);
        var createKeys = new HashSet<string>(tablesCreate.Select(t => t.Key), CI);
        var selTableKeys = new HashSet<string>(tablesAlter.Select(p => p.S.Key).Concat(createKeys).Concat(dropKeys), CI);
        var rebuildKeys = new HashSet<string>(tablesAlter.Where(p => p.Rebuild).Select(p => p.S.Key), CI);
        var touched = new HashSet<string>(tablesAlter.Where(p => p.Rebuild || p.Drop.Count + p.Alter.Count + p.Recreate.Count + p.DropIdx.Count > 0).Select(p => p.S.Key).Concat(dropKeys), CI);

        // Bảng sẽ tồn tại ở Target sau khi sync
        bool ExistsAfter(string key) => (tgt.Tables.ContainsKey(key) && !dropKeys.Contains(key)) || createKeys.Contains(key);

        // --- FK: drop
        var fkDrop = new List<ForeignKeyDef>();
        var fkReAddTarget = new List<ForeignKeyDef>(); // FK target bị drop do "touched" nhưng bảng cha không được chọn -> tạo lại như cũ
        foreach (var tt in tgt.Tables.Values)
        {
            foreach (var f in tt.ForeignKeys)
            {
                bool parentSel = selTableKeys.Contains(f.TableKey);
                ForeignKeyDef sf = null;
                if (src.Tables.TryGetValue(f.TableKey, out var st)) sf = st.ForeignKeys.FirstOrDefault(x => FkKey(x, o) == FkKey(f, o));
                bool differs = sf == null || Ddl.FkSig(sf) != Ddl.FkSig(f);
                bool isTouched = touched.Contains(f.TableKey) || touched.Contains(f.RefKey);
                if (parentSel && differs && !o.IgnoreForeignKeys) fkDrop.Add(f);
                else if (isTouched)
                {
                    fkDrop.Add(f);
                    bool colsGone = r.Plans.TryGetValue(f.TableKey, out var pp) && pp.Drop.Any(c => f.Columns.Contains(c.Name, CI))
                                 || r.Plans.TryGetValue(f.RefKey, out var pr) && pr.Drop.Any(c => f.RefColumns.Contains(c.Name, CI));
                    if ((!parentSel || o.IgnoreForeignKeys) && !dropKeys.Contains(f.TableKey) && !dropKeys.Contains(f.RefKey) && !colsGone) fkReAddTarget.Add(f);
                }
            }
        }
        // --- FK: add (từ source)
        var fkAdd = new List<ForeignKeyDef>();
        var droppedFkIds = new HashSet<string>(fkDrop.Select(f => f.TableKey + "|" + FkKey(f, o)), CI);
        foreach (var st in src.Tables.Values.Where(t => selTableKeys.Contains(t.Key) && !o.IgnoreForeignKeys))
        {
            tgt.Tables.TryGetValue(st.Key, out var tt);
            foreach (var f in st.ForeignKeys)
            {
                if (!ExistsAfter(f.RefKey)) continue;
                var tf = tt?.ForeignKeys.FirstOrDefault(x => FkKey(x, o) == FkKey(f, o));
                bool need = tf == null || Ddl.FkSig(tf) != Ddl.FkSig(f) || droppedFkIds.Contains(f.TableKey + "|" + FkKey(f, o));
                if (need) fkAdd.Add(f);
            }
        }

        if (fkDrop.Count > 0)
        {
            Sec("1. DROP FOREIGN KEY");
            foreach (var f in fkDrop.Where(f => !(dropKeys.Contains(f.TableKey)))) L(Ddl.DropFk(f));
            // FK nằm trên bảng sẽ bị drop: drop luôn để tránh lỗi thứ tự
            foreach (var f in fkDrop.Where(f => dropKeys.Contains(f.TableKey))) L(Ddl.DropFk(f));
            Go();
        }

        // --- Modules
        var modItems = items.Where(i => i.Id.StartsWith("Module:")).ToList();
        var modDrop = new List<ModuleDef>();
        var modCreate = new List<(ModuleDef M, bool OrAlter)>();
        var viewIdxOnly = new List<(ModuleDef S, ModuleDef T)>(); // view chỉ khác index
        foreach (var i in modItems)
        {
            var key = Keys.Of(i.Schema, i.Name);
            src.Modules.TryGetValue(key, out var sm); tgt.Modules.TryGetValue(key, out var tm);
            if (i.Status == DiffStatus.OnlyInTarget)
            {
                if (tm.Type == "TR" && tm.ParentKey != null && dropKeys.Contains(tm.ParentKey)) continue; // trigger mất cùng bảng
                modDrop.Add(tm);
            }
            else if (i.Status == DiffStatus.OnlyInSource) { if (sm.Definition != null) modCreate.Add((sm, false)); }
            else
            {
                if (sm.Definition == null) continue;
                bool parentRebuilt = sm.Type == "TR" && rebuildKeys.Contains(sm.ParentKey ?? "");
                bool sameCode = Ddl.NormalizeModule(sm.Definition, new CompareOptions { IgnoreWhitespace = false }) == Ddl.NormalizeModule(tm.Definition, new CompareOptions { IgnoreWhitespace = false })
                                && sm.AnsiNulls == tm.AnsiNulls && sm.QuotedIdentifier == tm.QuotedIdentifier && sm.Type == tm.Type && sm.IsDisabled == tm.IsDisabled;
                if (sameCode && sm.Type == "V") { viewIdxOnly.Add((sm, tm)); continue; }
                if (sameCode && sm.Type is "TR" or "DT") { modCreate.Add((sm, true)); continue; }
                if (!parentRebuilt && sm.Type == tm.Type && Ddl.ToAlter(sm.Definition) != null) modCreate.Add((sm, true));
                else { if (!parentRebuilt) modDrop.Add(tm); modCreate.Add((sm, false)); }
            }
        }
        // Trigger của bảng bị rebuild phải tạo lại
        foreach (var sm in src.Modules.Values.Where(m => m.Type == "TR" && m.ParentKey != null && rebuildKeys.Contains(m.ParentKey) && m.Definition != null))
            if (!modCreate.Any(x => CI.Equals(x.M.Key, sm.Key))) modCreate.Add((sm, false));

        // Module SCHEMABINDING (vd indexed view) tham chiếu bảng bị đổi cột / rebuild / drop -> phải drop trước, tạo lại sau
        var colTouched = new HashSet<string>(tablesAlter.Where(p => p.Rebuild || p.Drop.Count + p.Alter.Count + p.Recreate.Count + p.ColRenames.Count > 0).Select(p => p.S.Key).Concat(dropKeys), CI);
        var boundSet = new HashSet<string>(CI);
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var m in tgt.Modules.Values.Where(m => m.IsSchemaBound && !boundSet.Contains(m.Key)))
                if (tgt.Dependencies.Any(d => CI.Equals(d.From, m.Key) && (colTouched.Contains(d.To) || boundSet.Contains(d.To)))) { boundSet.Add(m.Key); grew = true; }
        }
        foreach (var k in boundSet)
        {
            var tm = tgt.Modules[k];
            if (!modDrop.Any(x => CI.Equals(x.Key, k))) modDrop.Add(tm);
            var idx = modCreate.FindIndex(x => CI.Equals(x.M.Key, k));
            if (idx >= 0) modCreate[idx] = (modCreate[idx].M, false);
            else if (!modItems.Any(i => i.Status == DiffStatus.OnlyInTarget && CI.Equals(Keys.Of(i.Schema, i.Name), k)))
                modCreate.Add((src.Modules.TryGetValue(k, out var sm) && sm.Definition != null ? sm : tm, false));
            viewIdxOnly.RemoveAll(x => CI.Equals(x.T.Key, k));
        }

        // --- User-defined type: đổi định nghĩa -> drop module phụ thuộc, drop type, tạo lại
        var typeItems = items.Where(i => i.Type == "UserType").ToList();
        var typeChange = new List<DiffItem>(); var typeSkip = new List<string>();
        foreach (var i in typeItems.Where(i => i.Status == DiffStatus.Different))
        {
            var tk = "type:" + Keys.Of(i.Schema, i.Name);
            var users = tgt.Dependencies.Where(d => CI.Equals(d.To, tk)).Select(d => d.From).Distinct(CI).ToList();
            var blockers = users.Where(u => (tgt.Tables.ContainsKey(u) && !dropKeys.Contains(u)) || tgt.UserTypes.ContainsKey(u)).ToList();
            if (blockers.Count > 0) { typeSkip.Add($"-- BỎ QUA đổi type {i.Schema}.{i.Name}: đang được dùng bởi {string.Join(", ", blockers)} (cần đổi thủ công)"); continue; }
            typeChange.Add(i);
            foreach (var u in users.Where(tgt.Modules.ContainsKey))
            {
                var tm = tgt.Modules[u];
                if (!modDrop.Any(x => CI.Equals(x.Key, u))) modDrop.Add(tm);
                var ix = modCreate.FindIndex(x => CI.Equals(x.M.Key, u));
                if (ix >= 0) modCreate[ix] = (modCreate[ix].M, false);
                else if (!modItems.Any(x => x.Status == DiffStatus.OnlyInTarget && CI.Equals(Keys.Of(x.Schema, x.Name), u)))
                    modCreate.Add((src.Modules.TryGetValue(u, out var sm2) && sm2.Definition != null ? sm2 : tm, false));
            }
        }

        if (modDrop.Count > 0)
        {
            Sec("2. DROP VIEW / PROCEDURE / FUNCTION / TRIGGER");
            foreach (var m in TopoSort(modDrop, tgt.Dependencies).AsEnumerable().Reverse()) L(Ddl.DropModule(m));
            Go();
        }

        if (typeChange.Count + typeSkip.Count > 0)
        {
            Sec("2b. DROP TYPE (định nghĩa thay đổi – tạo lại ở bước 5b)");
            foreach (var x in typeSkip) L(x);
            foreach (var i in typeChange) L($"DROP TYPE {Ddl.Q(i.Schema)}.{Ddl.Q(i.Name)};");
            Go();
        }

        // --- Synonym / Sequence drop
        var synItems = items.Where(i => i.Type == "Synonym").ToList();
        var seqItems = items.Where(i => i.Type == "Sequence").ToList();
        var synDrops = synItems.Where(i => i.Status != DiffStatus.OnlyInSource).ToList();
        var seqDrops = seqItems.Where(i => i.Status == DiffStatus.Different && SeqTypeChanged(src, tgt, i)).ToList();
        var seqDropsLate = seqItems.Where(i => i.Status == DiffStatus.OnlyInTarget).ToList(); // sau khi default đã được drop
        if (synDrops.Count + seqDrops.Count > 0)
        {
            Sec("3. DROP SYNONYM / SEQUENCE");
            foreach (var i in synDrops) L($"DROP SYNONYM {Ddl.Q(i.Schema)}.{Ddl.Q(i.Name)};");
            foreach (var i in seqDrops) L($"DROP SEQUENCE {Ddl.Q(i.Schema)}.{Ddl.Q(i.Name)};");
            Go();
        }

        if (tablesDrop.Count > 0)
        {
            Sec("4. DROP TABLE (chỉ có ở Target)");
            foreach (var t in tablesDrop)
            {
                if (t.IsTemporal) L(Ddl.VersioningOff(t));
                L($"DROP TABLE {t.FullName};");
                if (t.IsTemporal) L($"DROP TABLE {t.HistoryFullName};");
            }
            Go();
        }

        var typeDrops = typeItems.Where(i => i.Status == DiffStatus.OnlyInTarget).ToList();

        var schemaCreate = items.Where(i => i.Type == "Schema" && i.Status == DiffStatus.OnlyInSource).ToList();
        // tự thêm schema cần cho các object mới dù user không chọn
        var neededSchemas = tablesCreate.Select(t => t.Schema).Concat(modCreate.Where(m => m.M.Type != "DT").Select(m => m.M.Schema))
            .Concat(tablesCreate.Concat(tablesAlter.Where(p => p.Temporal == "on").Select(p => p.S)).Where(t => t.IsTemporal).Select(t => t.HistorySchema))
            .Concat(seqItems.Concat(synItems).Concat(typeItems).Where(i => i.Status != DiffStatus.OnlyInTarget).Select(i => i.Schema))
            .Where(s => !tgt.Schemas.Contains(s, CI) && !CI.Equals(s, "dbo")).Distinct(CI);
        var allSchemas = schemaCreate.Select(i => i.Name).Union(neededSchemas, CI).ToList();
        if (allSchemas.Count > 0)
        {
            Sec("5. CREATE SCHEMA");
            foreach (var s in allSchemas) { L($"IF SCHEMA_ID(N'{s.Replace("'", "''")}') IS NULL EXEC(N'CREATE SCHEMA {Ddl.Q(s).Replace("'", "''")}');"); }
            Go();
        }

        var typeCreate = typeItems.Where(i => i.Status == DiffStatus.OnlyInSource).Concat(typeChange)
            .Select(i => src.UserTypes[Keys.Of(i.Schema, i.Name)]).OrderBy(u => u.IsTable ? 1 : 0).ToList();
        if (typeCreate.Count > 0)
        {
            Sec("5b. CREATE TYPE");
            foreach (var u in typeCreate) L(Ddl.CreateUserType(u));
            Go();
        }
        var (princCreate, princDrop) = PrincipalScripts(r, items);
        if (princCreate.Count > 0)
        {
            Sec("5c. USER / ROLE");
            foreach (var x in princCreate) L(x);
            Go();
        }

        var seqCreate = seqItems.Where(i => i.Status == DiffStatus.OnlyInSource || (i.Status == DiffStatus.Different && seqDrops.Contains(i))).ToList();
        var seqAlter = seqItems.Where(i => i.Status == DiffStatus.Different && !seqDrops.Contains(i)).ToList();
        if (seqCreate.Count + seqAlter.Count > 0)
        {
            Sec("6. SEQUENCE");
            foreach (var i in seqCreate) L(Ddl.CreateSequence(src.Sequences[Keys.Of(i.Schema, i.Name)]));
            foreach (var i in seqAlter) L(Ddl.AlterSequence(src.Sequences[Keys.Of(i.Schema, i.Name)]));
            Go();
        }

        if (tablesAlter.Count + blocked.Count > 0)
        {
            Sec("7. ALTER TABLE");
            foreach (var p in blocked) L($"-- BỎ QUA {p.T.FullName}: {p.Blocked}");
            foreach (var p in tablesAlter) ScriptAlterTable(sb, p, o);
        }

        if (tablesCreate.Count > 0)
        {
            Sec("8. CREATE TABLE");
            foreach (var t in tablesCreate)
            {
                L($"-- {t.FullName}");
                L(Ddl.CreateTableOnly(t, o));
                foreach (var s in Ddl.TableConstraints(t, o.NoCheckNewConstraints, o)) L(s);
                Go();
            }
        }

        if (typeDrops.Count > 0)
        {   // sau khi cột / bảng / module dùng type đã được drop
            Sec("8a. DROP TYPE (chỉ có ở Target)");
            foreach (var i in typeDrops) L($"DROP TYPE {Ddl.Q(i.Schema)}.{Ddl.Q(i.Name)};");
            Go();
        }

        if (seqDropsLate.Count > 0)
        {
            Sec("8b. DROP SEQUENCE (chỉ có ở Target)");
            foreach (var i in seqDropsLate) L($"DROP SEQUENCE {Ddl.Q(i.Schema)}.{Ddl.Q(i.Name)};");
            Go();
        }

        if (fkAdd.Count + fkReAddTarget.Count > 0)
        {
            Sec("9. CREATE FOREIGN KEY");
            foreach (var f in fkAdd) L(Ddl.AddFk(f, o.NoCheckNewConstraints));
            foreach (var f in fkReAddTarget) L(Ddl.AddFk(f, o.NoCheckNewConstraints));
            Go();
        }

        var synCreate = synItems.Where(i => i.Status != DiffStatus.OnlyInTarget).ToList();
        if (synCreate.Count > 0)
        {
            Sec("10. CREATE SYNONYM");
            foreach (var i in synCreate) L(Ddl.CreateSynonym(src.Synonyms[Keys.Of(i.Schema, i.Name)]));
            Go();
        }

        if (modCreate.Count > 0)
        {
            Sec("11. CREATE / ALTER VIEW, FUNCTION, PROCEDURE, TRIGGER");
            var orAlter = modCreate.ToDictionary(x => x.M.Key, x => x.OrAlter, CI);
            foreach (var m in TopoSort(modCreate.Select(x => x.M).ToList(), src.Dependencies))
            {
                L($"-- {m.TypeDesc}: {m.FullName}");
                var body = orAlter[m.Key] ? Ddl.ToAlter(m.Definition) : m.Definition;
                L(Ddl.ModuleBatch(m, body));
                if (m.Type == "V" && m.Indexes.Count > 0)
                {   // ALTER/CREATE VIEW xóa mọi index trên view -> tạo lại
                    foreach (var x in Ddl.ViewIndexes(m)) L(x);
                    L("GO");
                }
                if (m.Type == "DT") L($"{(m.IsDisabled ? "DISABLE" : "ENABLE")} TRIGGER {m.FullName} ON DATABASE;\nGO");
                if (m.Type == "TR")
                {
                    var parent = src.Tables.TryGetValue(m.ParentKey ?? "", out var pt) ? pt.FullName : (m.ParentName == null ? null : Ddl.Q(m.ParentSchema) + "." + Ddl.Q(m.ParentName));
                    if (parent != null) L($"{(m.IsDisabled ? "DISABLE" : "ENABLE")} TRIGGER {m.FullName} ON {parent};\nGO");
                }
            }
        }

        if (viewIdxOnly.Count > 0)
        {
            Sec("11b. INDEX TRÊN VIEW");
            foreach (var (sv, tv) in viewIdxOnly)
            {
                bool Same(IndexDef a, IndexDef b) => a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase) && Ddl.ViewIdxSig(a, o) == Ddl.ViewIdxSig(b, o);
                var drop = tv.Indexes.Where(x => !sv.Indexes.Any(y => Same(x, y))).OrderBy(x => x.TypeDesc.StartsWith("CLUSTERED") ? 1 : 0).ToList();
                // drop clustered index -> mất mọi nonclustered: tạo lại tất cả
                var add = drop.Any(x => x.TypeDesc.StartsWith("CLUSTERED")) ? sv.Indexes : sv.Indexes.Where(x => !tv.Indexes.Any(y => Same(x, y))).ToList();
                foreach (var x in drop) L($"DROP INDEX {Ddl.Q(x.Name)} ON {tv.FullName};");
                foreach (var x in Ddl.ViewIndexes(sv, add)) L(x);
            }
            Go();
        }

        if (o.RefreshViews && touched.Count > 0)
        {
            var recreated = new HashSet<string>(modCreate.Select(x => x.M.Key).Concat(modDrop.Select(m => m.Key)), CI);
            var views = tgt.Modules.Values.Where(m => m.Type == "V" && !m.IsSchemaBound && !recreated.Contains(m.Key)
                         && tgt.Dependencies.Any(d => CI.Equals(d.From, m.Key) && touched.Contains(d.To) && !dropKeys.Contains(d.To))).ToList();
            if (views.Count > 0)
            {
                Sec("12. REFRESH VIEW phụ thuộc bảng đã thay đổi");
                foreach (var v in views) L($"EXEC sp_refreshview N'{v.FullName.Replace("'", "''")}';");
                Go();
            }
        }

        var schemaDrop = items.Where(i => i.Type == "Schema" && i.Status == DiffStatus.OnlyInTarget).ToList();
        if (schemaDrop.Count > 0)
        {
            Sec("13. DROP SCHEMA (chỉ có ở Target)");
            foreach (var i in schemaDrop) L($"DROP SCHEMA {Ddl.Q(i.Name)};");
            Go();
        }

        // object bị drop rồi tạo lại -> cần cấp lại quyền / extended property
        var recreatedObjs = new HashSet<string>(rebuildKeys, CI);
        foreach (var m in modDrop.Where(m => modCreate.Any(x => CI.Equals(x.M.Key, m.Key)))) recreatedObjs.Add(m.Key);
        foreach (var i in typeChange) recreatedObjs.Add("type:" + Keys.Of(i.Schema, i.Name));
        var droppedObjs = new HashSet<string>(dropKeys.Concat(modDrop.Where(m => !recreatedObjs.Contains(m.Key)).Select(m => m.Key))
            .Concat(typeDrops.Select(i => "type:" + Keys.Of(i.Schema, i.Name))), CI);
        ScriptExtrasTail(sb, r, items, recreatedObjs, droppedObjs, Sec);

        if (princDrop.Count > 0)
        {
            Sec("16. DROP USER / ROLE (chỉ có ở Target)");
            foreach (var x in princDrop) L(x);
            Go();
        }

        L("\n-- Hoàn tất");
        return sb.ToString();
    }

    /// <summary>
    /// Tự thêm các đối tượng phụ thuộc cần thiết (giống "Include dependencies" của Redgate).
    /// Trả về id -> lý do.
    /// </summary>
    public static Dictionary<string, string> ExpandSelection(SchemaCompareResult r, ICollection<string> selected)
    {
        var added = new Dictionary<string, string>(CI);
        var byKey = new Dictionary<string, DiffItem>(CI);
        foreach (var i in r.Items.Where(i => i.Type is not ("Schema" or "Permission" or "User" or "Role")))
            byKey[i.Type == "UserType" ? "type:" + Keys.Of(i.Schema, i.Name) : Keys.Of(i.Schema, i.Name)] = i;
        var princ = r.Items.Where(i => i.Type is "User" or "Role").ToDictionary(i => i.Name, i => i, CI);
        var sel = new HashSet<string>(selected, CI);
        var queue = new Queue<DiffItem>(r.Items.Where(i => sel.Contains(i.Id) && i.Status != DiffStatus.Identical));
        void Add(DiffItem d, string why)
        {
            if (d == null || d.Status == DiffStatus.Identical || sel.Contains(d.Id)) return;
            sel.Add(d.Id); added[d.Id] = why; queue.Enqueue(d);
        }
        while (queue.Count > 0)
        {
            var it = queue.Dequeue();
            var key = it.Type == "UserType" ? "type:" + Keys.Of(it.Schema, it.Name) : Keys.Of(it.Schema, it.Name);
            var label = $"{it.Type} {key}";
            if (it.Type == "Permission" && it.Status == DiffStatus.OnlyInSource)
            {
                var p = r.Source.Permissions.FirstOrDefault(x => "Perm:" + x.Id == it.Id);
                if (p != null && byKey.TryGetValue(p.OwnerKey, out var ow) && ow.Status == DiffStatus.OnlyInSource) Add(ow, "đối tượng được cấp quyền");
                if (p != null && princ.TryGetValue(p.Grantee, out var gp) && gp.Status == DiffStatus.OnlyInSource) Add(gp, "người được cấp quyền");
                continue;
            }
            if (it.Type is "Permission" or "User" or "Role") continue;
            if (it.Status is DiffStatus.OnlyInSource or DiffStatus.Different)
            {
                // object được tạo/sửa cần các object nó tham chiếu (ở Source) cũng được tạo/sửa
                foreach (var d in r.Source.Dependencies.Where(d => CI.Equals(d.From, key)))
                    if (byKey.TryGetValue(d.To, out var dep) && dep.Status is DiffStatus.OnlyInSource) Add(dep, $"được {label} tham chiếu");
                if (it.Type == "Table" && r.Source.Tables.TryGetValue(key, out var st) && !r.Options.IgnoreForeignKeys)
                    foreach (var f in st.ForeignKeys)
                        if (byKey.TryGetValue(f.RefKey, out var dep) && dep.Status == DiffStatus.OnlyInSource) Add(dep, $"FK từ {label}");
                if (r.Source.Modules.TryGetValue(key, out var sm) && sm.ParentKey != null && byKey.TryGetValue(sm.ParentKey, out var pt) && pt.Status == DiffStatus.OnlyInSource)
                    Add(pt, $"bảng cha của trigger {key}");
            }
            if (it.Status == DiffStatus.OnlyInTarget)
            {
                // object bị drop -> các object ở Target phụ thuộc vào nó (và cũng chỉ có ở Target) bị drop theo
                foreach (var d in r.Target.Dependencies.Where(d => CI.Equals(d.To, key)))
                    if (byKey.TryGetValue(d.From, out var dep) && dep.Status == DiffStatus.OnlyInTarget) Add(dep, $"phụ thuộc {label} (bị DROP)");
                if (it.Type == "Table")
                    foreach (var t in r.Target.Tables.Values)
                        foreach (var f in t.ForeignKeys.Where(f => CI.Equals(f.RefKey, key)))
                            if (byKey.TryGetValue(t.Key, out var dep) && dep.Status == DiffStatus.OnlyInTarget) Add(dep, $"có FK tới {label} (bị DROP)");
            }
            if (it.Type == "Schema" && it.Status == DiffStatus.OnlyInTarget)
                foreach (var o in r.Items.Where(x => x.Type != "Schema" && CI.Equals(x.Schema, it.Name) && x.Status == DiffStatus.OnlyInTarget))
                    Add(o, $"thuộc schema {it.Name} (bị DROP)");
        }
        return added;
    }

    static bool SeqTypeChanged(DbModel src, DbModel tgt, DiffItem i)
    {
        var k = Keys.Of(i.Schema, i.Name);
        return Ddl.SeqType(src.Sequences[k]) != Ddl.SeqType(tgt.Sequences[k]);
    }

    static void ScriptAlterTable(StringBuilder sb, TablePlan p, CompareOptions o)
    {
        void L(string s) => sb.Append(s).Append('\n');
        var t = p.T; var s = p.S;
        L($"-- {t.FullName}");
        foreach (var d in p.Details) L("--   " + d);

        if (p.Rebuild) { ScriptRebuild(sb, p, o); return; }

        if (p.Temporal == "off") { L(Ddl.VersioningOff(t)); L($"ALTER TABLE {t.FullName} DROP PERIOD FOR SYSTEM_TIME;"); L("GO"); }
        // drop phụ thuộc
        foreach (var i in p.DropIdx.OrderBy(i => i.IsPrimaryKey ? 3 : i.IsXml && i.XmlPrimary == null ? 1 : i.IsXml ? 0 : 2)) L(Ddl.DropIndex(t, i));
        foreach (var c in p.DropChk) L(Ddl.DropConstraint(t, c.Name));
        foreach (var d in p.DropDef) L(Ddl.DropConstraint(t, d.Name));
        // drop computed trước (có thể phụ thuộc cột thường)
        foreach (var (_, tc) in p.Recreate) L($"ALTER TABLE {t.FullName} DROP COLUMN {Ddl.Q(tc.Name)};");
        foreach (var x in p.ColRenames) L(Ddl.RenameColumn(t, x.OldName, x.NewName));
        foreach (var c in p.Drop.OrderByDescending(c => c.IsComputed)) L($"ALTER TABLE {t.FullName} DROP COLUMN {Ddl.Q(c.Name)};");

        foreach (var (sc, tc) in p.Alter)
        {
            if (!sc.Nullable && tc.Nullable)
            {
                var def = s.DefaultFor(sc.Name)?.Definition ?? Ddl.ZeroValue(sc);
                L($"UPDATE {t.FullName} SET {Ddl.Q(sc.Name)} = {def} WHERE {Ddl.Q(sc.Name)} IS NULL; -- chuẩn bị chuyển sang NOT NULL");
            }
            L($"ALTER TABLE {t.FullName} ALTER COLUMN {Ddl.ColumnDefinition(sc, o, includeIdentity: false, includeMask: false)};");
            if (sc.MaskFunction != null && !p.Mask.Any(x => CI.Equals(x.Col.Name, sc.Name))) p.Mask.Add((sc, false));   // ALTER COLUMN có thể làm mất mask
        }

        foreach (var c in p.Add.Where(c => !c.IsComputed))
        {
            var d = s.DefaultFor(c.Name);
            if (d != null)
                L($"ALTER TABLE {t.FullName} ADD {Ddl.ColumnDefinition(c, o)}{(d.IsSystemNamed ? "" : " CONSTRAINT " + Ddl.Q(d.Name))} DEFAULT {d.Definition}{(c.Nullable ? " WITH VALUES" : "")};");
            else if (!c.Nullable && !c.IsIdentity && !c.IsRowVersion)
            {
                var tmp = Ddl.Q($"DF_SqlSync_tmp_{t.Name}_{c.Name}");
                L($"ALTER TABLE {t.FullName} ADD {Ddl.ColumnDefinition(c, o)} CONSTRAINT {tmp} DEFAULT {Ddl.ZeroValue(c)};");
                L($"ALTER TABLE {t.FullName} DROP CONSTRAINT {tmp};");
            }
            else L($"ALTER TABLE {t.FullName} ADD {Ddl.ColumnDefinition(c, o)};");
        }
        foreach (var c in p.Add.Where(c => c.IsComputed).Concat(p.Recreate.Select(x => x.S)).OrderBy(c => c.Ordinal))
            L($"ALTER TABLE {t.FullName} ADD {Ddl.ColumnDefinition(c, o)};");
        // tách batch: CHECK/INDEX/DEFAULT tham chiếu cột vừa thêm/sửa phải compile ở batch sau
        if (p.Add.Count + p.Alter.Count + p.Recreate.Count + p.Drop.Count > 0 && p.AddDef.Count + p.AddIdx.Count + p.AddChk.Count > 0) sb.Append("GO\n");

        foreach (var (mc, drop) in p.Mask)
            L($"ALTER TABLE {t.FullName} ALTER COLUMN {Ddl.Q(mc.Name)} {(drop ? "DROP MASKED" : $"ADD MASKED WITH (FUNCTION = '{mc.MaskFunction.Replace("'", "''")}')")};");
        foreach (var d in p.AddDef) L(Ddl.AddDefault(s, d));
        if (p.HeapCompression) L($"ALTER TABLE {t.FullName} REBUILD WITH (DATA_COMPRESSION = {s.Compression ?? "NONE"});");
        foreach (var (si, ti) in p.IdxState) L(Ddl.AlterIndexState(t, si, ti));
        foreach (var i in Ddl.OrderIdx(p.AddIdx)) L(Ddl.CreateIndex(s, i));
        foreach (var c in p.AddChk) L(Ddl.AddCheck(s, c, o.NoCheckNewConstraints));
        if (p.Temporal == "on")
        {
            var a = s.Col(s.PeriodStart); var b = s.Col(s.PeriodEnd);
            string df(string x) => Ddl.Q($"DF_{s.Name}_{x}");
            var max = b.Scale == 0 ? "9999-12-31 23:59:59" : "9999-12-31 23:59:59." + new string('9', b.Scale);
            L($"ALTER TABLE {t.FullName} ADD {Ddl.ColumnDefinition(a, o)} CONSTRAINT {df(a.Name)} DEFAULT SYSUTCDATETIME(), {Ddl.ColumnDefinition(b, o)} CONSTRAINT {df(b.Name)} DEFAULT '{max}', PERIOD FOR SYSTEM_TIME ({Ddl.Q(a.Name)}, {Ddl.Q(b.Name)});");
            foreach (var x in new[] { a, b }) if (s.DefaultFor(x.Name) == null) L(Ddl.DropConstraint(t, $"DF_{s.Name}_{x.Name}"));
            L("GO");
        }
        if (p.Temporal == "on") L(Ddl.VersioningOn(s));
        if (p.Temporal == "set") L($"ALTER TABLE {t.FullName} SET (SYSTEM_VERSIONING = ON (HISTORY_RETENTION_PERIOD = {s.Retention ?? "INFINITE"}));");
        sb.Append("GO\n");
    }

    static void ScriptRebuild(StringBuilder sb, TablePlan p, CompareOptions o)
    {
        void L(string x) => sb.Append(x).Append('\n');
        var s = p.S; var t = p.T;
        var tmpName = "SqlSync_tmp_" + s.Name;
        var tmpFull = Ddl.Q(s.Schema) + "." + Ddl.Q(tmpName);
        L($"IF OBJECT_ID(N'{tmpFull.Replace("'", "''")}', N'U') IS NOT NULL DROP TABLE {tmpFull};");
        L(Ddl.CreateTableOnly(s, o, tmpFull, withDefaults: false));
        L("GO");

        var cols = new List<string>(); var exprs = new List<string>();
        foreach (var c in s.Columns.OrderBy(c => c.Ordinal).Where(c => !c.IsComputed && !c.IsRowVersion))
        {
            var tc = t.Col(c.Name);
            if (tc != null && !tc.IsComputed && !tc.IsRowVersion)
            {
                cols.Add(Ddl.Q(c.Name));
                exprs.Add(!c.Nullable && tc.Nullable && !c.IsIdentity
                    ? $"ISNULL({Ddl.Q(tc.Name)}, {s.DefaultFor(c.Name)?.Definition ?? Ddl.ZeroValue(c)})"
                    : Ddl.Q(tc.Name));
            }
            else if (!c.Nullable && !c.IsIdentity)
            {
                cols.Add(Ddl.Q(c.Name)); exprs.Add(s.DefaultFor(c.Name)?.Definition ?? Ddl.ZeroValue(c));
            }
        }
        bool identIns = s.Columns.Any(c => c.IsIdentity && t.Col(c.Name) != null && !t.Col(c.Name).IsComputed);
        // cột đổi tên: bảng vật lý vẫn mang tên cũ
        for (int k = 0; k < exprs.Count; k++)
            foreach (var x in p.ColRenames) exprs[k] = exprs[k].Replace(Ddl.Q(x.NewName), Ddl.Q(x.OldName));
        L($"IF EXISTS (SELECT 1 FROM {t.FullName})");
        L("BEGIN");
        if (identIns) L($"    SET IDENTITY_INSERT {tmpFull} ON;");
        L($"    INSERT INTO {tmpFull} ({string.Join(", ", cols)})");
        L($"    SELECT {string.Join(", ", exprs)} FROM {t.FullName} WITH (TABLOCKX);");
        if (identIns) L($"    SET IDENTITY_INSERT {tmpFull} OFF;");
        L("END");
        L($"DROP TABLE {t.FullName};");
        L($"EXEC sp_rename N'{tmpFull.Replace("'", "''")}', N'{s.Name.Replace("'", "''")}';");
        L("GO");
        foreach (var d in s.Defaults) L(Ddl.AddDefault(s, d));
        // index/check bị "bỏ qua" -> giữ bản của Target (nếu cột còn tồn tại)
        var rebuilt = new TableDef { Schema = s.Schema, Name = s.Name };
        rebuilt.Columns.AddRange(s.Columns);
        rebuilt.Indexes.AddRange(s.Indexes.Where(i => i.IsConstraint || !o.IgnoreIndexes));
        if (o.IgnoreIndexes) rebuilt.Indexes.AddRange(t.Indexes.Where(i => !i.IsConstraint && i.AllColumns.All(c => s.Col(c) != null)));
        rebuilt.Checks.AddRange(o.IgnoreChecks ? t.Checks : s.Checks);
        foreach (var x in Ddl.TableConstraints(rebuilt, o.NoCheckNewConstraints)) L(x);
        L("GO");
    }

    /// <summary>Sắp xếp module theo phụ thuộc (object được tham chiếu tạo trước).</summary>
    public static List<ModuleDef> TopoSort(List<ModuleDef> mods, List<DepRef> deps)
    {
        int Pri(ModuleDef m) => m.Type switch { "FN" or "IF" or "TF" => 1, "V" => 2, "P" => 3, "DT" => 5, _ => 4 };
        var set = mods.GroupBy(m => m.Key, CI).ToDictionary(g => g.Key, g => g.First(), CI);
        var indeg = set.Keys.ToDictionary(k => k, _ => 0, CI);
        var edges = set.Keys.ToDictionary(k => k, _ => new List<string>(), CI);
        foreach (var d in deps)
        {
            var from = d.From; var to = d.To;
            if (!set.ContainsKey(from) || !set.ContainsKey(to) || CI.Equals(from, to)) continue;
            edges[to].Add(from); indeg[from]++;
        }
        var ready = new SortedSet<(int, string)>(set.Values.Where(m => indeg[m.Key] == 0).Select(m => (Pri(m), m.Key)),
            Comparer<(int, string)>.Create((a, b) => a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : CI.Compare(a.Item2, b.Item2)));
        var result = new List<ModuleDef>();
        while (ready.Count > 0)
        {
            var cur = ready.Min; ready.Remove(cur);
            result.Add(set[cur.Item2]);
            foreach (var n in edges[cur.Item2]) if (--indeg[n] == 0) ready.Add((Pri(set[n]), n));
        }
        // chu trình (hiếm) -> thêm phần còn lại
        foreach (var m in set.Values.Where(m => !result.Contains(m)).OrderBy(Pri)) result.Add(m);
        return result;
    }
}
