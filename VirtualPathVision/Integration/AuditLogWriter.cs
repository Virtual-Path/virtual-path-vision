using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace VirtualPathVision.Integration;

/// <summary>
/// Writes application log entries as JSON Lines (UTC ISO-8601 timestamp, level,
/// message) to a local audit file. Uses a single background writer so UI threads
/// never block on disk I/O.
/// </summary>
public sealed class AuditLogWriter : IDisposable
{
    private readonly Channel<AuditEntry> _channel;
    private readonly Task _worker;
    private readonly string _path;
    private int _disposed;

    public string FilePath => _path;

    public AuditLogWriter(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Audit log path is required", nameof(path));

        _path = Environment.ExpandEnvironmentVariables(path.Trim());
        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        _channel = Channel.CreateUnbounded<AuditEntry>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _worker = Task.Run(WriteLoopAsync);
    }

    public void Write(string level, string message)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _channel.Writer.TryWrite(new AuditEntry(
            DateTimeOffset.UtcNow,
            string.IsNullOrWhiteSpace(level) ? "INFO" : level.Trim(),
            message ?? ""));
    }

    public void Write(LogEntry entry)
    {
        if (entry == null) return;
        Write(entry.Level, entry.Message);
    }

    private async Task WriteLoopAsync()
    {
        await foreach (AuditEntry entry in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                string line = JsonSerializer.Serialize(new
                {
                    timestampUtc = entry.TimestampUtc,
                    level = entry.Level,
                    message = entry.Message
                }, IntegrationJson.Options) + "\n";
                File.AppendAllText(_path, line, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AuditLogWriter] write failed: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _channel.Writer.TryComplete();
        try { _worker.Wait(TimeSpan.FromSeconds(2)); } catch { }
    }

    private sealed record AuditEntry(DateTimeOffset TimestampUtc, string Level, string Message);
}
