using Microsoft.Data.SqlClient;

namespace SqlSync.Core;

public class ReviewWarning
{
    public string Level { get; set; }   // high | medium | info
    public string Object { get; set; }
    public string Message { get; set; }
}

public class ReviewItem
{
    public string Id { get; set; }
    public string Type { get; set; }
    public string Schema { get; set; }
    public string Name { get; set; }
    public string Status { get; set; }
    public string Action { get; set; }
    public bool Auto { get; set; }
    public string Reason { get; set; }
}

public class ReviewResult
{
    public List<ReviewItem> Items { get; set; } = new();
    public List<ReviewWarning> Warnings { get; set; } = new();
    public List<string> FinalIds { get; set; } = new();
    public bool DataChecked { get; set; }
}

/// <summary>Màn "Review deployment": danh sách thay đổi + cảnh báo mất dữ liệu (kiểm tra trực tiếp trên dữ liệu Target).</summary>
public static class SchemaReview
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;

    public static string ActionOf(string status) => status switch
    {
        DiffStatus.OnlyInSource => "CREATE",
        DiffStatus.OnlyInTarget => "DROP",
        DiffStatus.Different => "ALTER",
        _ => "-"
    };

    public static async Task<ReviewResult> BuildAsync(SchemaCompareResult r, ICollection<string> ids, ConnInfo targetConn, Job job, CancellationToken ct)
    {
        var o = r.Options;
        var res = new ReviewResult();
        var sel = new HashSet<string>(ids ?? r.Items.Where(i => i.Status != DiffStatus.Identical).Select(i => i.Id), CI);
        var auto = o.IncludeDependencies ? SchemaComparer.ExpandSelection(r, sel) : new Dictionary<string, string>();
        sel.UnionWith(auto.Keys);
        var items = r.Items.Where(i => sel.Contains(i.Id) && i.Status != DiffStatus.Identical).ToList();
        res.FinalIds = items.Select(i => i.Id).ToList();
        foreach (var i in items)
            res.Items.Add(new ReviewItem
            {
                Id = i.Id, Type = i.Type, Schema = i.Schema, Name = i.Name, Status = i.Status, Action = ActionOf(i.Status),
                Auto = auto.ContainsKey(i.Id), Reason = auto.TryGetValue(i.Id, out var why) ? why : null
            });

        void W(string level, string obj, string msg) => res.Warnings.Add(new ReviewWarning { Level = level, Object = obj, Message = msg });
        var renamedTables = new HashSet<string>(r.Renames.Select(x => x.TableKey), CI);
        foreach (var x in r.Renames.Where(x => sel.Contains("Table:" + x.TableKey)))
            W("info", x.TableKey, x.Kind == "table" ? $"Đổi tên bảng {x.OldSchema}.{x.OldName} → {x.Schema}.{x.NewName} bằng sp_rename (giữ dữ liệu){(x.Auto ? " – tự phát hiện, kiểm tra lại" : "")}."
                                                     : $"Đổi tên cột [{x.OldName}] → [{x.NewName}] bằng sp_rename (giữ dữ liệu){(x.Auto ? " – tự phát hiện, kiểm tra lại" : "")}.");
        foreach (var (id, why) in auto) { var i = r.Items.First(x => x.Id == id); W("info", $"{i.Schema}.{i.Name}", $"Tự thêm vào triển khai: {why}"); }

        var checks = new List<(string Obj, string Level, string Sql, Func<long, string> Msg)>();
        var byKey = r.Items.Where(i => i.Type != "Schema").GroupBy(i => Keys.Of(i.Schema, i.Name), CI).ToDictionary(g => g.Key, g => g.First(), CI);
        var dropping = new HashSet<string>(items.Where(i => i.Status == DiffStatus.OnlyInTarget && i.Type != "Schema").Select(i => Keys.Of(i.Schema, i.Name)), CI);

        foreach (var i in items)
        {
            var key = Keys.Of(i.Schema, i.Name);
            var obj = i.Type == "Schema" ? i.Name : key;
            if (i.Type == "Table" && i.Status == DiffStatus.OnlyInTarget && i.TargetRows > 0)
                W("high", obj, $"DROP bảng đang có {i.TargetRows:N0} dòng – dữ liệu sẽ mất.");

            if (i.Type == "Table" && i.Status == DiffStatus.OnlyInTarget && r.Target.Tables.TryGetValue(key, out var tmpT) && tmpT.IsTemporal)
                W("high", obj, $"Bảng temporal: bảng lịch sử {tmpT.HistorySchema}.{tmpT.HistoryTable} cũng bị DROP.");
            if (i.Type == "Table" && i.Status == DiffStatus.Different && r.Plans.TryGetValue(key, out var p))
            {
                bool renamed = renamedTables.Contains(key);
                var t = p.T; var tn = t.FullName;
                if (p.Blocked != null) { W("high", obj, $"Bảng này KHÔNG được triển khai: {p.Blocked}"); continue; }
                if (p.Temporal == "off") W("medium", obj, $"Tắt SYSTEM_VERSIONING: từ nay không ghi lịch sử nữa; bảng {t.HistorySchema}.{t.HistoryTable} được giữ lại như bảng thường.");
                foreach (var c in p.Drop.Where(c => c.IsComputed))
                    W("info", obj, $"DROP cột tính toán {c.Name} (không mất dữ liệu gốc).");
                foreach (var c in p.Drop.Where(c => !c.IsComputed))
                    W(t.RowCount > 0 ? "high" : "medium", obj, $"DROP cột {c.Name} ({Ddl.TypeOf(c)}){(t.RowCount > 0 ? $" – mất dữ liệu của {t.RowCount:N0} dòng" : "")}.");
                if (p.Rebuild) W("medium", obj, $"Bảng sẽ được REBUILD ({p.RebuildReason}) – copy {t.RowCount:N0} dòng sang bảng mới, khóa bảng trong lúc chạy.");
                foreach (var (sc, tc) in p.Alter)
                {
                    var col = Ddl.Q(tc.Name); var newType = Ddl.TypeOf(sc); var oldType = Ddl.TypeOf(tc);
                    if (!sc.Nullable && tc.Nullable)
                        checks.Add((obj, "medium", $"SELECT COUNT_BIG(*) FROM {tn} WHERE {col} IS NULL",
                            n => $"Cột {tc.Name} chuyển sang NOT NULL: {n:N0} dòng đang NULL sẽ được gán giá trị mặc định."));
                    if (newType == oldType) continue;
                    if (sc.IsString && tc.IsString)
                    {
                        bool narrowing = !sc.IsLob && sc.MaxLength >= 0 && (tc.MaxLength == -1 || NewBytes(sc, tc) < tc.MaxLength);
                        bool unicodeLoss = sc.TypeName is "char" or "varchar" or "text" && tc.TypeName is "nchar" or "nvarchar" or "ntext";
                        if (unicodeLoss)
                            checks.Add((obj, "high", $"SELECT COUNT_BIG(*) FROM {tn} WHERE {col} IS NOT NULL AND CAST(CAST({col} AS {newType}) AS nvarchar(max)) <> CAST({col} AS nvarchar(max))",
                                n => $"Cột {tc.Name}: {oldType} → {newType} – {n:N0} dòng chứa ký tự Unicode sẽ bị mất (thành '?')."));
                        if (!narrowing) continue;
                    }
                    if (sc.IsString && !sc.IsLob && sc.MaxLength >= 0 && (tc.MaxLength == -1 || NewBytes(sc, tc) < tc.MaxLength))
                    {
                        long limit = sc.TypeName is "nvarchar" or "nchar" ? sc.MaxLength / 2 : sc.MaxLength;
                        checks.Add((obj, "high", $"SELECT COUNT_BIG(*) FROM {tn} WHERE LEN({col}) > {limit}",
                            n => $"Cột {tc.Name}: {oldType} → {newType} – {n:N0} dòng dài hơn {limit} ký tự sẽ gây lỗi/cắt dữ liệu."));
                    }
                    else if (!sc.IsString && !sc.IsLob && !tc.IsLob && !sc.IsClrType && !tc.IsClrType && tc.TypeName is not ("text" or "ntext" or "image" or "xml" or "sql_variant"))
                    {
                        checks.Add((obj, "high", $"SELECT COUNT_BIG(*) FROM {tn} WHERE {col} IS NOT NULL AND (TRY_CAST({col} AS {newType}) IS NULL OR TRY_CAST({col} AS {newType}) <> {col})",
                            n => $"Cột {tc.Name}: {oldType} → {newType} – {n:N0} dòng không chuyển đổi được hoặc bị làm tròn/mất chính xác."));
                    }
                    else W("medium", obj, $"Cột {tc.Name} đổi kiểu {oldType} → {newType} – kiểm tra khả năng chuyển đổi dữ liệu.");
                }
                // PK / UNIQUE mới trên bảng có dữ liệu -> kiểm tra trùng
                foreach (var ix in p.AddIdx.Where(x => (x.IsUnique || x.IsConstraint) && !x.IsColumnstore && x.KeyColumns.All(k => t.Col(k.Name) != null)))
                {
                    if (t.Indexes.Any(ti => Ddl.IndexSig(ti) == Ddl.IndexSig(ix))) continue; // chỉ tạo lại, không đổi
                    var cols = string.Join(", ", ix.KeyColumns.Select(k => Ddl.Q(k.Name)));
                    var where = string.IsNullOrEmpty(ix.Filter) ? "" : $" WHERE {ix.Filter}";
                    checks.Add((obj, "high", $"SELECT COUNT_BIG(*) FROM (SELECT {cols} FROM {tn}{where} GROUP BY {cols} HAVING COUNT(*) > 1) d",
                        n => $"Tạo {(ix.IsPrimaryKey ? "PRIMARY KEY" : "UNIQUE")} ({string.Join(", ", ix.KeyColumns.Select(k => k.Name))}): {n:N0} giá trị bị trùng – sẽ lỗi."));
                }
                // CHECK mới
                if (!o.NoCheckNewConstraints)
                    foreach (var ck in p.AddChk.Where(c => !c.IsDisabled && !t.Checks.Any(tc => Ddl.CheckSig(tc) == Ddl.CheckSig(c))))
                        if (ColumnsExist(ck.Definition, t))
                            checks.Add((obj, "high", $"SELECT COUNT_BIG(*) FROM {tn} WHERE NOT {ck.Definition}",
                                n => $"CHECK {ck.Definition}: {n:N0} dòng vi phạm – sẽ lỗi khi tạo (hoặc bật 'WITH NOCHECK')."));
                // FK mới
                if (!o.IgnoreForeignKeys && !o.NoCheckNewConstraints && r.Source.Tables.TryGetValue(key, out var st))
                    foreach (var f in st.ForeignKeys.Where(f => !t.ForeignKeys.Any(tf => Ddl.FkSig(tf) == Ddl.FkSig(f)) && !f.IsDisabled))
                        if (r.Target.Tables.TryGetValue(f.RefKey, out var rt) && f.Columns.All(c => t.Col(c) != null) && f.RefColumns.All(c => rt.Col(c) != null))
                        {
                            var on = string.Join(" AND ", f.Columns.Zip(f.RefColumns, (a, b) => $"p.{Ddl.Q(b)} = c.{Ddl.Q(a)}"));
                            var nn = string.Join(" AND ", f.Columns.Select(a => $"c.{Ddl.Q(a)} IS NOT NULL"));
                            checks.Add((obj, "high", $"SELECT COUNT_BIG(*) FROM {tn} c WHERE {nn} AND NOT EXISTS (SELECT 1 FROM {rt.FullName} p WHERE {on})",
                                n => $"FOREIGN KEY → {f.RefSchema}.{f.RefTable}: {n:N0} dòng không có bản ghi cha – sẽ lỗi khi tạo (hoặc đồng bộ dữ liệu bảng cha trước / bật 'WITH NOCHECK')."));
                        }
            }

            // drop object mà object khác (vẫn giữ lại) phụ thuộc
            if (i.Status == DiffStatus.OnlyInTarget && i.Type != "Schema")
                foreach (var d in r.Target.Dependencies.Where(d => CI.Equals(d.To, key) && !dropping.Contains(d.From)).Select(d => d.From).Distinct(CI))
                    W("medium", obj, $"{d} đang tham chiếu tới đối tượng này – sẽ bị lỗi sau khi DROP.");

            // tham chiếu tới object đang khác nhưng không được chọn
            if (i.Status is DiffStatus.OnlyInSource or DiffStatus.Different && i.Type != "Schema")
                foreach (var d in r.Source.Dependencies.Where(d => CI.Equals(d.From, key)).Select(d => d.To).Distinct(CI))
                    if (byKey.TryGetValue(d, out var dep) && dep.Status != DiffStatus.Identical && !sel.Contains(dep.Id))
                        W("info", obj, $"Tham chiếu {dep.Type} {d} đang {(dep.Status == DiffStatus.OnlyInSource ? "chưa có ở Target" : "khác nhau")} nhưng không được chọn.");

            if (i.Type == "UserType" && i.Status == DiffStatus.Different)
            {
                var users = r.Target.Dependencies.Where(d => CI.Equals(d.To, "type:" + key)).Select(d => d.From).Distinct(CI).ToList();
                var blockers = users.Where(u => r.Target.Tables.ContainsKey(u) || r.Target.UserTypes.ContainsKey(u)).ToList();
                if (blockers.Count > 0) W("high", obj, $"Type đang được dùng cho cột của {string.Join(", ", blockers)} – không thể DROP/CREATE tự động, cần sửa thủ công.");
                else if (users.Count > 0) W("info", obj, $"Đổi type: tự drop & tạo lại {users.Count} module phụ thuộc ({string.Join(", ", users.Take(5))}).");
            }
            if (i.Type == "User" && i.Status == DiffStatus.OnlyInSource && r.Source.Principals.TryGetValue(i.Name, out var pu) && !string.IsNullOrEmpty(pu.Login) && pu.Type != "USER_WITHOUT_LOGIN")
                checks.Add((obj, "medium", $"SELECT CASE WHEN SUSER_ID(N'{pu.Login.Replace("'", "''")}') IS NULL THEN 1 ELSE 0 END",
                    n => $"Login {pu.Login} không tồn tại trên server Target – user {pu.Name} sẽ bị bỏ qua (cần tạo login trước)."));
            if (i.Type == "Permission" && i.Status == DiffStatus.OnlyInTarget) W("info", obj, "Sẽ REVOKE quyền này ở Target.");
            foreach (var w in i.Warnings.Where(w => !w.StartsWith("DROP cột") && !w.StartsWith("Bảng ở Target") && !w.StartsWith("Bảng sẽ được rebuild")))
                W("medium", obj, w);
        }

        foreach (var n in r.Notices.Where(n => n.Side != "Target" && items.Any(i => i.Type != "Schema" && (CI.Equals(Keys.Of(i.Schema, i.Name), n.Object) || n.Object.StartsWith(Keys.Of(i.Schema, i.Name) + ".", StringComparison.OrdinalIgnoreCase)))))
            W("medium", n.Object, n.Message);

        int skippedRenamed = checks.RemoveAll(c => renamedTables.Contains(c.Obj));
        if (skippedRenamed > 0) W("info", "", $"Bỏ qua {skippedRenamed} kiểm tra dữ liệu trên bảng/cột được đổi tên (tên mới chưa tồn tại ở Target).");
        if (checks.Count > 0 && targetConn != null)
        {
            res.DataChecked = true;
            job.Message = $"Kiểm tra dữ liệu Target ({checks.Count} truy vấn)";
            await using var cn = new SqlConnection(targetConn.Build());
            await cn.OpenAsync(ct);
            int k = 0;
            foreach (var (obj, level, sql, msg) in checks)
            {
                job.Progress = 0.2 + 0.7 * k++ / checks.Count;
                try
                {
                    await using var cmd = new SqlCommand(sql, cn) { CommandTimeout = 120 };
                    var n = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                    if (n > 0) W(level, obj, msg(n));
                }
                catch (Exception ex) { W("info", obj, $"Không kiểm tra được dữ liệu: {ex.Message}"); }
            }
        }
        else if (checks.Count > 0)
            W("info", "", $"Target không phải database live – bỏ qua {checks.Count} kiểm tra dữ liệu.");

        int Rank(string l) => l == "high" ? 0 : l == "medium" ? 1 : 2;
        res.Warnings = res.Warnings.OrderBy(w => Rank(w.Level)).ThenBy(w => w.Object, CI).ToList();
        return res;
    }

    static int NewBytes(ColumnDef s, ColumnDef t)
    {
        // so sánh theo số ký tự khi khác unicode/non-unicode
        bool su = s.TypeName is "nvarchar" or "nchar", tu = t.TypeName is "nvarchar" or "nchar";
        int sChars = su ? s.MaxLength / 2 : s.MaxLength;
        return tu ? sChars * 2 : sChars;
    }

    static bool ColumnsExist(string expr, TableDef t)
    {
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(expr ?? "", @"\[([^\]]+)\]"))
            if (t.Col(m.Groups[1].Value) == null) return false;
        return true;
    }
}
