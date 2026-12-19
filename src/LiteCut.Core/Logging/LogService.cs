using System.Text;
using System.Text.Json;
using LiteCut.Core.Paths;

namespace LiteCut.Core.Logging;

/// <summary>
/// 每行一条 JSON 的日志（SPEC §5.6）：%LOCALAPPDATA%\LiteCut\logs\app-YYYYMMDD.log；
/// 10 MB 轮转，保留 5 份；目录不可写时回退程序目录 userdata 并标记。
/// </summary>
public sealed class LogService : IDisposable
{
    private readonly object _gate = new();
    private readonly AppPaths _paths;
    private readonly List<(string File, long Length)> _rotations = new();
    private FileStream? _stream;
    private StreamWriter? _writer;
    private bool _disposed;

    public string LogFilePath { get; private set; } = "";
    public bool UsedFallbackDirectory { get; private set; }
    public string DirectoryPath => Path.GetDirectoryName(LogFilePath) ?? "";

    public LogService(AppPaths paths)
    {
        _paths = paths;
        Open();
    }

    private void Open()
    {
        var dir = _paths.LogsDir;
        try
        {
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"app-{DateTime.Now:yyyyMMdd}.log");
            _stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 64 * 1024);
            _writer = new StreamWriter(_stream, new UTF8Encoding(false)) { AutoFlush = true };
            LogFilePath = file;
        }
        catch
        {
            UsedFallbackDirectory = true;
            dir = Path.Combine(_paths.BaseDir, "userdata", "logs");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"app-{DateTime.Now:yyyyMMdd}.log");
            _stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 64 * 1024);
            _writer = new StreamWriter(_stream, new UTF8Encoding(false)) { AutoFlush = true };
            LogFilePath = file;
        }
    }

    public void Startup(string @event, params (string Key, object? Value)[] fields) =>
        Event("info", @event, fields);

    public void Info(string @event, params (string Key, object? Value)[] fields) =>
        Event("info", @event, fields);

    public void Warn(string @event, params (string Key, object? Value)[] fields) =>
        Event("warn", @event, fields);

    public void Error(string @event, params (string Key, object? Value)[] fields) =>
        Event("error", @event, fields);

    public void Fatal(string @event, params (string Key, object? Value)[] fields) =>
        Event("fatal", @event, fields);

    private void Event(string level, string @event, (string Key, object? Value)[] fields)
    {
        if (_disposed) return;
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["ts"] = DateTimeOffset.Now.ToString("O"),
            ["level"] = level,
            ["event"] = @event
        };
        foreach (var (key, value) in fields)
        {
            if (key is "ts" or "level" or "event") continue;
            payload[key] = value switch
            {
                Exception ex => new Dictionary<string, object?>
                {
                    ["type"] = ex.GetType().FullName,
                    ["message"] = ex.Message,
                    ["stack"] = ex.StackTrace,
                    ["inner"] = ex.InnerException?.Message
                },
                _ => value
            };
        }

        string line;
        try { line = JsonSerializer.Serialize(payload); }
        catch (Exception ex) { line = $"{{\"ts\":\"{DateTimeOffset.Now:O}\",\"level\":\"error\",\"event\":\"log-serialize-failed\",\"message\":\"{ex.Message}\"}}"; }

        lock (_gate)
        {
            try
            {
                _writer?.WriteLine(line);
                if (_stream is not null && _stream.Length > 10L * 1024 * 1024) Rotate();
            }
            catch
            {
                // 日志失败不能影响主流程
            }
        }
    }

    private void Rotate()
    {
        try
        {
            _writer?.Flush();
            _writer?.Dispose();
            _stream?.Dispose();
            var basePath = LogFilePath;
            var stamp = Path.GetFileNameWithoutExtension(basePath);
            var dir = Path.GetDirectoryName(basePath)!;
            var ext = Path.GetExtension(basePath);
            // 轮转：.4 → 删除，.1→.2 …，当前 → .1
            for (var i = 4; i >= 1; i--)
            {
                var old = Path.Combine(dir, $"{stamp}.{i}{ext}");
                var next = Path.Combine(dir, $"{stamp}.{i + 1}{ext}");
                if (File.Exists(next)) File.Delete(next);
                if (File.Exists(old)) File.Move(old, next);
            }

            var first = Path.Combine(dir, $"{stamp}.1{ext}");
            if (File.Exists(basePath)) File.Move(basePath, first, overwrite: true);
            Open();
        }
        catch
        {
            // 轮转失败则继续写当前文件
            try
            {
                _stream = new FileStream(LogFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(_stream, new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch { /* ignore */ }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate)
        {
            try { _writer?.Flush(); } catch { }
            try { _writer?.Dispose(); } catch { }
            try { _stream?.Dispose(); } catch { }
        }
    }
}
