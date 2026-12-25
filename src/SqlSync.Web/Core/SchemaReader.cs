using Microsoft.Data.SqlClient;

namespace SqlSync.Core;

/// <summary>Đọc metadata (catalog views) của 1 database SQL Server thành DbModel.</summary>
public static class SchemaReader
{
    const string UserTableFilterBase = "t.is_ms_shipped = 0 AND t.name <> 'sysdiagrams'";

    public static async Task<DbModel> ReadAsync(ConnInfo ci, CancellationToken ct, Action<string> log = null)
    {
        await using var cn = new SqlConnection(ci.Build());
        await cn.OpenAsync(ct);
        var m = new DbModel();
        log?.Invoke($"Đọc metadata {ci.Display()} ...");

        await Q(cn, @"SELECT CAST(@@SERVERNAME AS nvarchar(256)), DB_NAME(),
                CAST(DATABASEPROPERTYEX(DB_NAME(),'Collation') AS nvarchar(128)),
                CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)),
                CAST(SERVERPROPERTY('Edition') AS nvarchar(128))", r =>
        {
            m.ServerName = S(r, 0); m.Database = S(r, 1); m.Collation = S(r, 2);
            m.ProductVersion = S(r, 3); m.Edition = S(r, 4);
        }, ct);

        await Q(cn, "SELECT name FROM sys.schemas WHERE schema_id BETWEEN 5 AND 16383 ORDER BY name",
            r => m.Schemas.Add(S(r, 0)), ct);

        // cột catalog chỉ có ở phiên bản mới
        var cat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await Q(cn, @"SELECT OBJECT_NAME(object_id) + '.' + name FROM sys.all_columns
            WHERE object_id IN (OBJECT_ID('sys.tables'), OBJECT_ID('sys.columns'), OBJECT_ID('sys.periods'), OBJECT_ID('sys.security_predicates'), OBJECT_ID('sys.masked_columns'))", r => cat.Add(S(r, 0)), ct);
        bool temporal = cat.Contains("tables.temporal_type");
        // bảng lịch sử do SQL Server quản lý: không phải bảng độc lập
        var UserTableFilter = UserTableFilterBase + (temporal ? " AND t.temporal_type <> 1" : "");

        var byId = new Dictionary<int, TableDef>();
        await Q(cn, $@"SELECT t.object_id, s.name, t.name,
                (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0,1))
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE {UserTableFilter}", r =>
        {
            var t = new TableDef { ObjectId = r.GetInt32(0), Schema = S(r, 1), Name = S(r, 2), RowCount = r.IsDBNull(3) ? 0 : r.GetInt64(3) };
            byId[t.ObjectId] = t; m.Tables[t.Key] = t;
        }, ct);

        await Q(cn, $@"SELECT c.object_id, c.column_id, c.name,
                CASE WHEN ty.is_user_defined = 0 THEN ty.name ELSE TYPE_NAME(c.system_type_id) END,
                c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.collation_name,
                c.is_computed, cc.definition, ISNULL(cc.is_persisted, 0),
                CAST(ic.seed_value AS decimal(38,0)), CAST(ic.increment_value AS decimal(38,0)),
                c.is_rowguidcol, c.is_sparse,
                CASE WHEN ty.is_user_defined = 1 AND ty.is_assembly_type = 0 THEN SCHEMA_NAME(ty.schema_id) + '.' + ty.name END
            FROM sys.columns c
            JOIN sys.tables t ON t.object_id = c.object_id
            JOIN sys.types ty ON ty.user_type_id = c.user_type_id
            LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
            LEFT JOIN sys.identity_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            WHERE {UserTableFilter}
            ORDER BY c.object_id, c.column_id", r =>
        {
            if (!byId.TryGetValue(r.GetInt32(0), out var t)) return;
            t.Columns.Add(new ColumnDef
            {
                Ordinal = r.GetInt32(1), Name = S(r, 2), TypeName = S(r, 3),
                MaxLength = r.GetInt16(4), Precision = r.GetByte(5), Scale = r.GetByte(6),
                Nullable = r.GetBoolean(7), IsIdentity = r.GetBoolean(8), Collation = S(r, 9),
                IsComputed = r.GetBoolean(10), ComputedDef = S(r, 11), Persisted = r.GetBoolean(12),
                Seed = r.IsDBNull(13) ? 0 : r.GetDecimal(13), Increment = r.IsDBNull(14) ? 0 : r.GetDecimal(14),
                IsRowGuid = r.GetBoolean(15), IsSparse = r.GetBoolean(16), UserType = S(r, 17)
            });
        }, ct);

        var idx = new Dictionary<(int, int), IndexDef>();
        await Q(cn, $@"SELECT i.object_id, i.index_id, i.name, i.type_desc, i.is_unique, i.is_primary_key,
                i.is_unique_constraint, i.filter_definition, i.ignore_dup_key, ISNULL(kc.is_system_named, 0),
                i.is_disabled, i.fill_factor, xp.name, xi.secondary_type_desc
            FROM sys.indexes i
            LEFT JOIN sys.xml_indexes xi ON xi.object_id = i.object_id AND xi.index_id = i.index_id
            LEFT JOIN sys.xml_indexes xp ON xp.object_id = xi.object_id AND xp.index_id = xi.using_xml_index_id
            JOIN sys.tables t ON t.object_id = i.object_id
            LEFT JOIN sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id AND kc.type IN ('PK','UQ')
            WHERE {UserTableFilter} AND i.type IN (1,2,3,5,6) AND i.is_hypothetical = 0
            ORDER BY i.object_id, i.index_id", r =>
        {
            if (!byId.TryGetValue(r.GetInt32(0), out var t)) return;
            var ix = new IndexDef
            {
                Name = S(r, 2), TypeDesc = S(r, 3).Replace('_', ' '), IsUnique = r.GetBoolean(4), IsPrimaryKey = r.GetBoolean(5),
                IsUniqueConstraint = r.GetBoolean(6), Filter = S(r, 7), IgnoreDupKey = r.GetBoolean(8), IsSystemNamed = r.GetBoolean(9),
                IsDisabled = r.GetBoolean(10), FillFactor = r.GetByte(11), XmlPrimary = S(r, 12), XmlKind = S(r, 13)
            };
            t.Indexes.Add(ix); idx[(r.GetInt32(0), r.GetInt32(1))] = ix;
        }, ct);

        await Q(cn, $@"SELECT ic.object_id, ic.index_id, c.name, ic.key_ordinal, ic.is_descending_key, ic.is_included_column
            FROM sys.index_columns ic
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            JOIN sys.tables t ON t.object_id = ic.object_id
            WHERE {UserTableFilter}
            ORDER BY ic.object_id, ic.index_id, ic.key_ordinal, ic.index_column_id", r =>
        {
            if (!idx.TryGetValue((r.GetInt32(0), r.GetInt32(1)), out var ix)) return;
            var name = S(r, 2);
            if (ix.IsColumnstore)
            {
                if (ix.TypeDesc.StartsWith("NONCLUSTERED")) ix.KeyColumns.Add(new IndexCol { Name = name });
            }
            else if (ix.IsXml) { if (ix.KeyColumns.Count == 0) ix.KeyColumns.Add(new IndexCol { Name = name }); }
            else if (r.GetBoolean(5)) ix.Included.Add(name);
            else if (r.GetByte(3) > 0) ix.KeyColumns.Add(new IndexCol { Name = name, Descending = r.GetBoolean(4) });
            // key_ordinal = 0 & không included: cột partition -> bỏ qua
        }, ct);

        await Q(cn, $@"SELECT d.parent_object_id, c.name, d.name, d.definition, d.is_system_named
            FROM sys.default_constraints d
            JOIN sys.columns c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id
            JOIN sys.tables t ON t.object_id = d.parent_object_id
            WHERE {UserTableFilter}", r =>
        {
            if (!byId.TryGetValue(r.GetInt32(0), out var t)) return;
            t.Defaults.Add(new DefaultDef { Column = S(r, 1), Name = S(r, 2), Definition = S(r, 3), IsSystemNamed = r.GetBoolean(4) });
        }, ct);

        await Q(cn, $@"SELECT k.parent_object_id, k.name, k.definition, k.is_system_named, k.is_disabled, k.is_not_trusted
            FROM sys.check_constraints k JOIN sys.tables t ON t.object_id = k.parent_object_id
            WHERE {UserTableFilter}", r =>
        {
            if (!byId.TryGetValue(r.GetInt32(0), out var t)) return;
            t.Checks.Add(new CheckDef { Name = S(r, 1), Definition = S(r, 2), IsSystemNamed = r.GetBoolean(3), IsDisabled = r.GetBoolean(4), IsNotTrusted = r.GetBoolean(5) });
        }, ct);

        var fks = new Dictionary<int, ForeignKeyDef>();
        await Q(cn, $@"SELECT f.object_id, f.parent_object_id, f.name, f.is_system_named, rs.name, rt.name,
                f.delete_referential_action_desc, f.update_referential_action_desc, f.is_disabled, f.is_not_for_replication, f.is_not_trusted
            FROM sys.foreign_keys f
            JOIN sys.tables t ON t.object_id = f.parent_object_id
            JOIN sys.tables rt ON rt.object_id = f.referenced_object_id
            JOIN sys.schemas rs ON rs.schema_id = rt.schema_id
            WHERE {UserTableFilter}", r =>
        {
            if (!byId.TryGetValue(r.GetInt32(1), out var t)) return;
            var fk = new ForeignKeyDef
            {
                Name = S(r, 2), IsSystemNamed = r.GetBoolean(3), Schema = t.Schema, Table = t.Name, RefSchema = S(r, 4), RefTable = S(r, 5),
                OnDelete = S(r, 6), OnUpdate = S(r, 7), IsDisabled = r.GetBoolean(8), NotForReplication = r.GetBoolean(9), IsNotTrusted = r.GetBoolean(10)
            };
            t.ForeignKeys.Add(fk); fks[r.GetInt32(0)] = fk;
        }, ct);

        await Q(cn, @"SELECT fc.constraint_object_id, pc.name, rc.name
            FROM sys.foreign_key_columns fc
            JOIN sys.columns pc ON pc.object_id = fc.parent_object_id AND pc.column_id = fc.parent_column_id
            JOIN sys.columns rc ON rc.object_id = fc.referenced_object_id AND rc.column_id = fc.referenced_column_id
            ORDER BY fc.constraint_object_id, fc.constraint_column_id", r =>
        {
            if (!fks.TryGetValue(r.GetInt32(0), out var fk)) return;
            fk.Columns.Add(S(r, 1)); fk.RefColumns.Add(S(r, 2));
        }, ct);

        var viewById = new Dictionary<int, ModuleDef>();
        await Q(cn, @"SELECT s.name, o.name, RTRIM(o.type), o.type_desc, m.definition, m.uses_ansi_nulls, m.uses_quoted_identifier,
                m.is_schema_bound, ps.name, po.name, ISNULL(tr.is_disabled, 0), o.object_id
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            JOIN sys.sql_modules m ON m.object_id = o.object_id
            LEFT JOIN sys.objects po ON po.object_id = o.parent_object_id AND o.type = 'TR'
            LEFT JOIN sys.schemas ps ON ps.schema_id = po.schema_id
            LEFT JOIN sys.triggers tr ON tr.object_id = o.object_id
            WHERE o.is_ms_shipped = 0 AND o.type IN ('V','P','FN','IF','TF','TR')
              AND NOT EXISTS (SELECT 1 FROM sys.extended_properties ep WHERE ep.major_id = o.object_id AND ep.name = 'microsoft_database_tools_support')", r =>
        {
            var md = new ModuleDef
            {
                Schema = S(r, 0), Name = S(r, 1), Type = S(r, 2), TypeDesc = S(r, 3), Definition = S(r, 4),
                AnsiNulls = !r.IsDBNull(5) && r.GetBoolean(5), QuotedIdentifier = !r.IsDBNull(6) && r.GetBoolean(6),
                IsSchemaBound = !r.IsDBNull(7) && r.GetBoolean(7), ParentSchema = S(r, 8), ParentName = S(r, 9),
                IsDisabled = r.GetBoolean(10)
            };
            Ddl.FixModuleName(md);
            m.Modules[md.Key] = md;
            if (md.Type == "V") viewById[r.GetInt32(11)] = md;
        }, ct);

        // DDL trigger mức database
        await Q(cn, @"SELECT t.name, m.definition, m.uses_ansi_nulls, m.uses_quoted_identifier, t.is_disabled
            FROM sys.triggers t JOIN sys.sql_modules m ON m.object_id = t.object_id WHERE t.parent_class = 0 AND t.is_ms_shipped = 0", r =>
        {
            var md = new ModuleDef { Schema = "DATABASE", Name = S(r, 0), Type = "DT", TypeDesc = "DDL_TRIGGER", Definition = S(r, 1),
                AnsiNulls = !r.IsDBNull(2) && r.GetBoolean(2), QuotedIdentifier = !r.IsDBNull(3) && r.GetBoolean(3), IsDisabled = r.GetBoolean(4) };
            Ddl.FixModuleName(md);
            m.Modules[md.Key] = md;
        }, ct);

        // Index trên view (indexed view)
        var vidx = new Dictionary<(int, int), IndexDef>();
        await Q(cn, @"SELECT i.object_id, i.index_id, i.name, i.type_desc, i.is_unique, i.filter_definition, i.ignore_dup_key, i.is_disabled, i.fill_factor
            FROM sys.indexes i JOIN sys.views v ON v.object_id = i.object_id
            WHERE v.is_ms_shipped = 0 AND i.type IN (1,2,5,6) AND i.is_hypothetical = 0
            ORDER BY i.object_id, i.index_id", r =>
        {
            if (!viewById.TryGetValue(r.GetInt32(0), out var v)) return;
            var ix = new IndexDef { Name = S(r, 2), TypeDesc = S(r, 3).Replace('_', ' '), IsUnique = r.GetBoolean(4), Filter = S(r, 5), IgnoreDupKey = r.GetBoolean(6), IsDisabled = r.GetBoolean(7), FillFactor = r.GetByte(8) };
            v.Indexes.Add(ix); vidx[(r.GetInt32(0), r.GetInt32(1))] = ix;
        }, ct);
        if (vidx.Count > 0)
            await Q(cn, @"SELECT ic.object_id, ic.index_id, c.name, ic.key_ordinal, ic.is_descending_key, ic.is_included_column
                FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                JOIN sys.views v ON v.object_id = ic.object_id
                ORDER BY ic.object_id, ic.index_id, ic.key_ordinal, ic.index_column_id", r =>
            {
                if (!vidx.TryGetValue((r.GetInt32(0), r.GetInt32(1)), out var ix)) return;
                if (r.GetBoolean(5)) ix.Included.Add(S(r, 2));
                else if (r.GetByte(3) > 0) ix.KeyColumns.Add(new IndexCol { Name = S(r, 2), Descending = r.GetBoolean(4) });
            }, ct);

        // Phụ thuộc: default/check constraint quy về bảng cha
        await Q(cn, @"SELECT DISTINCT rs.name, ro.name, ds.name, dob.name
            FROM sys.sql_expression_dependencies d
            JOIN sys.objects o0 ON o0.object_id = d.referencing_id
            JOIN sys.objects ro ON ro.object_id = CASE WHEN o0.type IN ('D','C') THEN o0.parent_object_id ELSE o0.object_id END
            JOIN sys.schemas rs ON rs.schema_id = ro.schema_id
            JOIN sys.objects dob ON dob.object_id = d.referenced_id JOIN sys.schemas ds ON ds.schema_id = dob.schema_id
            WHERE d.referenced_id IS NOT NULL AND ro.object_id <> d.referenced_id", r =>
        {
            m.Dependencies.Add(new DepRef(Keys.Of(S(r, 0), S(r, 1)), Keys.Of(S(r, 2), S(r, 3))));
        }, ct);

        await Q(cn, @"SELECT s.name, q.name, TYPE_NAME(q.system_type_id), q.precision, q.scale,
                CAST(q.start_value AS decimal(38,0)), CAST(q.increment AS decimal(38,0)),
                CAST(q.minimum_value AS decimal(38,0)), CAST(q.maximum_value AS decimal(38,0)),
                q.is_cycling, q.is_cached, q.cache_size
            FROM sys.sequences q JOIN sys.schemas s ON s.schema_id = q.schema_id", r =>
        {
            var sq = new SequenceDef
            {
                Schema = S(r, 0), Name = S(r, 1), TypeName = S(r, 2), Precision = r.GetByte(3), Scale = r.GetByte(4),
                Start = r.GetDecimal(5), Increment = r.GetDecimal(6), Min = r.GetDecimal(7), Max = r.GetDecimal(8),
                Cycle = r.GetBoolean(9), Cached = r.GetBoolean(10), CacheSize = r.IsDBNull(11) ? null : r.GetInt32(11)
            };
            m.Sequences[Keys.Of(sq.Schema, sq.Name)] = sq;
        }, ct);

        await Q(cn, @"SELECT s.name, y.name, y.base_object_name FROM sys.synonyms y JOIN sys.schemas s ON s.schema_id = y.schema_id", r =>
        {
            var sy = new SynonymDef { Schema = S(r, 0), Name = S(r, 1), Base = S(r, 2) };
            m.Synonyms[Keys.Of(sy.Schema, sy.Name)] = sy;
        }, ct);

        await ReadStorageAsync(cn, m, byId, idx, vidx, cat, UserTableFilter, ct);
        await ReadExtrasAsync(cn, m, ct);
        log?.Invoke($"  {m.ServerName}/{m.Database}: {m.UserTypes.Count} user type, {m.ExtProps.Count} extended property, {m.Principals.Count} user/role, {m.Permissions.Count} quyền");
        log?.Invoke($"  {m.ServerName}/{m.Database}: {m.Tables.Count} bảng, {m.Modules.Count} module, {m.Sequences.Count} sequence, {m.Synonyms.Count} synonym");
        return m;
    }

    /// <summary>Nén dữ liệu, temporal, masking, mã hóa cột – và ghi nhận những thứ chưa hỗ trợ vào Notices.</summary>
    static async Task ReadStorageAsync(SqlConnection cn, DbModel m, Dictionary<int, TableDef> byId, Dictionary<(int, int), IndexDef> idx,
        Dictionary<(int, int), IndexDef> vidx, HashSet<string> cat, string filter, CancellationToken ct)
    {
        void N(string obj, string msg) => m.Notices.Add(new Notice { Object = obj, Message = msg });

        await Q(cn, @"SELECT p.object_id, p.index_id, MIN(p.data_compression_desc), MAX(p.data_compression_desc)
            FROM sys.partitions p JOIN sys.objects o ON o.object_id = p.object_id WHERE o.is_ms_shipped = 0 AND o.type IN ('U','V')
            GROUP BY p.object_id, p.index_id HAVING MAX(p.data_compression) > 0", r =>
        {
            var c = S(r, 2); if (c != S(r, 3) || c is "NONE" or "COLUMNSTORE") return;   // mỗi partition một kiểu: không biểu diễn được
            var k = (r.GetInt32(0), r.GetInt32(1));
            if (k.Item2 == 0) { if (byId.TryGetValue(k.Item1, out var t)) t.Compression = c; }
            else if (idx.TryGetValue(k, out var ix) || vidx.TryGetValue(k, out ix)) ix.Compression = c;
        }, ct);

        if (cat.Contains("tables.temporal_type"))
        {
            bool ret = cat.Contains("tables.history_retention_period");
            await Q(cn, $@"SELECT t.object_id, SCHEMA_NAME(h.schema_id), h.name, sc.name, ec.name, {(ret ? "t.history_retention_period, t.history_retention_period_unit_desc" : "NULL, NULL")}
                FROM sys.tables t JOIN sys.tables h ON h.object_id = t.history_table_id
                JOIN sys.periods p ON p.object_id = t.object_id
                JOIN sys.columns sc ON sc.object_id = t.object_id AND sc.column_id = p.start_column_id
                JOIN sys.columns ec ON ec.object_id = t.object_id AND ec.column_id = p.end_column_id
                WHERE t.temporal_type = 2", r =>
            {
                if (!byId.TryGetValue(r.GetInt32(0), out var t)) return;
                t.IsTemporal = true; t.HistorySchema = S(r, 1); t.HistoryTable = S(r, 2); t.PeriodStart = S(r, 3); t.PeriodEnd = S(r, 4);
                if (!r.IsDBNull(5) && r.GetInt32(5) > 0) t.Retention = $"{r.GetInt32(5)} {S(r, 6)}{(S(r, 6).EndsWith('S') ? "" : "S")}";
            }, ct);
            await Q(cn, $"SELECT c.object_id, c.name, c.generated_always_type, c.is_hidden FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id WHERE {filter} AND c.generated_always_type IN (1,2)", r =>
            {
                if (byId.TryGetValue(r.GetInt32(0), out var t) && t.Col(S(r, 1)) is { } c) { c.GeneratedAlways = r.GetByte(2); c.IsHidden = r.GetBoolean(3); }
            }, ct);
        }
        if (cat.Contains("columns.is_masked"))
            await Q(cn, $@"SELECT c.object_id, c.name, c.masking_function,
                    CASE WHEN ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'UNMASK'), 0) = 1
                           OR ISNULL(HAS_PERMS_BY_NAME(QUOTENAME(SCHEMA_NAME(t.schema_id)) + '.' + QUOTENAME(t.name), 'OBJECT', 'UNMASK', c.name, 'COLUMN'), 0) = 1 THEN 0 ELSE 1 END
                FROM sys.masked_columns c JOIN sys.tables t ON t.object_id = c.object_id WHERE {filter}", r =>
            {
                if (byId.TryGetValue(r.GetInt32(0), out var t) && t.Col(S(r, 1)) is { } c) { c.MaskFunction = S(r, 2); c.MaskBlocked = r.GetInt32(3) == 1; }
            }, ct);
        if (cat.Contains("columns.encryption_type"))
            await Q(cn, $"SELECT c.object_id, c.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id WHERE {filter} AND c.encryption_type IS NOT NULL", r =>
            {
                if (!byId.TryGetValue(r.GetInt32(0), out var t) || t.Col(S(r, 1)) is not { } c) return;
                c.IsEncrypted = true; N($"{t.Key}.{c.Name}", "Cột Always Encrypted: không so sánh được khóa mã hóa và dữ liệu.");
            }, ct);
        if (cat.Contains("security_predicates.target_object_id"))
            await Q(cn, @"SELECT DISTINCT p.target_object_id FROM sys.security_predicates p JOIN sys.security_policies s ON s.object_id = p.object_id WHERE s.is_enabled = 1 AND p.predicate_type = 0", r =>
            {
                if (!byId.TryGetValue(r.GetInt32(0), out var t)) return;
                t.HasRowSecurity = true; N(t.Key, "Có security policy (row-level security): policy không được so sánh.");
            }, ct);

        // ---- chưa hỗ trợ: chỉ báo
        await Q(cn, $@"SELECT DISTINCT s.name, t.name, i.name, ds.name FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
            JOIN sys.data_spaces ds ON ds.data_space_id = i.data_space_id WHERE {filter} AND ds.type = 'PS'", r =>
            N(Keys.Of(S(r, 0), S(r, 1)), $"Partition ({(r.IsDBNull(2) ? "heap" : S(r, 2))} trên scheme {S(r, 3)}): partition function / scheme không được so sánh, script tạo bảng không có partition."), ct);
        await Q(cn, $@"SELECT s.name, t.name, i.type_desc, i.name FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE {filter} AND i.type NOT IN (0,1,2,3,5,6)", r => N(Keys.Of(S(r, 0), S(r, 1)), $"Index {S(r, 3)} loại {S(r, 2)}: không được so sánh."), ct);
        await Q(cn, @"SELECT SCHEMA_NAME(o.schema_id), o.name FROM sys.fulltext_indexes f JOIN sys.objects o ON o.object_id = f.object_id", r =>
            N(Keys.Of(S(r, 0), S(r, 1)), "Full-text index: không được so sánh."), ct);
        if (cat.Contains("tables.is_memory_optimized"))
            await Q(cn, $"SELECT SCHEMA_NAME(t.schema_id), t.name FROM sys.tables t WHERE {filter} AND t.is_memory_optimized = 1", r =>
                N(Keys.Of(S(r, 0), S(r, 1)), "Bảng memory-optimized: script sinh ra là bảng thường."), ct);
        if (cat.Contains("tables.is_node"))
            await Q(cn, $"SELECT SCHEMA_NAME(t.schema_id), t.name FROM sys.tables t WHERE {filter} AND (t.is_node = 1 OR t.is_edge = 1)", r =>
                N(Keys.Of(S(r, 0), S(r, 1)), "Bảng graph (NODE / EDGE): script sinh ra là bảng thường."), ct);
        if (cat.Contains("tables.is_external"))
            await Q(cn, $"SELECT SCHEMA_NAME(t.schema_id), t.name FROM sys.tables t WHERE {filter} AND t.is_external = 1", r =>
                N(Keys.Of(S(r, 0), S(r, 1)), "External table: script sinh ra là bảng thường."), ct);
        await Q(cn, "SELECT SCHEMA_NAME(schema_id), name, type_desc FROM sys.objects WHERE is_ms_shipped = 0 AND type IN ('AF','PC','FS','FT','TA')", r =>
            N(Keys.Of(S(r, 0), S(r, 1)), $"Đối tượng CLR ({S(r, 2)}): không được so sánh."), ct);
        foreach (var md in m.Modules.Values.Where(x => x.Definition == null))
            N(md.Key, "Module mã hóa (WITH ENCRYPTION) hoặc thiếu quyền VIEW DEFINITION: không đọc được nội dung nên không biết hai bên có khác nhau.");
        foreach (var md in m.Modules.Values.Where(x => x.DefinitionName != null))
            N(md.Key, $"Object đã đổi tên bằng sp_rename nhưng định nghĩa còn ghi {md.DefinitionName}. SqlSync dùng tên hiện tại khi sinh script.");
        foreach (var f in m.Tables.Values.SelectMany(t => t.ForeignKeys).Where(f => f.IsNotTrusted && !f.IsDisabled))
            N(f.TableKey, $"Foreign key {f.Name} đang bật nhưng untrusted (WITH NOCHECK): có thể có dòng mồ côi.");
    }

    /// <summary>Đọc user-defined type, extended property, quyền, user/role.</summary>
    static async Task ReadExtrasAsync(SqlConnection cn, DbModel m, CancellationToken ct)
    {
        // ---- User-defined types
        var ttById = new Dictionary<int, UserTypeDef>();
        await Q(cn, @"SELECT s.name, t.name, t.is_table_type, TYPE_NAME(t.system_type_id), t.max_length, t.precision, t.scale, t.is_nullable, tt.type_table_object_id
            FROM sys.types t JOIN sys.schemas s ON s.schema_id = t.schema_id
            LEFT JOIN sys.table_types tt ON tt.user_type_id = t.user_type_id
            WHERE t.is_user_defined = 1 AND t.is_assembly_type = 0", r =>
        {
            var u = new UserTypeDef { Schema = S(r, 0), Name = S(r, 1), IsTable = r.GetBoolean(2), Nullable = r.GetBoolean(7) };
            if (!u.IsTable)
                u.BaseType = Ddl.TypeOf(new ColumnDef { TypeName = S(r, 3), MaxLength = r.GetInt16(4), Precision = r.GetByte(5), Scale = r.GetByte(6) });
            else { u.Table = new TableDef { Schema = u.Schema, Name = u.Name }; ttById[r.GetInt32(8)] = u; }
            m.UserTypes[u.Key] = u;
        }, ct);
        if (ttById.Count > 0)
        {
            var ids = string.Join(",", ttById.Keys);
            await Q(cn, $@"SELECT c.object_id, c.column_id, c.name,
                    CASE WHEN ty.is_user_defined = 0 THEN ty.name ELSE TYPE_NAME(c.system_type_id) END, c.max_length, c.precision, c.scale,
                    c.is_nullable, c.is_identity, c.collation_name, c.is_computed, cc.definition, ISNULL(cc.is_persisted, 0),
                    CASE WHEN ty.is_user_defined = 1 AND ty.is_assembly_type = 0 THEN SCHEMA_NAME(ty.schema_id) + '.' + ty.name END
                FROM sys.columns c JOIN sys.types ty ON ty.user_type_id = c.user_type_id
                LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
                WHERE c.object_id IN ({ids}) ORDER BY c.object_id, c.column_id", r =>
            {
                ttById[r.GetInt32(0)].Table.Columns.Add(new ColumnDef
                {
                    Ordinal = r.GetInt32(1), Name = S(r, 2), TypeName = S(r, 3), MaxLength = r.GetInt16(4), Precision = r.GetByte(5), Scale = r.GetByte(6),
                    Nullable = r.GetBoolean(7), IsIdentity = r.GetBoolean(8), Seed = 1, Increment = 1, Collation = S(r, 9), IsComputed = r.GetBoolean(10),
                    ComputedDef = S(r, 11), Persisted = r.GetBoolean(12), UserType = S(r, 13)
                });
            }, ct);
            var tix = new Dictionary<(int, int), IndexDef>();
            await Q(cn, $@"SELECT i.object_id, i.index_id, i.name, i.type_desc, i.is_unique, i.is_primary_key, i.is_unique_constraint, i.ignore_dup_key
                FROM sys.indexes i WHERE i.object_id IN ({ids}) AND i.type IN (1,2)", r =>
            {
                var ix = new IndexDef { Name = S(r, 2), TypeDesc = S(r, 3).Replace('_', ' '), IsUnique = r.GetBoolean(4), IsPrimaryKey = r.GetBoolean(5),
                    IsUniqueConstraint = r.GetBoolean(6), IgnoreDupKey = r.GetBoolean(7), IsSystemNamed = true };
                ttById[r.GetInt32(0)].Table.Indexes.Add(ix); tix[(r.GetInt32(0), r.GetInt32(1))] = ix;
            }, ct);
            await Q(cn, $@"SELECT ic.object_id, ic.index_id, c.name, ic.key_ordinal, ic.is_descending_key, ic.is_included_column
                FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE ic.object_id IN ({ids}) ORDER BY ic.object_id, ic.index_id, ic.key_ordinal", r =>
            {
                if (!tix.TryGetValue((r.GetInt32(0), r.GetInt32(1)), out var ix)) return;
                if (r.GetBoolean(5)) ix.Included.Add(S(r, 2)); else ix.KeyColumns.Add(new IndexCol { Name = S(r, 2), Descending = r.GetBoolean(4) });
            }, ct);
            await Q(cn, $"SELECT parent_object_id, definition FROM sys.check_constraints WHERE parent_object_id IN ({ids}) ORDER BY definition", r =>
                ttById[r.GetInt32(0)].Table.Checks.Add(new CheckDef { Definition = S(r, 1), IsSystemNamed = true }), ct);
            await Q(cn, $@"SELECT d.parent_object_id, c.name, d.definition FROM sys.default_constraints d
                JOIN sys.columns c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id WHERE d.parent_object_id IN ({ids})", r =>
                ttById[r.GetInt32(0)].Table.Defaults.Add(new DefaultDef { Column = S(r, 1), Definition = S(r, 2), IsSystemNamed = true }), ct);
        }
        // phụ thuộc vào type (tham số module, cột bảng/view/TVF, cột table type)
        await Q(cn, @"SELECT SCHEMA_NAME(o.schema_id), o.name, SCHEMA_NAME(t.schema_id), t.name
            FROM sys.parameters p JOIN sys.objects o ON o.object_id = p.object_id JOIN sys.types t ON t.user_type_id = p.user_type_id
            WHERE t.is_user_defined = 1 AND t.is_assembly_type = 0
            UNION
            SELECT SCHEMA_NAME(o.schema_id), o.name, SCHEMA_NAME(t.schema_id), t.name
            FROM sys.columns c JOIN sys.objects o ON o.object_id = c.object_id JOIN sys.types t ON t.user_type_id = c.user_type_id
            WHERE t.is_user_defined = 1 AND t.is_assembly_type = 0 AND o.type IN ('U','V','TF','IF')
            UNION
            SELECT SCHEMA_NAME(tt.schema_id), tt.name, SCHEMA_NAME(t.schema_id), t.name
            FROM sys.table_types tt JOIN sys.columns c ON c.object_id = tt.type_table_object_id JOIN sys.types t ON t.user_type_id = c.user_type_id
            WHERE t.is_user_defined = 1 AND t.is_assembly_type = 0", r =>
            m.Dependencies.Add(new DepRef(Keys.Of(S(r, 0), S(r, 1)), "type:" + Keys.Of(S(r, 2), S(r, 3)))), ct);

        // ---- Extended properties (schema / object / cột / tham số / index / type)
        await Q(cn, @"SELECT s.name, x.l1, x.obj, x.l2, x.minor, ep.name, CAST(ep.value AS nvarchar(max))
            FROM sys.extended_properties ep
            LEFT JOIN sys.objects o ON ep.class IN (1,2,7) AND o.object_id = ep.major_id
            LEFT JOIN sys.objects po ON po.object_id = o.parent_object_id
            LEFT JOIN sys.types ty ON ep.class = 6 AND ty.user_type_id = ep.major_id
            CROSS APPLY (SELECT
                CASE ep.class WHEN 3 THEN ep.major_id WHEN 6 THEN ty.schema_id ELSE o.schema_id END AS sch,
                CASE WHEN ep.class = 6 THEN 'TYPE' WHEN ep.class = 3 THEN NULL
                     WHEN o.parent_object_id <> 0 THEN CASE po.type WHEN 'V' THEN 'VIEW' ELSE 'TABLE' END
                     ELSE CASE RTRIM(o.type) WHEN 'U' THEN 'TABLE' WHEN 'V' THEN 'VIEW' WHEN 'P' THEN 'PROCEDURE' WHEN 'FN' THEN 'FUNCTION'
                          WHEN 'IF' THEN 'FUNCTION' WHEN 'TF' THEN 'FUNCTION' WHEN 'SO' THEN 'SEQUENCE' WHEN 'SN' THEN 'SYNONYM' END END AS l1,
                CASE WHEN ep.class = 6 THEN ty.name WHEN ep.class = 3 THEN NULL WHEN o.parent_object_id <> 0 THEN po.name ELSE o.name END AS obj,
                CASE WHEN ep.class = 1 AND ep.minor_id > 0 THEN 'COLUMN' WHEN ep.class = 2 THEN 'PARAMETER' WHEN ep.class = 7 THEN 'INDEX'
                     WHEN ep.class = 1 AND o.parent_object_id <> 0 THEN CASE WHEN o.type = 'TR' THEN 'TRIGGER' ELSE 'CONSTRAINT' END END AS l2,
                CASE WHEN ep.class = 1 AND ep.minor_id > 0 THEN COL_NAME(ep.major_id, ep.minor_id)
                     WHEN ep.class = 2 THEN (SELECT name FROM sys.parameters WHERE object_id = ep.major_id AND parameter_id = ep.minor_id)
                     WHEN ep.class = 7 THEN (SELECT name FROM sys.indexes WHERE object_id = ep.major_id AND index_id = ep.minor_id)
                     WHEN ep.class = 1 AND o.parent_object_id <> 0 THEN o.name END AS minor) x
            JOIN sys.schemas s ON s.schema_id = x.sch
            WHERE ep.class IN (1,2,3,6,7) AND ep.name <> 'microsoft_database_tools_support'
              AND (o.object_id IS NULL OR o.is_ms_shipped = 0)", r =>
            m.ExtProps.Add(new ExtProp { Level0 = "SCHEMA", Schema = S(r, 0), Level1Type = S(r, 1), Object = S(r, 2), Level2Type = S(r, 3), Minor = S(r, 4), Name = S(r, 5), Value = S(r, 6) }), ct);

        // ---- Users / roles
        await Q(cn, @"SELECT dp.name, CASE WHEN dp.type = 'S' AND dp.authentication_type = 0 THEN 'USER_WITHOUT_LOGIN' ELSE dp.type_desc END,
                sp.name, dp.default_schema_name
            FROM sys.database_principals dp LEFT JOIN sys.server_principals sp ON sp.sid = dp.sid
            WHERE dp.principal_id BETWEEN 5 AND 16383 AND dp.is_fixed_role = 0 AND dp.type IN ('S','U','G','R') AND dp.name NOT LIKE '##%'", r =>
            m.Principals[S(r, 0)] = new PrincipalDef { Name = S(r, 0), Type = S(r, 1), Login = S(r, 2), DefaultSchema = S(r, 3) }, ct);
        await Q(cn, @"SELECT r.name, mb.name FROM sys.database_role_members rm
            JOIN sys.database_principals r ON r.principal_id = rm.role_principal_id
            JOIN sys.database_principals mb ON mb.principal_id = rm.member_principal_id
            WHERE mb.name <> 'dbo'", r =>
        {
            if (m.Principals.TryGetValue(S(r, 1), out var p)) p.MemberOf.Add(S(r, 0));
        }, ct);

        // ---- Quyền GRANT/DENY
        await Q(cn, @"SELECT p.state_desc, p.permission_name,
                CASE p.class WHEN 0 THEN 'DATABASE' WHEN 1 THEN 'OBJECT' WHEN 3 THEN 'SCHEMA' WHEN 6 THEN 'TYPE' END,
                CASE p.class WHEN 1 THEN SCHEMA_NAME(o.schema_id) WHEN 3 THEN SCHEMA_NAME(p.major_id) WHEN 6 THEN SCHEMA_NAME(t.schema_id) END,
                CASE p.class WHEN 1 THEN o.name WHEN 6 THEN t.name END,
                CASE WHEN p.class = 1 AND p.minor_id > 0 THEN COL_NAME(p.major_id, p.minor_id) END,
                pr.name
            FROM sys.database_permissions p
            JOIN sys.database_principals pr ON pr.principal_id = p.grantee_principal_id
            LEFT JOIN sys.objects o ON p.class = 1 AND o.object_id = p.major_id
            LEFT JOIN sys.types t ON p.class = 6 AND t.user_type_id = p.major_id
            WHERE p.class IN (0,1,3,6) AND p.permission_name <> 'CONNECT'
              AND pr.name NOT IN ('dbo','guest','sys','INFORMATION_SCHEMA') AND pr.name NOT LIKE '##%'
              AND (p.class <> 1 OR o.is_ms_shipped = 0)", r =>
            m.Permissions.Add(new PermDef { State = S(r, 0), Permission = S(r, 1), Class = S(r, 2), Schema = S(r, 3), Object = S(r, 4), Column = S(r, 5), Grantee = S(r, 6) }), ct);
    }

    public static async Task Q(SqlConnection cn, string sql, Action<SqlDataReader> row, CancellationToken ct)
    {
        await using var cmd = new SqlCommand(sql, cn) { CommandTimeout = 300 };
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) row(r);
    }

    static string S(SqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i).ToString();
}
