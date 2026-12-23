using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SqlSync.Core;

/// <summary>Sinh câu lệnh DDL T-SQL từ model.</summary>
public static class Ddl
{
    public static string Q(string name) => "[" + (name ?? "").Replace("]", "]]") + "]";
    public static string Str(string s) => s == null ? "NULL" : "N'" + s.Replace("'", "''") + "'";
    static string D(decimal v) => v.ToString(CultureInfo.InvariantCulture);

    public static string TypeOf(ColumnDef c)
    {
        if (!string.IsNullOrEmpty(c.UserType)) return UdtName(c.UserType);
        var t = c.TypeName.ToLowerInvariant();
        switch (t)
        {
            case "varchar": case "char": case "varbinary": case "binary":
                return $"{t}({(c.MaxLength == -1 ? "max" : c.MaxLength.ToString())})";
            case "nvarchar": case "nchar":
                return $"{t}({(c.MaxLength == -1 ? "max" : (c.MaxLength / 2).ToString())})";
            case "decimal": case "numeric":
                return $"{t}({c.Precision},{c.Scale})";
            case "datetime2": case "time": case "datetimeoffset":
                return $"{t}({c.Scale})";
            case "float":
                return c.Precision == 53 ? "float" : $"float({c.Precision})";
            default:
                return t;
        }
    }

    public static string ColumnDefinition(ColumnDef c, CompareOptions o, bool includeIdentity = true)
    {
        var sb = new StringBuilder(Q(c.Name));
        if (c.IsComputed)
        {
            sb.Append(" AS ").Append(c.ComputedDef);
            if (c.Persisted) { sb.Append(" PERSISTED"); if (!c.Nullable) sb.Append(" NOT NULL"); }
            return sb.ToString();
        }
        sb.Append(' ').Append(TypeOf(c));
        if (c.IsSparse) sb.Append(" SPARSE");
        if (c.Collation != null && !o.IgnoreCollation && string.IsNullOrEmpty(c.UserType)) sb.Append(" COLLATE ").Append(c.Collation);
        if (c.IsIdentity && includeIdentity) sb.Append($" IDENTITY({D(c.Seed)},{D(c.Increment)})");
        if (c.IsRowGuid) sb.Append(" ROWGUIDCOL");
        sb.Append(c.Nullable ? " NULL" : " NOT NULL");
        return sb.ToString();
    }

    /// <summary>Chữ ký để so sánh cột (không gồm tên, thứ tự).</summary>
    public static string ColumnSig(ColumnDef c, CompareOptions o)
    {
        if (c.IsComputed) return "AS " + Norm(c.ComputedDef) + (c.Persisted ? " P" : "") + (c.Persisted && !c.Nullable ? " NN" : "");
        return TypeOf(c) + "|" + (o.IgnoreCollation ? "" : c.Collation) + "|" + c.Nullable + "|" +
               (c.IsIdentity ? $"I({c.Seed},{c.Increment})" : "") + "|" + c.IsRowGuid + "|" + c.IsSparse;
    }

    static string Norm(string s) => s == null ? "" : Regex.Replace(s, @"\s+", " ").Trim();

    // ---------------- Index / Constraint ----------------
    static string ColList(IEnumerable<IndexCol> cols) => string.Join(", ", cols.Select(k => Q(k.Name) + (k.Descending ? " DESC" : " ASC")));

    public static string IndexSig(IndexDef i) =>
        $"{(i.IsPrimaryKey ? "PK" : i.IsUniqueConstraint ? "UQ" : "IX")}|{i.TypeDesc}|{i.IsUnique}|{i.IgnoreDupKey}|" +
        string.Join(",", i.KeyColumns.Select(k => k.Name.ToLowerInvariant() + (k.Descending ? "-" : "+"))) + "|" +
        string.Join(",", i.Included.Select(x => x.ToLowerInvariant()).OrderBy(x => x)) + "|" + Norm(i.Filter);

