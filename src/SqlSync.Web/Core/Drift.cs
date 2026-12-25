using System.Text.Json;

namespace SqlSync.Core;

/// <summary>Kiểm tra cấu trúc Target có bị thay đổi sau lúc so sánh hay không, trước khi triển khai.</summary>
public static class Drift
{
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;

    static Dictionary<string, string> Signatures(DbModel m)
    {
        var d = new Dictionary<string, string>(CI);
        string J(object o) => JsonSerializer.Serialize(o);
        foreach (var t in m.Tables.Values)
        {   // số dòng và object_id không phải là cấu trúc
            var (rows, id) = (t.RowCount, t.ObjectId); t.RowCount = 0; t.ObjectId = 0;
            try { d["Table:" + t.Key] = J(t); } finally { t.RowCount = rows; t.ObjectId = id; }
        }
        foreach (var x in m.Modules.Values) d["Module:" + x.Key] = J(x);
        foreach (var x in m.Sequences) d["Sequence:" + x.Key] = J(x.Value);
        foreach (var x in m.Synonyms) d["Synonym:" + x.Key] = J(x.Value);
        foreach (var x in m.UserTypes) d["UserType:" + x.Key] = J(x.Value);
        return d;
    }

    /// <summary>ids = null: xét mọi object. Ném JobException("drift") nếu object sắp triển khai đã khác lúc so sánh.</summary>
    public static async Task CheckSchemaAsync(SchemaCompareResult r, ICollection<string> ids, ConnInfo target, Job job, CancellationToken ct)
    {
        job.Message = "Kiểm tra Target có thay đổi sau lần so sánh";
        var before = Signatures(r.RealTarget ?? r.Target);
        var now = Signatures(await SchemaReader.ReadAsync(target, ct));
        var changed = before.Keys.Union(now.Keys, CI)
            .Select(k => (k, st: !now.ContainsKey(k) ? "đã bị xóa" : !before.ContainsKey(k) ? "mới xuất hiện" : before[k] != now[k] ? "đã bị sửa" : null))
            .Where(x => x.st != null).ToList();
        if (changed.Count == 0) return;
        HashSet<string> sel = null;
        if (ids != null)
        {
            sel = new HashSet<string>(ids, CI);
            foreach (var x in r.Renames.Where(x => x.Kind == "table" && sel.Contains("Table:" + x.TableKey)).ToList()) sel.Add("Table:" + Keys.Of(x.OldSchema, x.OldName));
        }
        var hit = changed.Where(x => sel == null || sel.Contains(x.k)).ToList();
        foreach (var x in changed.Except(hit)) job.Log($"  Lưu ý: {x.k} {x.st} sau lần so sánh (không nằm trong phần triển khai)");
        if (hit.Count == 0) return;
        throw new JobException("drift", $"{hit.Count} đối tượng ở Target đã thay đổi sau lần so sánh. Chưa chạy gì trên Target. Hãy so sánh lại để xem thay đổi mới.",
            hit.Select(x => new { table = x.k[(x.k.IndexOf(':') + 1)..], before = "", now = x.st }).ToList());
    }
}
