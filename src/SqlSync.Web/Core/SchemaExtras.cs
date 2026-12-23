using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SqlSync.Core;

/// <summary>Đổi tên bảng / cột được phát hiện tự động hoặc khai báo tay.</summary>
public class RenameOp
{
    public string Kind { get; set; }      // table | column
    public string Schema { get; set; }    // schema mới của bảng
    public string Table { get; set; }     // tên bảng mới
    public string OldSchema { get; set; } // (table) schema cũ
    public string OldName { get; set; }
    public string NewName { get; set; }
    public bool Auto { get; set; }
    public string TableKey => Keys.Of(Schema, Table);
    public string Label => Kind == "table" ? $"{OldSchema}.{OldName} → {Schema}.{NewName}" : $"{Schema}.{Table}.{OldName} → {NewName}";
}

/// <summary>Khác biệt extended property của 1 object.</summary>
public class ExtDiff
{
    public List<ExtProp> Add = new(), Update = new(), Drop = new();
    public bool Any => Add.Count + Update.Count + Drop.Count > 0;
}

public static partial class SchemaComparer
{
    // ===================================================================== ĐỔI TÊN
    static string[] SplitName(string s) => s.Split('.').Select(x => x.Trim().Trim('[', ']')).Where(x => x.Length > 0).ToArray();