    public static string CreateIndex(TableDef t, IndexDef i)
    {
        if (i.IsConstraint)
        {
            var kind = i.IsPrimaryKey ? "PRIMARY KEY" : "UNIQUE";
            var name = i.IsSystemNamed ? "" : $"CONSTRAINT {Q(i.Name)} ";
            var opts = i.IgnoreDupKey ? " WITH (IGNORE_DUP_KEY = ON)" : "";
            return $"ALTER TABLE {t.FullName} ADD {name}{kind} {i.TypeDesc} ({ColList(i.KeyColumns)}){opts};";
        }
        if (i.IsColumnstore)
        {
            var cols = i.KeyColumns.Count > 0 ? $" ({string.Join(", ", i.KeyColumns.Select(k => Q(k.Name)))})" : "";
            var where = string.IsNullOrEmpty(i.Filter) ? "" : $" WHERE {i.Filter}";
            return $"CREATE {i.TypeDesc} INDEX {Q(i.Name)} ON {t.FullName}{cols}{where};";
        }
        var sb = new StringBuilder($"CREATE {(i.IsUnique ? "UNIQUE " : "")}{i.TypeDesc} INDEX {Q(i.Name)} ON {t.FullName} ({ColList(i.KeyColumns)})");
        if (i.Included.Count > 0) sb.Append($" INCLUDE ({string.Join(", ", i.Included.Select(Q))})");
        if (!string.IsNullOrEmpty(i.Filter)) sb.Append($" WHERE {i.Filter}");
        if (i.IgnoreDupKey) sb.Append(" WITH (IGNORE_DUP_KEY = ON)");
        return sb.Append(';').ToString();
    }

    public static string DropIndex(TableDef t, IndexDef i) =>
        i.IsConstraint ? $"ALTER TABLE {t.FullName} DROP CONSTRAINT {Q(i.Name)};" : $"DROP INDEX {Q(i.Name)} ON {t.FullName};";

    public static string CheckSig(CheckDef c) => Norm(c.Definition) + "|" + c.IsDisabled;
    public static string AddCheck(TableDef t, CheckDef c, bool noCheck)
    {
        var name = c.IsSystemNamed ? "" : $"CONSTRAINT {Q(c.Name)} ";
        var s = $"ALTER TABLE {t.FullName} WITH {(noCheck || c.IsDisabled ? "NOCHECK" : "CHECK")} ADD {name}CHECK {c.Definition};";
        if (c.IsDisabled && !c.IsSystemNamed) s += $"\nALTER TABLE {t.FullName} NOCHECK CONSTRAINT {Q(c.Name)};";
        return s;
    }
    public static string DropConstraint(TableDef t, string name) => $"ALTER TABLE {t.FullName} DROP CONSTRAINT {Q(name)};";

    public static string DefaultSig(DefaultDef d) => d.Column.ToLowerInvariant() + "|" + Norm(d.Definition);
    public static string AddDefault(TableDef t, DefaultDef d) =>
        $"ALTER TABLE {t.FullName} ADD {(d.IsSystemNamed ? "" : $"CONSTRAINT {Q(d.Name)} ")}DEFAULT {d.Definition} FOR {Q(d.Column)};";

    public static string FkSig(ForeignKeyDef f) =>
        $"{f.Schema}.{f.Table}({string.Join(",", f.Columns)})->{f.RefSchema}.{f.RefTable}({string.Join(",", f.RefColumns)})|{f.OnDelete}|{f.OnUpdate}|{f.IsDisabled}|{f.NotForReplication}".ToLowerInvariant();

    public static string AddFk(ForeignKeyDef f, bool noCheck)
    {
        var name = f.IsSystemNamed ? "" : $"CONSTRAINT {Q(f.Name)} ";
        var sb = new StringBuilder($"ALTER TABLE {Q(f.Schema)}.{Q(f.Table)} WITH {(noCheck || f.IsDisabled ? "NOCHECK" : "CHECK")} ADD {name}FOREIGN KEY ({string.Join(", ", f.Columns.Select(Q))}) REFERENCES {Q(f.RefSchema)}.{Q(f.RefTable)} ({string.Join(", ", f.RefColumns.Select(Q))})");
        if (f.OnDelete != null && f.OnDelete != "NO_ACTION") sb.Append(" ON DELETE ").Append(f.OnDelete.Replace('_', ' '));
        if (f.OnUpdate != null && f.OnUpdate != "NO_ACTION") sb.Append(" ON UPDATE ").Append(f.OnUpdate.Replace('_', ' '));
        if (f.NotForReplication) sb.Append(" NOT FOR REPLICATION");
        sb.Append(';');
        if (f.IsDisabled && !f.IsSystemNamed) sb.Append($"\nALTER TABLE {Q(f.Schema)}.{Q(f.Table)} NOCHECK CONSTRAINT {Q(f.Name)};");
        return sb.ToString();
    }
    public static string DropFk(ForeignKeyDef f) => $"ALTER TABLE {Q(f.Schema)}.{Q(f.Table)} DROP CONSTRAINT {Q(f.Name)};";

