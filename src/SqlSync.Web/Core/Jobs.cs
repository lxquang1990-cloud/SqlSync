using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace SqlSync.Core;

/// <summary>Lỗi có mã, để người gọi quyết định (vd: Target đã thay đổi -> so sánh lại hoặc chạy tiếp với force).</summary>
public class JobException : Exception
{
    public string Code { get; }
    public object Info { get; }
    public JobException(string code, string message, object info = null) : base(message) { Code = code; Info = info; }
}

/// <summary>Tác vụ chạy nền (compare, sinh script, thực thi) để UI polling tiến độ.</summary>
public class Job
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Kind { get; init; }
    public string Status { get; set; } = "running"; // running | done | error | cancelled
    public double Progress { get; set; }
    public string Message { get; set; }
    public string Error { get; set; }
    /// <summary>Mã lỗi để UI/CLI xử lý riêng (vd "drift").</summary>
    public string ErrorCode { get; set; }
    public object ErrorData { get; set; }
    public DateTime Started { get; } = DateTime.Now;
    public DateTime? Finished { get; set; }
    [JsonIgnore] public object Result { get; set; }
    [JsonIgnore] public CancellationTokenSource Cts { get; } = new();
    readonly List<string> _log = new();
    int _dropped;

    public void Log(string line)
    {
        lock (_log) { _log.Add($"[{DateTime.Now:HH:mm:ss}] {line}"); if (_log.Count > 5000) { _log.RemoveRange(0, 1000); _dropped += 1000; } }
    }
    public List<string> LogSince(int from)
    {
        lock (_log) return _log.Skip(Math.Max(0, from - _dropped)).ToList();
    }
    public int LogCount { get { lock (_log) return _dropped + _log.Count; } }
}

public class JobManager
{
    readonly ConcurrentDictionary<string, Job> _jobs = new();

    public Job Start(string kind, Func<Job, CancellationToken, Task<object>> work)
    {
        var job = new Job { Kind = kind };
        _jobs[job.Id] = job;
        _ = Task.Run(async () =>
        {
            try
            {
                job.Result = await work(job, job.Cts.Token);
                job.Status = "done"; job.Progress = 1;
            }
            catch (OperationCanceledException) { job.Status = "cancelled"; job.Log("Đã hủy."); }
            catch (JobException ex) { job.ErrorCode = ex.Code; job.ErrorData = ex.Info; job.Error = ex.Message; job.Log("DỪNG: " + ex.Message); job.Status = "error"; }
            catch (Exception ex) { job.Status = "error"; job.Error = ex.Message; job.Log("LỖI: " + ex.Message); }
            finally { job.Finished = DateTime.Now; }
        });
        return job;
    }

    public Job Get(string id) => _jobs.TryGetValue(id, out var j) ? j : null;
}

/// <summary>Kho lưu kết quả compare trong bộ nhớ (ứng dụng chạy local 1 người dùng).</summary>
public class SessionStore
{
    public ConcurrentDictionary<string, SchemaCompareResult> Schema { get; } = new();
    public ConcurrentDictionary<string, DataCompareResult> Data { get; } = new();
    public ConcurrentDictionary<string, (SourceSpec Src, SourceSpec Tgt)> SchemaSpecs { get; } = new();
}