    /// <summary>Phát hiện đổi tên. hints: gợi ý (không chắc chắn) theo key bảng.</summary>
    public static List<RenameOp> DetectRenames(DbModel src, DbModel tgt, CompareOptions o, Dictionary<string, List<string>> hints)
    {
        var list = new List<RenameOp>();
        // 1) khai báo tay: "schema.old -> new" (bảng) | "schema.table.oldCol -> newCol" (cột, table = tên mới)
        foreach (var raw in o.RenameMap ?? new())
        {
            var parts = (raw ?? "").Split("->", 2);
            if (parts.Length < 2) continue;
            var a = SplitName(parts[0]); var b = SplitName(parts[1]);
            if (a.Length == 2 && b.Length >= 1)
            {
                var ns = b.Length == 2 ? b[0] : a[0]; var nn = b[^1];
                if (tgt.Tables.ContainsKey(Keys.Of(a[0], a[1])) && src.Tables.ContainsKey(Keys.Of(ns, nn)) && !tgt.Tables.ContainsKey(Keys.Of(ns, nn)))
                    list.Add(new RenameOp { Kind = "table", OldSchema = a[0], OldName = a[1], Schema = ns, Table = nn, NewName = nn });
            }
            else if (a.Length == 3 && b.Length >= 1)
                list.Add(new RenameOp { Kind = "column", Schema = a[0], Table = a[1], OldName = a[2], NewName = b[^1] });
        }

        // 2) bảng: cùng tập cột (tên + kiểu) -> đổi tên
        var renamedOld = new HashSet<string>(list.Where(r => r.Kind == "table").Select(r => Keys.Of(r.OldSchema, r.OldName)), CI);
        var renamedNew = new HashSet<string>(list.Where(r => r.Kind == "table").Select(r => r.TableKey), CI);
        var onlyS = src.Tables.Values.Where(t => !tgt.Tables.ContainsKey(t.Key) && !renamedNew.Contains(t.Key)).ToList();
        var onlyT = tgt.Tables.Values.Where(t => !src.Tables.ContainsKey(t.Key) && !renamedOld.Contains(t.Key)).ToList();
        // độ tương đồng: số cột trùng (tên + kiểu) / số cột lớn hơn; PK phải trùng
        double TScore(TableDef s, TableDef t)
        {
            int same = s.Columns.Count(c => t.Col(c.Name) is { } tc && Ddl.ColumnSig(tc, o) == Ddl.ColumnSig(c, o));
            var sp = s.PrimaryKey == null ? "" : string.Join(",", s.PrimaryKey.KeyColumns.Select(k => k.Name.ToLowerInvariant()));
            var tp = t.PrimaryKey == null ? "" : string.Join(",", t.PrimaryKey.KeyColumns.Select(k => k.Name.ToLowerInvariant()));
            if (sp != tp) return 0;
            return (double)same / Math.Max(s.Columns.Count, t.Columns.Count);
        }
        foreach (var s in onlyS)
        {
            var scored = onlyT.Select(t => (t, sc: TScore(s, t))).Where(x => x.sc >= 0.7).OrderByDescending(x => x.sc).ToList();
            if (scored.Count == 0) continue;
            var best = scored[0];
            bool unique = (scored.Count == 1 || scored[1].sc < best.sc) && !onlyS.Any(x => x != s && TScore(x, best.t) >= best.sc);
            if (unique && o.DetectRenames)
            {
                list.Add(new RenameOp { Kind = "table", OldSchema = best.t.Schema, OldName = best.t.Name, Schema = s.Schema, Table = s.Name, NewName = s.Name, Auto = true });
                onlyT.Remove(best.t);
            }
            else Hint(hints, s.Key, $"Có thể là bảng {best.t.Schema}.{best.t.Name} đã đổi tên ({best.sc:P0} cột trùng). Khai báo '{best.t.Schema}.{best.t.Name} -> {s.Name}' trong Rename map để giữ dữ liệu.");
        }

        // 3) cột: trong cùng bảng, cột bị xóa + cột mới có cùng kiểu & tên gần giống / cùng vị trí
        foreach (var s in src.Tables.Values)
        {
            var tr = list.FirstOrDefault(r => r.Kind == "table" && CI.Equals(r.TableKey, s.Key));
            var tKey = tr != null ? Keys.Of(tr.OldSchema, tr.OldName) : s.Key;
            if (!tgt.Tables.TryGetValue(tKey, out var t)) continue;
            var manual = list.Where(r => r.Kind == "column" && CI.Equals(r.TableKey, s.Key)).ToList();
            var dropped = t.Columns.Where(c => s.Col(c.Name) == null && !c.IsComputed && !manual.Any(m => CI.Equals(m.OldName, c.Name))).ToList();
            var added = s.Columns.Where(c => t.Col(c.Name) == null && !c.IsComputed && !manual.Any(m => CI.Equals(m.NewName, c.Name))).ToList();
            if (dropped.Count == 0 || added.Count == 0) continue;
            double Score(ColumnDef d, ColumnDef a)
            {
                if (Ddl.ColumnSig(d, o) != Ddl.ColumnSig(a, o)) return 0;
                var sim = Ddl.Similarity(d.Name, a.Name);
                return Math.Max(sim, d.Ordinal == a.Ordinal ? 0.6 : 0);
            }
            foreach (var d in dropped)
            {
                var scored = added.Select(a => (a, sc: Score(d, a))).Where(x => x.sc > 0).OrderByDescending(x => x.sc).ToList();
                if (scored.Count == 0) continue;
                var best = scored[0];
                var rivals = dropped.Where(x => x != d).Select(x => Score(x, best.a)).DefaultIfEmpty(0).Max();
                bool sure = best.sc >= 0.5 && (scored.Count == 1 || scored[1].sc < best.sc) && rivals < best.sc;
                if (sure && o.DetectRenames)
                {
                    list.Add(new RenameOp { Kind = "column", Schema = s.Schema, Table = s.Name, OldName = d.Name, NewName = best.a.Name, Auto = true });
                    added.Remove(best.a);
                }
                else
                {
                    var names = string.Join(" / ", scored.Where(x => x.sc >= best.sc - 0.1).Select(x => $"[{x.a.Name}]"));
                    Hint(hints, s.Key, $"Cột [{d.Name}] (Target) có thể đã đổi tên thành {names} (cùng kiểu). Nếu đúng, khai báo '{s.Schema}.{s.Name}.{d.Name} -> <tên mới>' trong Rename map để giữ dữ liệu.");
                }
            }
        }
        return list;
    }

    static void Hint(Dictionary<string, List<string>> h, string key, string msg)
    {
        if (!h.TryGetValue(key, out var l)) h[key] = l = new();
        l.Add(msg);
    }