    // ---------------- Table ----------------
    /// <summary>CREATE TABLE gồm cột + default inline. PK/UQ/CHECK/INDEX trả về riêng.</summary>
    public static string CreateTableOnly(TableDef t, CompareOptions o, string nameOverride = null, bool withDefaults = true)
    {
        var sb = new StringBuilder();
        sb.Append("CREATE TABLE ").Append(nameOverride ?? t.FullName).Append(" (\n");
        var cols = t.Columns.OrderBy(c => c.Ordinal).ToList();
        for (int i = 0; i < cols.Count; i++)
        {
            var c = cols[i];
            sb.Append("    ").Append(ColumnDefinition(c, o));
            var d = withDefaults ? t.DefaultFor(c.Name) : null;
            if (d != null) sb.Append(d.IsSystemNamed ? "" : $" CONSTRAINT {Q(d.Name)}").Append(" DEFAULT ").Append(d.Definition);
            sb.Append(i < cols.Count - 1 ? ",\n" : "\n");
        }
        sb.Append(");");
        return sb.ToString();
    }

    public static IEnumerable<string> TableConstraints(TableDef t, bool noCheck, CompareOptions o = null)
    {
        foreach (var i in OrderIdx(t.Indexes.Where(i => i.IsConstraint || o == null || !o.IgnoreIndexes))) yield return CreateIndex(t, i);
        if (o != null && o.IgnoreChecks) yield break;
        foreach (var c in t.Checks.OrderBy(c => c.IsSystemNamed ? c.Definition : c.Name)) yield return AddCheck(t, c, noCheck);
    }

