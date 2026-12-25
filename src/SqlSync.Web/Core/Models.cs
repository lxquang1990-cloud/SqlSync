using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;

namespace SqlSync.Core;

/// <summary>Thông tin kết nối tới 1 database SQL Server.</summary>
public class ConnInfo
{
    public string ConnectionString { get; set; }   // nếu nhập trực tiếp thì ưu tiên dùng
    public string Server { get; set; }
    public string Database { get; set; }
    public string Auth { get; set; } = "sql";      // sql | windows | entra
    public string User { get; set; }
    public string Password { get; set; }
    public bool Encrypt { get; set; } = true;
    public bool TrustServerCertificate { get; set; } = true;
    public int Timeout { get; set; } = 30;
    /// <summary>Ghi nhớ mật khẩu khi lưu project (mã hóa).</summary>
    public bool Remember { get; set; }

    public string Build(string databaseOverride = null)
    {
        SqlConnectionStringBuilder b;
        if (!string.IsNullOrWhiteSpace(ConnectionString))
        {
            b = new SqlConnectionStringBuilder(ConnectionString);
        }
        else
        {
            b = new SqlConnectionStringBuilder
            {
                DataSource = Server,
                Encrypt = Encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
                TrustServerCertificate = TrustServerCertificate,
                ConnectTimeout = Timeout <= 0 ? 30 : Timeout,
            };
            if (!string.IsNullOrWhiteSpace(Database)) b.InitialCatalog = Database;
            switch ((Auth ?? "sql").ToLowerInvariant())
            {
                case "windows": b.IntegratedSecurity = true; break;
                case "entra":
                    b.Authentication = SqlAuthenticationMethod.ActiveDirectoryInteractive;
                    if (!string.IsNullOrWhiteSpace(User)) b.UserID = User;
                    break;
                default: b.UserID = User; b.Password = Password; break;
            }
        }
        if (databaseOverride != null) b.InitialCatalog = databaseOverride;
        b.ApplicationName = "SqlSync";
        b.MultipleActiveResultSets = false;
        return b.ConnectionString;
    }

    public string Display()
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString))
        {
            var b = new SqlConnectionStringBuilder(ConnectionString);
            return $"{b.DataSource}/{b.InitialCatalog}";
        }
        return $"{Server}/{Database}";
    }
}

public class DepRef
{
    public string From { get; set; }
    public string To { get; set; }
    public DepRef() { }
    public DepRef(string from, string to) { From = from; To = to; }
}