    /// <summary>Tạo bản sao model Target như thể đã đổi tên (để so sánh / sinh script sau khi sp_rename).</summary>
    public static DbModel ApplyVirtualRenames(DbModel tgt, List<RenameOp> renames)
    {
        var m = JsonSerializer.Deserialize<DbModel>(JsonSerializer.Serialize(tgt, ModelLoader.Json), ModelLoader.Json).Normalize();
        m.SourceKind = tgt.SourceKind; m.SourcePath = tgt.SourcePath;
        string ReplCol(string expr, string oldC, string newC) => expr == null ? null :
            Regex.Replace(expr, @"\[" + Regex.Escape(oldC) + @"\]", "[" + newC.Replace("$", "$$") + "]", RegexOptions.IgnoreCase);

        foreach (var r in renames.Where(r => r.Kind == "table"))
        {
            var oldKey = Keys.Of(r.OldSchema, r.OldName);
            if (!m.Tables.Remove(oldKey, out var t)) continue;
            t.Schema = r.Schema; t.Name = r.NewName;
            m.Tables[t.Key] = t;
            foreach (var f in t.ForeignKeys) { f.Schema = r.Schema; f.Table = r.NewName; }
            foreach (var f in m.Tables.Values.SelectMany(x => x.ForeignKeys).Where(f => CI.Equals(f.RefKey, oldKey))) { f.RefSchema = r.Schema; f.RefTable = r.NewName; }
            foreach (var md in m.Modules.Values.Where(x => CI.Equals(x.ParentKey, oldKey))) { md.ParentSchema = r.Schema; md.ParentName = r.NewName; }
            foreach (var d in m.Dependencies) { if (CI.Equals(d.From, oldKey)) d.From = t.Key; if (CI.Equals(d.To, oldKey)) d.To = t.Key; }
            foreach (var e in m.ExtProps.Where(e => e.Level1Type == "TABLE" && CI.Equals(e.Schema, r.OldSchema) && CI.Equals(e.Object, r.OldName))) { e.Schema = r.Schema; e.Object = r.NewName; }
            foreach (var p in m.Permissions.Where(p => p.Class == "OBJECT" && CI.Equals(p.Schema, r.OldSchema) && CI.Equals(p.Object, r.OldName))) { p.Schema = r.Schema; p.Object = r.NewName; }
            if (m.ObjectFiles.Remove(oldKey, out var file)) m.ObjectFiles[t.Key] = file;
        }
        foreach (var r in renames.Where(r => r.Kind == "column"))
        {
            if (!m.Tables.TryGetValue(r.TableKey, out var t)) continue;
            var c = t.Col(r.OldName); if (c == null) continue;
            c.Name = r.NewName;
            foreach (var i in t.Indexes)
            {
                foreach (var k in i.KeyColumns.Where(k => CI.Equals(k.Name, r.OldName))) k.Name = r.NewName;
                for (int x = 0; x < i.Included.Count; x++) if (CI.Equals(i.Included[x], r.OldName)) i.Included[x] = r.NewName;
                i.Filter = ReplCol(i.Filter, r.OldName, r.NewName);
            }
            foreach (var d in t.Defaults.Where(d => CI.Equals(d.Column, r.OldName))) d.Column = r.NewName;
            foreach (var k in t.Checks) k.Definition = ReplCol(k.Definition, r.OldName, r.NewName);
            foreach (var cc in t.Columns.Where(x => x.IsComputed)) cc.ComputedDef = ReplCol(cc.ComputedDef, r.OldName, r.NewName);
            foreach (var f in t.ForeignKeys) for (int x = 0; x < f.Columns.Count; x++) if (CI.Equals(f.Columns[x], r.OldName)) f.Columns[x] = r.NewName;
            foreach (var f in m.Tables.Values.SelectMany(x => x.ForeignKeys).Where(f => CI.Equals(f.RefKey, t.Key)))
                for (int x = 0; x < f.RefColumns.Count; x++) if (CI.Equals(f.RefColumns[x], r.OldName)) f.RefColumns[x] = r.NewName;
            foreach (var e in m.ExtProps.Where(e => e.Level1Type == "TABLE" && CI.Equals(e.Schema, t.Schema) && CI.Equals(e.Object, t.Name) && e.Level2Type == "COLUMN" && CI.Equals(e.Minor, r.OldName))) e.Minor = r.NewName;
            foreach (var p in m.Permissions.Where(p => p.Class == "OBJECT" && CI.Equals(p.Schema, t.Schema) && CI.Equals(p.Object, t.Name) && CI.Equals(p.Column, r.OldName))) p.Column = r.NewName;
        }
        return m;
    }