    public static IEnumerable<IndexDef> OrderIdx(IEnumerable<IndexDef> list) =>
        list.OrderBy(i => i.IsPrimaryKey ? 0 : i.TypeDesc.StartsWith("CLUSTERED") ? 1 : i.IsUniqueConstraint ? 2 : 3)
            .ThenBy(i => i.IsSystemNamed ? IndexSig(i) : i.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Script đầy đủ để hiển thị (so sánh trực quan) 1 bảng.</summary>
    public static string ScriptTableFull(TableDef t, CompareOptions o)
    {
        var sb = new StringBuilder(CreateTableOnly(t, o)).Append('\n');
        foreach (var s in TableConstraints(t, false, o)) sb.Append(s).Append('\n');
        if (!o.IgnoreForeignKeys)
        foreach (var f in t.ForeignKeys.OrderBy(f => f.IsSystemNamed ? FkSig(f) : f.Name, StringComparer.OrdinalIgnoreCase))
            sb.Append(AddFk(f, false)).Append('\n');
        return sb.ToString().TrimEnd();
    }

    // ---------------- User-defined type
    public static string UdtName(string key) { var i = key.IndexOf('.'); return Q(key[..i]) + "." + Q(key[(i + 1)..]); }

    public static string CreateUserType(UserTypeDef u)
    {
        if (!u.IsTable) return $"CREATE TYPE {u.FullName} FROM {u.BaseType}{(u.Nullable ? " NULL" : " NOT NULL")};";
        var o = new CompareOptions { IgnoreCollation = false };
        var t = u.Table; var parts = new List<string>();
        foreach (var c in t.Columns.OrderBy(c => c.Ordinal))
        {
            var d = t.DefaultFor(c.Name);
            parts.Add(ColumnDefinition(c, o) + (d != null ? " DEFAULT " + d.Definition : ""));
        }
        foreach (var i in t.Indexes.Where(i => i.IsConstraint))
            parts.Add($"{(i.IsPrimaryKey ? "PRIMARY KEY" : "UNIQUE")} {i.TypeDesc} ({string.Join(", ", i.KeyColumns.Select(k => Q(k.Name) + (k.Descending ? " DESC" : " ASC")))})");
        foreach (var i in t.Indexes.Where(i => !i.IsConstraint))
            parts.Add($"INDEX {Q(i.Name)} {(i.IsUnique ? "UNIQUE " : "")}{i.TypeDesc} ({string.Join(", ", i.KeyColumns.Select(k => Q(k.Name) + (k.Descending ? " DESC" : " ASC")))})");
        foreach (var c in t.Checks) parts.Add("CHECK " + c.Definition);
        return $"CREATE TYPE {u.FullName} AS TABLE (\n    {string.Join(",\n    ", parts)}\n);";
    }

    // ---------------- Extended property
    static string ExtArgs(ExtProp p, bool withValue)
    {
        var sb = new StringBuilder($"@name = {Str(p.Name)}");
        if (withValue) sb.Append($", @value = {Str(p.Value)}");
        sb.Append($", @level0type = N'SCHEMA', @level0name = {Str(p.Schema)}");
        if (p.Level1Type != null) sb.Append($", @level1type = N'{p.Level1Type}', @level1name = {Str(p.Object)}");
        if (p.Level2Type != null) sb.Append($", @level2type = N'{p.Level2Type}', @level2name = {Str(p.Minor)}");
        return sb.ToString();
    }
    public static string AddExtProp(ExtProp p) => $"EXEC sys.sp_addextendedproperty {ExtArgs(p, true)};";
    public static string UpdateExtProp(ExtProp p) => $"EXEC sys.sp_updateextendedproperty {ExtArgs(p, true)};";
    public static string DropExtProp(ExtProp p) => $"EXEC sys.sp_dropextendedproperty {ExtArgs(p, false)};";
    public static string ExtPropLabel(ExtProp p) =>
        p.Name + (p.Level2Type != null ? $" ({p.Level2Type.ToLowerInvariant()} {p.Minor})" : p.Level1Type == null ? " (schema)" : "");

    // ---------------- Quyền / user / role
    static string Securable(PermDef p) => p.Class switch
    {
        "OBJECT" => $" ON OBJECT::{Q(p.Schema)}.{Q(p.Object)}{(p.Column != null ? $" ({Q(p.Column)})" : "")}",
        "SCHEMA" => $" ON SCHEMA::{Q(p.Schema)}",
        "TYPE" => $" ON TYPE::{Q(p.Schema)}.{Q(p.Object)}",
        _ => ""
    };
    public static string GrantPerm(PermDef p) => p.State switch
    {
        "DENY" => $"DENY {p.Permission}{Securable(p)} TO {Q(p.Grantee)};",
        "GRANT_WITH_GRANT_OPTION" => $"GRANT {p.Permission}{Securable(p)} TO {Q(p.Grantee)} WITH GRANT OPTION;",
        _ => $"GRANT {p.Permission}{Securable(p)} TO {Q(p.Grantee)};"
    };
    public static string RevokePerm(PermDef p) => $"REVOKE {p.Permission}{Securable(p)} FROM {Q(p.Grantee)}{(p.State == "GRANT_WITH_GRANT_OPTION" ? " CASCADE" : "")};";
    public static string PermLabel(PermDef p) => GrantPerm(p).TrimEnd(';');

    public static string CreatePrincipal(PrincipalDef p)
    {
        if (p.IsRole) return $"CREATE ROLE {Q(p.Name)};";
        var schema = string.IsNullOrEmpty(p.DefaultSchema) ? "" : $" WITH DEFAULT_SCHEMA = {Q(p.DefaultSchema)}";
        if (p.Type == "USER_WITHOUT_LOGIN" || string.IsNullOrEmpty(p.Login))
            return $"CREATE USER {Q(p.Name)} WITHOUT LOGIN{schema};";
        var stmt = $"CREATE USER {Q(p.Name)} FOR LOGIN {Q(p.Login)}{schema};";
        return $"IF SUSER_ID({Str(p.Login)}) IS NOT NULL EXEC({Str(stmt)}) ELSE PRINT {Str($"Bỏ qua user {p.Name}: login {p.Login} không tồn tại trên server Target")};";
    }
    public static string DropPrincipal(PrincipalDef p) => p.IsRole ? $"DROP ROLE {Q(p.Name)};" : $"DROP USER {Q(p.Name)};";
    public static string PrincipalSig(PrincipalDef p) =>
        $"{p.Type}|{p.Login}|{p.DefaultSchema}|{string.Join(",", p.MemberOf.Select(x => x.ToLowerInvariant()).OrderBy(x => x))}".ToLowerInvariant();
    public static string PrincipalDdl(PrincipalDef p) =>
        CreatePrincipal(p) + string.Concat(p.MemberOf.OrderBy(x => x).Select(r => $"\nALTER ROLE {Q(r)} ADD MEMBER {Q(p.Name)};"));

    // ---------------- Rename
    public static string RenameTable(string schema, string oldName, string newName) =>
        $"EXEC sp_rename N'{(Q(schema) + "." + Q(oldName)).Replace("'", "''")}', N'{newName.Replace("'", "''")}';";
    public static string RenameColumn(TableDef t, string oldCol, string newCol) =>
        $"EXEC sp_rename N'{(t.FullName + "." + Q(oldCol)).Replace("'", "''")}', N'{newCol.Replace("'", "''")}', 'COLUMN';";

    public static double Similarity(string a, string b)
    {
        a = Regex.Replace(a.ToLowerInvariant(), "[_\\s]", ""); b = Regex.Replace(b.ToLowerInvariant(), "[_\\s]", "");
        if (a == b) return 1;
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a.Contains(b) || b.Contains(a)) return 0.8;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return 1.0 - (double)d[a.Length, b.Length] / Math.Max(a.Length, b.Length);
    }