public class DbModel
{
    /// <summary>Loại nguồn: db | snapshot | scripts</summary>
    public string SourceKind { get; set; } = "db";
    public string SourcePath { get; set; }
    public DateTime CapturedAt { get; set; } = DateTime.Now;
    public string ServerName { get; set; }
    public string Database { get; set; }
    public string Collation { get; set; }
    public string ProductVersion { get; set; }
    public string Edition { get; set; }
    public List<string> Schemas { get; set; } = new();
    public Dictionary<string, TableDef> Tables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ModuleDef> Modules { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SequenceDef> Sequences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SynonymDef> Synonyms { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Phụ thuộc giữa các object (key "schema.name").</summary>
    public List<DepRef> Dependencies { get; set; } = new();
    /// <summary>Scripts folder: object key -> file tương đối chứa object.</summary>
    public Dictionary<string, string> ObjectFiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, UserTypeDef> UserTypes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ExtProp> ExtProps { get; set; } = new();
    public List<PermDef> Permissions { get; set; } = new();
    public Dictionary<string, PrincipalDef> Principals { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Những thứ SqlSync thấy nhưng không so sánh / không sinh script được – phải báo cho người dùng.</summary>
    public List<Notice> Notices { get; set; } = new();

    [JsonIgnore] public Version ParsedVersion => Version.TryParse(ProductVersion, out var v) ? v : new Version(10, 0);
    [JsonIgnore] public bool SupportsCreateOrAlter => ParsedVersion >= new Version(13, 0, 4001);
    [JsonIgnore] public bool IsLiveDb => SourceKind == "db";
    [JsonIgnore] public string Label => SourceKind switch
    {
        "snapshot" => $"Snapshot {Database} ({CapturedAt:yyyy-MM-dd HH:mm})",
        "scripts" => $"Scripts folder {SourcePath}",
        _ => $"{ServerName} / {Database}"
    };

    /// <summary>Khôi phục comparer không phân biệt hoa thường sau khi deserialize.</summary>
    public DbModel Normalize()
    {
        Tables = new(Tables ?? new(), StringComparer.OrdinalIgnoreCase);
        Modules = new(Modules ?? new(), StringComparer.OrdinalIgnoreCase);
        Sequences = new(Sequences ?? new(), StringComparer.OrdinalIgnoreCase);
        Synonyms = new(Synonyms ?? new(), StringComparer.OrdinalIgnoreCase);
        ObjectFiles = new(ObjectFiles ?? new(), StringComparer.OrdinalIgnoreCase);
        UserTypes = new(UserTypes ?? new(), StringComparer.OrdinalIgnoreCase);
        Principals = new(Principals ?? new(), StringComparer.OrdinalIgnoreCase);
        ExtProps ??= new(); Permissions ??= new(); Notices ??= new();
        Schemas ??= new(); Dependencies ??= new();
        return this;
    }
}

public class Notice
{
    public string Object { get; set; }
    public string Message { get; set; }
    /// <summary>Source | Target | Both (điền khi so sánh).</summary>
    public string Side { get; set; }
}

public static class Keys
{
    public static string Of(string schema, string name) => schema + "." + name;
}

public class TableDef
{
    public int ObjectId { get; set; }
    public string Schema { get; set; }
    public string Name { get; set; }
    public long RowCount { get; set; }
    [JsonIgnore] public string Key => Keys.Of(Schema, Name);
    [JsonIgnore] public string FullName => Ddl.Q(Schema) + "." + Ddl.Q(Name);
    public List<ColumnDef> Columns { get; set; } = new();
    public List<IndexDef> Indexes { get; set; } = new();
    public List<CheckDef> Checks { get; set; } = new();
    public List<DefaultDef> Defaults { get; set; } = new();
    public List<ForeignKeyDef> ForeignKeys { get; set; } = new();
    /// <summary>Nén dữ liệu của heap (bảng có clustered index: xem IndexDef.Compression). null = NONE.</summary>
    public string Compression { get; set; }
    // --- temporal (system-versioned)
    public bool IsTemporal { get; set; }
    public string HistorySchema { get; set; }
    public string HistoryTable { get; set; }
    public string PeriodStart { get; set; }
    public string PeriodEnd { get; set; }
    /// <summary>vd "6 MONTHS"; null = vô hạn.</summary>
    public string Retention { get; set; }
    [JsonIgnore] public string HistoryFullName => HistoryTable == null ? null : Ddl.Q(HistorySchema) + "." + Ddl.Q(HistoryTable);
    /// <summary>Có security policy (row-level security) lọc dòng khi đọc.</summary>
    [JsonIgnore] public bool HasRowSecurity { get; set; }

    [JsonIgnore] public IndexDef PrimaryKey => Indexes.FirstOrDefault(i => i.IsPrimaryKey);
    public ColumnDef Col(string name) => Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    public DefaultDef DefaultFor(string col) => Defaults.FirstOrDefault(d => string.Equals(d.Column, col, StringComparison.OrdinalIgnoreCase));
}

public class ColumnDef
{
    public int Ordinal { get; set; }
    public string Name { get; set; }
    public string TypeName { get; set; }
    public int MaxLength { get; set; }
    public int Precision { get; set; }
    public int Scale { get; set; }
    public bool Nullable { get; set; }
    public bool IsIdentity { get; set; }
    public decimal Seed { get; set; }
    public decimal Increment { get; set; }
    public string Collation { get; set; }
    public bool IsComputed { get; set; }
    public string ComputedDef { get; set; }
    public bool Persisted { get; set; }
    public bool IsRowGuid { get; set; }
    public bool IsSparse { get; set; }
    /// <summary>Alias type do người dùng định nghĩa ("schema.name"), null nếu kiểu hệ thống.</summary>
    public string UserType { get; set; }
    /// <summary>1 = ROW START, 2 = ROW END của temporal table (SQL Server tự sinh).</summary>
    public int GeneratedAlways { get; set; }
    public bool IsHidden { get; set; }
    public string MaskFunction { get; set; }
    public bool IsEncrypted { get; set; }
    /// <summary>Cột bị mask và tài khoản đang dùng không có quyền UNMASK -> giá trị đọc được là giá trị giả.</summary>
    [JsonIgnore] public bool MaskBlocked { get; set; }

    [JsonIgnore] public bool IsRowVersion => TypeName is "timestamp" or "rowversion";
    [JsonIgnore] public bool IsString => TypeName is "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext";
    [JsonIgnore] public bool IsClrType => TypeName is "geography" or "geometry" or "hierarchyid";
    [JsonIgnore] public bool IsLob => TypeName is "text" or "ntext" or "image" or "xml" || MaxLength == -1;
}

public class IndexDef
{
    public string Name { get; set; }
    public bool IsSystemNamed { get; set; }
    public bool IsPrimaryKey { get; set; }
    public bool IsUniqueConstraint { get; set; }
    public bool IsUnique { get; set; }
    public string TypeDesc { get; set; } // CLUSTERED, NONCLUSTERED, CLUSTERED COLUMNSTORE, NONCLUSTERED COLUMNSTORE
    public string Filter { get; set; }
    public bool IgnoreDupKey { get; set; }
    public List<IndexCol> KeyColumns { get; set; } = new();
    public List<string> Included { get; set; } = new();
    public bool IsDisabled { get; set; }
    public int FillFactor { get; set; }
    /// <summary>null = NONE (hoặc COLUMNSTORE với columnstore).</summary>
    public string Compression { get; set; }
    /// <summary>XML index phụ: tên primary XML index và loại PATH | VALUE | PROPERTY.</summary>
    public string XmlPrimary { get; set; }
    public string XmlKind { get; set; }
    [JsonIgnore] public bool IsXml => TypeDesc == "XML";
    [JsonIgnore] public bool IsConstraint => IsPrimaryKey || IsUniqueConstraint;
    [JsonIgnore] public bool IsColumnstore => TypeDesc?.Contains("COLUMNSTORE") == true;

    [JsonIgnore] public IEnumerable<string> AllColumns => KeyColumns.Select(k => k.Name).Concat(Included);
}

public class IndexCol
{
    public string Name { get; set; }
    public bool Descending { get; set; }
}

public class CheckDef
{
    public string Name { get; set; }
    public bool IsSystemNamed { get; set; }
    public string Definition { get; set; }
    public bool IsDisabled { get; set; }
    public bool IsNotTrusted { get; set; }
}

public class DefaultDef
{
    public string Name { get; set; }
    public bool IsSystemNamed { get; set; }
    public string Column { get; set; }
    public string Definition { get; set; }
}

public class ForeignKeyDef
{
    public string Name { get; set; }
    public bool IsSystemNamed { get; set; }
    public string Schema { get; set; }
    public string Table { get; set; }
    public string RefSchema { get; set; }
    public string RefTable { get; set; }
    public List<string> Columns { get; set; } = new();
    public List<string> RefColumns { get; set; } = new();
    public string OnDelete { get; set; }
    public string OnUpdate { get; set; }
    public bool IsDisabled { get; set; }
    public bool NotForReplication { get; set; }
    /// <summary>Đang bật nhưng chưa được kiểm tra (WITH NOCHECK): có thể có dòng mồ côi.</summary>
    public bool IsNotTrusted { get; set; }
    [JsonIgnore] public string TableKey => Keys.Of(Schema, Table);
    [JsonIgnore] public string RefKey => Keys.Of(RefSchema, RefTable);
}

public class ModuleDef
{
    public string Schema { get; set; }
    public string Name { get; set; }
    public string Type { get; set; }      // V, P, FN, IF, TF, TR, DT (DDL trigger, schema = DATABASE)
    public string TypeDesc { get; set; }
    public string Definition { get; set; }
    public bool AnsiNulls { get; set; }
    public bool QuotedIdentifier { get; set; }
    public bool IsSchemaBound { get; set; }
    public string ParentSchema { get; set; }
    public string ParentName { get; set; }
    public bool IsDisabled { get; set; }
    /// <summary>Index trên view (indexed view).</summary>
    public List<IndexDef> Indexes { get; set; } = new();
    [JsonIgnore] public string Key => Keys.Of(Schema, Name);
    [JsonIgnore] public string ParentKey => ParentName == null ? null : Keys.Of(ParentSchema, ParentName);
    [JsonIgnore] public string FullName => Type == "DT" ? Ddl.Q(Name) : Ddl.Q(Schema) + "." + Ddl.Q(Name);
    /// <summary>Tên cũ còn nằm trong định nghĩa vì object từng được sp_rename / ALTER SCHEMA (đã sửa trong Definition).</summary>
    public string DefinitionName { get; set; }
    [JsonIgnore] public string Kind => Type switch
    {
        "DT" => "DdlTrigger",
        "V" => "View",
        "P" => "Procedure",
        "FN" or "IF" or "TF" => "Function",
        "TR" => "Trigger",
        _ => Type
    };
}

public class SequenceDef
{
    public string Schema { get; set; }
    public string Name { get; set; }
    public string TypeName { get; set; }
    public int Precision { get; set; }
    public int Scale { get; set; }
    public decimal Start { get; set; }
    public decimal Increment { get; set; }
    public decimal Min { get; set; }
    public decimal Max { get; set; }
    public bool Cycle { get; set; }
    public bool Cached { get; set; }
    public int? CacheSize { get; set; }
    [JsonIgnore] public string FullName => Ddl.Q(Schema) + "." + Ddl.Q(Name);
}

public class SynonymDef
{
    public string Schema { get; set; }
    public string Name { get; set; }
    public string Base { get; set; }
    [JsonIgnore] public string FullName => Ddl.Q(Schema) + "." + Ddl.Q(Name);
}

/// <summary>User-defined type: alias type (CREATE TYPE .. FROM ..) hoặc table type (CREATE TYPE .. AS TABLE).</summary>
public class UserTypeDef
{
    public string Schema { get; set; }
    public string Name { get; set; }
    public bool IsTable { get; set; }
    /// <summary>Alias type: kiểu gốc đã render, vd nvarchar(50).</summary>
    public string BaseType { get; set; }
    public bool Nullable { get; set; } = true;
    /// <summary>Table type: định nghĩa cột / PK / UNIQUE / CHECK / DEFAULT.</summary>
    public TableDef Table { get; set; }
    [JsonIgnore] public string Key => Keys.Of(Schema, Name);
    [JsonIgnore] public string FullName => Ddl.Q(Schema) + "." + Ddl.Q(Name);
}

/// <summary>Extended property (vd MS_Description) gắn với schema / object / cột / index / tham số.</summary>
public class ExtProp
{
    public string Level0 { get; set; }    // SCHEMA hoặc null (database)
    public string Schema { get; set; }
    public string Level1Type { get; set; } // TABLE, VIEW, PROCEDURE, FUNCTION, TYPE, SEQUENCE, SYNONYM
    public string Object { get; set; }
    public string Level2Type { get; set; } // COLUMN, INDEX, CONSTRAINT, PARAMETER, TRIGGER
    public string Minor { get; set; }
    public string Name { get; set; }
    public string Value { get; set; }
    /// <summary>Key object chủ quản ("schema.name" hoặc "§schema").</summary>
    [JsonIgnore] public string OwnerKey => Object == null ? "§" + Schema : Level1Type == "TYPE" ? "type:" + Keys.Of(Schema, Object) : Keys.Of(Schema, Object);
    [JsonIgnore] public string Id => $"{Level0}|{Schema}|{Level1Type}|{Object}|{Level2Type}|{Minor}|{Name}".ToLowerInvariant();
}

/// <summary>Quyền GRANT/DENY trên database, schema hoặc object.</summary>
public class PermDef
{
    public string State { get; set; }      // GRANT | DENY | GRANT_WITH_GRANT_OPTION
    public string Permission { get; set; } // SELECT, EXECUTE, ...
    public string Class { get; set; }      // DATABASE | SCHEMA | OBJECT | TYPE
    public string Schema { get; set; }
    public string Object { get; set; }
    public string Column { get; set; }
    public string Grantee { get; set; }
    [JsonIgnore] public string OwnerKey => Class == "OBJECT" ? Keys.Of(Schema, Object) : Class == "TYPE" ? "type:" + Keys.Of(Schema, Object) : Class == "SCHEMA" ? "§" + Schema : "§§db";
    [JsonIgnore] public string Id => $"{State}|{Permission}|{Class}|{Schema}|{Object}|{Column}|{Grantee}".ToLowerInvariant();
}

/// <summary>Database user / role.</summary>
public class PrincipalDef
{
    public string Name { get; set; }
    public string Type { get; set; }        // SQL_USER | WINDOWS_USER | WINDOWS_GROUP | DATABASE_ROLE | USER_WITHOUT_LOGIN
    public string Login { get; set; }       // login map (nếu có)
    public string DefaultSchema { get; set; }
    public List<string> MemberOf { get; set; } = new();
    [JsonIgnore] public bool IsRole => Type == "DATABASE_ROLE";
}
