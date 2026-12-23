using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace SqlSync.Core;

/// <summary>Thực thi script T-SQL (tách batch theo GO) trên 1 kết nối, có thể bọc trong transaction.</summary>
public static class ScriptExecutor
{
    static readonly Regex GoRx = new(@"^\s*GO\s*(--.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Chạy các batch (tách theo GO) trên kết nối / transaction có sẵn.</summary>
    public static async Task<long> ExecuteBatchesAsync(SqlConnection cn, SqlTransaction tx, TextReader rd, Job job, CancellationToken ct, long totalChars = 0)
    {
        var batch = new StringBuilder();
        long read = 0, batches = 0, rows = 0; int lineNo = 0, batchStart = 1;
        string line;
        async Task Run()
        {
            var sql = batch.ToString();
            batch.Clear();
            if (string.IsNullOrWhiteSpace(sql)) return;
            batches++;
            await using var cmd = new SqlCommand(sql, cn, tx) { CommandTimeout = 0 };
            try
            {
                var n = await cmd.ExecuteNonQueryAsync(ct);
                if (n > 0) rows += n;
            }
            catch (SqlException ex)
            {
                var head = sql.Length > 400 ? sql[..400] + " …" : sql;
                throw new Exception($"Lỗi tại batch #{batches} (dòng {batchStart}): {ex.Message}\n---\n{head.Trim()}", ex);
            }
        }
        while ((line = await rd.ReadLineAsync(ct)) != null)
        {
            lineNo++; read += line.Length + 1;
            if (GoRx.IsMatch(line))
            {
                await Run();
                batchStart = lineNo + 1;
                if (totalChars > 0 && batches % 20 == 0)
                {
                    job.Progress = Math.Min(0.99, (double)read / totalChars);
                    job.Message = $"Đã chạy {batches:N0} batch";
                }
                continue;
            }
            batch.Append(line).Append('\n');
        }
        await Run();
        return rows;
    }

    public static async Task<long> ExecuteFileAsync(ConnInfo ci, string path, bool useTransaction, Job job, CancellationToken ct)
    {
        var size = new FileInfo(path).Length;
        using var rd = new StreamReader(path, Encoding.UTF8);
        return await ExecuteAsync(ci, rd, size, useTransaction, job, ct);
    }

    public static async Task<long> ExecuteAsync(ConnInfo ci, TextReader rd, long totalChars, bool useTransaction, Job job, CancellationToken ct)
    {
        await using var cn = new SqlConnection(ci.Build());
        cn.InfoMessage += (_, e) => { foreach (SqlError er in e.Errors) job.Log("  MSG: " + er.Message); };
        await cn.OpenAsync(ct);
        job.Log($"Kết nối Target {cn.DataSource}/{cn.Database} – bắt đầu thực thi{(useTransaction ? " (transaction)" : "")}");
        SqlTransaction tx = useTransaction ? (SqlTransaction)await cn.BeginTransactionAsync(ct) : null;

        try
        {
            var rows = await ExecuteBatchesAsync(cn, tx, rd, job, ct, totalChars);
            if (tx != null) await tx.CommitAsync(ct);
            job.Log($"Hoàn tất{(tx != null ? " – đã COMMIT" : "")}");
            return rows;
        }
        catch
        {
            if (tx != null)
            {
                try { await tx.RollbackAsync(CancellationToken.None); job.Log("Đã ROLLBACK toàn bộ thay đổi."); }
                catch (Exception rex) { job.Log("Rollback lỗi: " + rex.Message); }
            }
            throw;
        }
    }
}