    public static string ZeroValue(ColumnDef c)
    {
        switch (c.TypeName)
        {
            case "char": case "varchar": case "nchar": case "nvarchar": case "text": case "ntext": case "xml": return "''";
            case "binary": case "varbinary": case "image": return "0x";
            case "date": case "datetime": case "datetime2": case "smalldatetime": case "datetimeoffset": return "'19000101'";
            case "time": return "'00:00:00'";
            case "uniqueidentifier": return "'00000000-0000-0000-0000-000000000000'";
            case "hierarchyid": return "'/'";
            case "geography": return "geography::Point(0,0,4326)";
            case "geometry": return "geometry::Point(0,0,0)";
            default: return "0";
        }
    }

    // ---------------- Sequence / Synonym ----------------
    public static string SeqType(SequenceDef s) => s.TypeName is "decimal" or "numeric" ? $"{s.TypeName}({s.Precision},{s.Scale})" : s.TypeName;
    public static string CreateSequence(SequenceDef s) =>
        $"CREATE SEQUENCE {s.FullName} AS {SeqType(s)} START WITH {D(s.Start)} INCREMENT BY {D(s.Increment)} MINVALUE {D(s.Min)} MAXVALUE {D(s.Max)} {(s.Cycle ? "CYCLE" : "NO CYCLE")} {(s.Cached ? (s.CacheSize.HasValue ? $"CACHE {s.CacheSize}" : "CACHE") : "NO CACHE")};";
    public static string SequenceSig(SequenceDef s) =>
        $"{SeqType(s)}|{s.Increment}|{s.Min}|{s.Max}|{s.Cycle}|{s.Cached}|{s.CacheSize}";
    public static string AlterSequence(SequenceDef s) =>
        $"ALTER SEQUENCE {s.FullName} INCREMENT BY {D(s.Increment)} MINVALUE {D(s.Min)} MAXVALUE {D(s.Max)} {(s.Cycle ? "CYCLE" : "NO CYCLE")} {(s.Cached ? (s.CacheSize.HasValue ? $"CACHE {s.CacheSize}" : "CACHE") : "NO CACHE")};";
    public static string CreateSynonym(SynonymDef s) => $"CREATE SYNONYM {s.FullName} FOR {s.Base};";