    // ===================================================================== ĐỐI TƯỢNG MỞ RỘNG
    static string Norm(string s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();

    /// <summary>Owner key của item (khớp ExtProp.OwnerKey / PermDef.OwnerKey).</summary>
    public static string OwnerKeyOf(DiffItem i) => i.Type switch
    {
        "Schema" => "§" + i.Name,
        "UserType" => "type:" + Keys.Of(i.Schema, i.Name),
        "Permission" or "User" or "Role" => null,
        _ => Keys.Of(i.Schema, i.Name)
    };

    static void AddExtraItems(SchemaCompareResult res)
    {
        var src = res.Source; var tgt = res.Target; var o = res.Options;
        if (o.CompareUserTypes)
            foreach (var key in src.UserTypes.Keys.Union(tgt.UserTypes.Keys, CI).OrderBy(x => x, CI))
            {
                src.UserTypes.TryGetValue(key, out var s); tgt.UserTypes.TryGetValue(key, out var t);
                var any = s ?? t;
                string sd = s == null ? "" : Ddl.CreateUserType(s), td = t == null ? "" : Ddl.CreateUserType(t);
                res.Items.Add(new DiffItem
                {
                    Id = "UserType:" + key, Type = "UserType", Schema = any.Schema, Name = any.Name, SourceDdl = sd, TargetDdl = td,
                    Status = s != null && t != null ? (Norm(sd) == Norm(td) ? DiffStatus.Identical : DiffStatus.Different) : s != null ? DiffStatus.OnlyInSource : DiffStatus.OnlyInTarget
                });
            }
        if (o.CompareUsersRoles)
            foreach (var key in src.Principals.Keys.Union(tgt.Principals.Keys, CI).OrderBy(x => x, CI))
            {
                src.Principals.TryGetValue(key, out var s); tgt.Principals.TryGetValue(key, out var t);
                var any = s ?? t;
                res.Items.Add(new DiffItem
                {
                    Id = "Principal:" + key, Type = any.IsRole ? "Role" : "User", Schema = "", Name = any.Name,
                    SourceDdl = s == null ? "" : Ddl.PrincipalDdl(s), TargetDdl = t == null ? "" : Ddl.PrincipalDdl(t),
                    Status = s != null && t != null ? (Ddl.PrincipalSig(s) == Ddl.PrincipalSig(t) ? DiffStatus.Identical : DiffStatus.Different) : s != null ? DiffStatus.OnlyInSource : DiffStatus.OnlyInTarget
                });
            }
        if (o.ComparePermissions)
        {
            var sp = src.Permissions.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
            var tp = tgt.Permissions.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
            foreach (var id in sp.Keys.Union(tp.Keys).OrderBy(x => x))
            {
                sp.TryGetValue(id, out var s); tp.TryGetValue(id, out var t);
                var any = s ?? t;
                res.Items.Add(new DiffItem
                {
                    Id = "Perm:" + id, Type = "Permission", Schema = any.Schema ?? "", Name = Ddl.PermLabel(any),
                    SourceDdl = s == null ? "" : Ddl.GrantPerm(s), TargetDdl = t == null ? "" : Ddl.GrantPerm(t),
                    Status = s != null && t != null ? DiffStatus.Identical : s != null ? DiffStatus.OnlyInSource : DiffStatus.OnlyInTarget
                });
            }
        }
        if (o.CompareExtendedProperties)
        {
            var sBy = src.ExtProps.GroupBy(e => e.OwnerKey, CI).ToDictionary(g => g.Key, g => g.ToList(), CI);
            var tBy = tgt.ExtProps.GroupBy(e => e.OwnerKey, CI).ToDictionary(g => g.Key, g => g.ToList(), CI);
            foreach (var i in res.Items)
            {
                var ok = OwnerKeyOf(i); if (ok == null) continue;
                var sl = sBy.TryGetValue(ok, out var a) ? a : new(); var tl = tBy.TryGetValue(ok, out var b) ? b : new();
                if (sl.Count + tl.Count == 0) continue;
                if (i.SourceDdl.Length > 0 && sl.Count > 0) i.SourceDdl += "\n" + string.Join("\n", sl.OrderBy(e => e.Id).Select(Ddl.AddExtProp));
                if (i.TargetDdl.Length > 0 && tl.Count > 0) i.TargetDdl += "\n" + string.Join("\n", tl.OrderBy(e => e.Id).Select(Ddl.AddExtProp));
                if (i.Status is DiffStatus.OnlyInSource or DiffStatus.OnlyInTarget) continue;
                var d = new ExtDiff();
                var tMap = tl.ToDictionary(e => e.Id, e => e);
                foreach (var e in sl)
                    if (!tMap.TryGetValue(e.Id, out var te)) d.Add.Add(e);
                    else if (te.Value != e.Value) d.Update.Add(e);
                foreach (var e in tl.Where(e => !sl.Any(x => x.Id == e.Id))) d.Drop.Add(e);
                if (!d.Any) continue;
                res.ExtDiffs[i.Id] = d;
                foreach (var e in d.Add) i.Details.Add($"+ Extended property {Ddl.ExtPropLabel(e)}");
                foreach (var e in d.Update) i.Details.Add($"~ Extended property {Ddl.ExtPropLabel(e)}");
                foreach (var e in d.Drop) i.Details.Add($"- Extended property {Ddl.ExtPropLabel(e)}");
                if (i.Status == DiffStatus.Identical) i.Status = DiffStatus.Different;
            }
        }
    }

    // ===================================================================== SCRIPT: phần mở rộng
    /// <summary>Danh sách object (key) bị drop rồi tạo lại trong script -> mất quyền / extended property.</summary>
    static void ScriptExtrasTail(StringBuilder sb, SchemaCompareResult r, List<DiffItem> items, HashSet<string> recreated, HashSet<string> droppedObjs, Action<string> Sec)
    {
        void L(string s) => sb.Append(s).Append('\n');
        var o = r.Options; var src = r.Source; var tgt = r.Target;
        var selIds = new HashSet<string>(items.Select(i => i.Id), CI);

        // ---- Extended properties
        var ext = new List<string>();
        foreach (var i in items)
        {
            var ok = OwnerKeyOf(i); if (ok == null || i.Status == DiffStatus.OnlyInTarget) continue;
            if (!o.CompareExtendedProperties) continue;
            if (i.Status == DiffStatus.OnlyInSource || recreated.Contains(ok))
                ext.AddRange(src.ExtProps.Where(e => CI.Equals(e.OwnerKey, ok)).OrderBy(e => e.Id).Select(Ddl.AddExtProp));
            else if (r.ExtDiffs.TryGetValue(i.Id, out var d))
            {
                ext.AddRange(d.Drop.Select(Ddl.DropExtProp));
                ext.AddRange(d.Update.Select(Ddl.UpdateExtProp));
                ext.AddRange(d.Add.Select(Ddl.AddExtProp));
            }
        }
        // object tạo lại nhưng không thuộc mục đã chọn / tùy chọn tắt -> giữ extended property của Target
        foreach (var ok in recreated.Where(k => !(o.CompareExtendedProperties && items.Any(i => CI.Equals(OwnerKeyOf(i), k)))))
            ext.AddRange(tgt.ExtProps.Where(e => CI.Equals(e.OwnerKey, ok)).OrderBy(e => e.Id).Select(Ddl.AddExtProp));
        if (ext.Count > 0) { Sec("14. EXTENDED PROPERTY"); foreach (var x in ext) L(x); L("GO"); }

        // ---- Quyền
        var perm = new List<string>();
        if (o.ComparePermissions)
        {
            foreach (var i in items.Where(i => i.Type == "Permission"))
            {
                var id = i.Id["Perm:".Length..];
                if (i.Status == DiffStatus.OnlyInSource) { var p = src.Permissions.First(x => x.Id == id); perm.Add(Ddl.GrantPerm(p)); }
                else if (i.Status == DiffStatus.OnlyInTarget)
                {
                    var p = tgt.Permissions.First(x => x.Id == id);
                    if (!droppedObjs.Contains(p.OwnerKey) && !recreated.Contains(p.OwnerKey)) perm.Add(Ddl.RevokePerm(p));
                }
            }
        }
        if (o.PreservePermissions || o.ComparePermissions)
        {
            // object bị drop & tạo lại (rebuild bảng, đổi loại module, view SCHEMABINDING...) -> cấp lại quyền đang có ở Target
            foreach (var p in tgt.Permissions.Where(p => recreated.Contains(p.OwnerKey)))
            {
                if (o.ComparePermissions && selIds.Contains("Perm:" + p.Id) && !src.Permissions.Any(x => x.Id == p.Id)) continue; // đang được thu hồi
                var g = Ddl.GrantPerm(p);
                if (!perm.Contains(g)) perm.Add(g);
            }
        }
        if (perm.Count > 0) { Sec("15. QUYỀN (GRANT / DENY / REVOKE)"); foreach (var x in perm) L(x); L("GO"); }
    }

    /// <summary>User / role: tạo + membership (đầu script) và drop (cuối script).</summary>
    static (List<string> Create, List<string> Drop) PrincipalScripts(SchemaCompareResult r, List<DiffItem> items)
    {
        var create = new List<string>(); var drop = new List<string>();
        if (!r.Options.CompareUsersRoles) return (create, drop);
        var ps = items.Where(i => i.Type is "User" or "Role").ToList();
        // role trước user
        foreach (var i in ps.OrderBy(i => i.Type == "Role" ? 0 : 1))
        {
            r.Source.Principals.TryGetValue(i.Name, out var s); r.Target.Principals.TryGetValue(i.Name, out var t);
            if (i.Status == DiffStatus.OnlyInSource) create.Add(Ddl.CreatePrincipal(s));
            else if (i.Status == DiffStatus.OnlyInTarget) drop.Add(Ddl.DropPrincipal(t));
            else if (i.Status == DiffStatus.Different && !s.IsRole && !string.Equals(s.DefaultSchema, t.DefaultSchema, StringComparison.OrdinalIgnoreCase) && s.DefaultSchema != null)
                create.Add($"ALTER USER {Ddl.Q(s.Name)} WITH DEFAULT_SCHEMA = {Ddl.Q(s.DefaultSchema)};");
        }
        foreach (var i in ps.Where(i => i.Status != DiffStatus.OnlyInTarget))
        {
            var s = r.Source.Principals[i.Name]; r.Target.Principals.TryGetValue(i.Name, out var t);
            foreach (var role in s.MemberOf.Where(x => t == null || !t.MemberOf.Contains(x, CI))) create.Add($"ALTER ROLE {Ddl.Q(role)} ADD MEMBER {Ddl.Q(s.Name)};");
            if (t != null) foreach (var role in t.MemberOf.Where(x => !s.MemberOf.Contains(x, CI))) drop.Insert(0, $"ALTER ROLE {Ddl.Q(role)} DROP MEMBER {Ddl.Q(s.Name)};");
        }
        foreach (var i in ps.Where(i => i.Status == DiffStatus.OnlyInTarget))
            foreach (var role in r.Target.Principals[i.Name].MemberOf) drop.Insert(0, $"ALTER ROLE {Ddl.Q(role)} DROP MEMBER {Ddl.Q(i.Name)};");
        foreach (var i in ps.Where(i => i.Status == DiffStatus.OnlyInTarget && i.Type == "Role"))
            foreach (var mbr in r.Target.Principals.Values.Where(x => x.MemberOf.Contains(i.Name, CI) && !ps.Any(y => y.Status == DiffStatus.OnlyInTarget && CI.Equals(y.Name, x.Name))))
                drop.Insert(0, $"ALTER ROLE {Ddl.Q(i.Name)} DROP MEMBER {Ddl.Q(mbr.Name)};");
        return (create, drop);
    }
}
