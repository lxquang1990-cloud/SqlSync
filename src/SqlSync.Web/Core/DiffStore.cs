using System.Text;

namespace SqlSync.Core;

/// <summary>
/// Các dòng khác biệt của một bảng, ghi ra file tạm trong lúc so sánh để lật trang và tìm kiếm không phải đọc lại hai database.
/// File chứa dữ liệu thật nên nằm trong thư mục tạm của tiến trình và bị xóa khi so sánh lại, khi hết phiên và khi tắt ứng dụng.
/// </summary>
internal sealed class DiffStore : IRowSink, IDisposable
{
    const long MaxBytes = 1L << 30;
    const int MaxRows = 2_000_000;
    static readonly string Root = Path.Combine(Path.GetTempPath(), "SqlSync");
    static readonly string Dir = Path.Combine(Root, Environment.ProcessId.ToString());

    readonly string _path;
    readonly Dictionary<string, List<long>> _pos = new() { ["insert"] = new(), ["update"] = new(), ["delete"] = new() };
    FileStream _f; BinaryWriter _w; int _rows;
    /// <summary>Quá lớn để lưu: nơi gọi phải đọc lại từ database.</summary>
    public bool Overflow { get; private set; }

    public DiffStore()
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Dir);
        else Directory.CreateDirectory(Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".diff");
        Open();
    }
    void Open()
    {
        _f = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        _w = new BinaryWriter(_f, Encoding.UTF8);
    }

    void Add(string kind, object[] s, object[] t, int[] d)
    {
        if (Overflow) return;
        if (++_rows > MaxRows || _f.Position > MaxBytes) { Overflow = true; Drop(); return; }
        _pos[kind].Add(_f.Position);
        if (kind != "delete") RowFile.WriteRow(_w, s);
        if (kind != "insert") RowFile.WriteRow(_w, t);
        if (kind == "update") { _w.Write(d.Length); foreach (var i in d) _w.Write(i); }
    }
    public void Reset() { Drop(); Overflow = false; _rows = 0; foreach (var l in _pos.Values) l.Clear(); Open(); }
    public void Insert(object[] s) => Add("insert", s, null, null);
    public void Update(object[] s, object[] t, int[] d) => Add("update", s, t, d);
    public void Delete(object[] t) => Add("delete", null, t, null);
    public void Same() { }
    public void Complete() { _w?.Dispose(); _w = null; _f = null; }

    /// <summary>Phát lại các dòng của một loại. Không tìm kiếm thì nhảy thẳng tới trang cần xem.</summary>
    public void Replay(string kind, IRowSink sink, int skip = 0, int take = int.MaxValue)
    {
        var pos = _pos[kind];
        if (skip >= pos.Count) return;
        using var r = new BinaryReader(new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16), Encoding.UTF8);
        for (int i = skip; i < pos.Count && i - skip < take; i++)
        {
            if (r.BaseStream.Position != pos[i]) r.BaseStream.Position = pos[i];
            var s = kind != "delete" ? RowFile.ReadRow(r) : null;
            var t = kind != "insert" ? RowFile.ReadRow(r) : null;
            if (kind == "insert") sink.Insert(s);
            else if (kind == "delete") sink.Delete(t);
            else { var d = new int[r.ReadInt32()]; for (int k = 0; k < d.Length; k++) d[k] = r.ReadInt32(); sink.Update(s, t, d); }
        }
    }
    public int Count(string kind) => _pos[kind].Count;

    void Drop() { _w?.Dispose(); _w = null; _f = null; try { File.Delete(_path); } catch { } }
    public void Dispose() => Drop();

    /// <summary>Xóa thư mục tạm của tiến trình này (và của các lần chạy trước bị tắt đột ngột).</summary>
    public static void Cleanup(bool all)
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var d in Directory.GetDirectories(Root))
            {
                bool mine = d == Dir, alive = false;
                if (!mine && int.TryParse(Path.GetFileName(d), out var pid))
                    try { using var p = System.Diagnostics.Process.GetProcessById(pid); alive = !p.HasExited; } catch (ArgumentException) { }
                if (mine ? all : !alive) try { Directory.Delete(d, true); } catch { }
            }
        }
        catch { }
    }
}