    // ---------------- Modules ----------------
    public static string NormalizeModule(string def, CompareOptions o)
    {
        if (def == null) return "";
        var s = def.Replace("\r\n", "\n").Replace("\r", "\n");
        if (o.IgnoreComments) s = StripComments(s);
        s = s.Trim();
        if (o.IgnoreWhitespace) s = Regex.Replace(s, @"\s+", " ");
        if (o.IgnoreCase) s = s.ToLowerInvariant();
        return s;
    }

    /// <summary>Bỏ comment -- và /* */ (giữ nguyên nội dung trong chuỗi '...' và [..]).</summary>
    public static string StripComments(string sql)
    {
        var sb = new StringBuilder(sql.Length);
        int i = 0, n = sql.Length;
        while (i < n)
        {
            char c = sql[i];
            if (c == '\'' || c == '[' || c == '"')
            {
                char close = c == '[' ? ']' : c;
                int j = i + 1;
                while (j < n) { if (sql[j] == close) { if (j + 1 < n && sql[j + 1] == close) { j += 2; continue; } break; } j++; }
                sb.Append(sql, i, Math.Min(n, j + 1) - i); i = j + 1; continue;
            }
            if (c == '-' && i + 1 < n && sql[i + 1] == '-') { while (i < n && sql[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < n && sql[i + 1] == '*')
            {
                int depth = 1; i += 2;
                while (i < n && depth > 0)
                {
                    if (sql[i] == '/' && i + 1 < n && sql[i + 1] == '*') { depth++; i += 2; }
                    else if (sql[i] == '*' && i + 1 < n && sql[i + 1] == '/') { depth--; i += 2; }
                    else i++;
                }
                sb.Append(' '); continue;
            }
            sb.Append(c); i++;
        }
        return sb.ToString();
    }

    static readonly Regex CreateKw = new(@"\G\s*(?:(?:--[^\n]*\n)|(?:/\*[\s\S]*?\*/)|\s+)*\s*(CREATE)\b", RegexOptions.IgnoreCase);

    /// <summary>Đổi CREATE đầu tiên (bỏ qua comment) thành ALTER (SQL Server lưu lại đúng chữ CREATE nên định nghĩa giữ nguyên). Trả null nếu không tìm thấy.</summary>
    public static string ToAlter(string def)
    {
        var m = CreateKw.Match(def);
        if (!m.Success) return null;
        var g = m.Groups[1];
        var after = def.Substring(g.Index + g.Length);
        if (Regex.IsMatch(after, @"^\s+OR\s+ALTER\b", RegexOptions.IgnoreCase)) after = Regex.Replace(after, @"^\s+OR\s+ALTER\b", "", RegexOptions.IgnoreCase);
        return def.Substring(0, g.Index) + "ALTER" + after;
    }

    // ---------------- Index trên view
    public static string ViewIndexSig(ModuleDef m) =>
        string.Join(";", m.Indexes.Select(i => i.Name.ToLowerInvariant() + "=" + IndexSig(i)).OrderBy(x => x));
    public static IEnumerable<string> ViewIndexes(ModuleDef m, IEnumerable<IndexDef> list = null)
    {
        var holder = new TableDef { Schema = m.Schema, Name = m.Name };
        return OrderIdx(list ?? m.Indexes).Select(i => CreateIndex(holder, i));
    }
    public static string ModuleDisplay(ModuleDef m)
    {
        var d = m?.Definition?.Replace("\r\n", "\n").Trim() ?? "";
        if (m != null && m.Indexes.Count > 0) d += "\nGO\n" + string.Join("\n", ViewIndexes(m));
        return d;
    }

    public static string ModuleBatch(ModuleDef m, string body) =>
        $"SET ANSI_NULLS {(m.AnsiNulls ? "ON" : "OFF")};\nSET QUOTED_IDENTIFIER {(m.QuotedIdentifier ? "ON" : "OFF")};\nGO\n{body.TrimEnd()}\nGO";

    public static string DropModule(ModuleDef m)
    {
        var kw = m.Type switch { "V" => "VIEW", "P" => "PROCEDURE", "TR" => "TRIGGER", _ => "FUNCTION" };
        return $"DROP {kw} {m.FullName};";
    }
}
