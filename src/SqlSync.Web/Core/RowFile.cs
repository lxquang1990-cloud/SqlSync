using System.Text;

namespace SqlSync.Core;

/// <summary>File tạm lưu dòng dữ liệu (nhị phân) để bulk insert mà không giữ toàn bộ trong RAM.</summary>
internal sealed class RowFile : IDisposable
{
    readonly string _path;
    BinaryWriter _w;
    public long Count { get; private set; }

    public RowFile(string path) { _path = path; Open(); }
    void Open() { _w = new BinaryWriter(new BufferedStream(File.Create(_path), 1 << 16), Encoding.UTF8); }
    public void Reset() { _w.Dispose(); Count = 0; Open(); }

    public void Write(object[] row)
    {
        WriteRow(_w, row);
        Count++;
    }

    public static void WriteRow(BinaryWriter w, object[] row)
    {
        w.Write(row.Length);
        foreach (var v in row) WriteVal(w, v);
    }

    static void WriteVal(BinaryWriter _w, object v)
    {
        switch (v)
        {
            case null: _w.Write((byte)0); break;
            case string s: _w.Write((byte)1); _w.Write(s); break;
            case int i: _w.Write((byte)2); _w.Write(i); break;
            case long l: _w.Write((byte)3); _w.Write(l); break;
            case short sh: _w.Write((byte)4); _w.Write(sh); break;
            case byte b: _w.Write((byte)5); _w.Write(b); break;
            case bool bo: _w.Write((byte)6); _w.Write(bo); break;
            case decimal d: _w.Write((byte)7); _w.Write(d); break;
            case double db: _w.Write((byte)8); _w.Write(db); break;
            case float f: _w.Write((byte)9); _w.Write(f); break;
            case DateTime dt: _w.Write((byte)10); _w.Write(dt.Ticks); _w.Write((byte)dt.Kind); break;
            case DateTimeOffset dto: _w.Write((byte)11); _w.Write(dto.Ticks); _w.Write((short)dto.Offset.TotalMinutes); break;
            case TimeSpan ts: _w.Write((byte)12); _w.Write(ts.Ticks); break;
            case Guid g: _w.Write((byte)13); _w.Write(g.ToByteArray()); break;
            case byte[] bytes: _w.Write((byte)14); _w.Write(bytes.Length); _w.Write(bytes); break;
            case System.Data.SqlTypes.SqlDecimal sd: _w.Write((byte)15); _w.Write(sd.Precision); _w.Write(sd.Scale); _w.Write(sd.ToString()); break;
            default: _w.Write((byte)1); _w.Write(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)); break;
        }
    }

    static object ReadBig(BinaryReader r)
    {
        int p = r.ReadByte(), s = r.ReadByte();
        return System.Data.SqlTypes.SqlDecimal.ConvertToPrecScale(System.Data.SqlTypes.SqlDecimal.Parse(r.ReadString()), p, s);
    }

    public void Dispose() { _w?.Dispose(); _w = null; }

    public static object[] ReadRow(BinaryReader r)
    {
        int n = r.ReadInt32();
        var row = new object[n];
        for (int i = 0; i < n; i++)
        {
            byte t = r.ReadByte();
            row[i] = t switch
            {
                0 => null,
                1 => r.ReadString(),
                2 => r.ReadInt32(),
                3 => r.ReadInt64(),
                4 => r.ReadInt16(),
                5 => r.ReadByte(),
                6 => r.ReadBoolean(),
                7 => r.ReadDecimal(),
                8 => r.ReadDouble(),
                9 => r.ReadSingle(),
                10 => new DateTime(r.ReadInt64(), (DateTimeKind)r.ReadByte()),
                11 => new DateTimeOffset(r.ReadInt64(), TimeSpan.FromMinutes(r.ReadInt16())),
                12 => new TimeSpan(r.ReadInt64()),
                13 => new Guid(r.ReadBytes(16)),
                14 => r.ReadBytes(r.ReadInt32()),
                15 => ReadBig(r),
                _ => throw new InvalidDataException("RowFile hỏng")
            };
        }
        return row;
    }

    public static IEnumerable<object[]> Read(string path)
    {
        using var r = new BinaryReader(new BufferedStream(File.OpenRead(path), 1 << 16), Encoding.UTF8);
        while (r.BaseStream.Position < r.BaseStream.Length)
        {
            var row = ReadRow(r);
            yield return row;
        }
    }
}
