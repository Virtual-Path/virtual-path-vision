using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.Feasibility;

namespace VirtualPathVision.Integration;

/// <summary>
/// Coordinates all outbound/inbound integration surfaces for inspection results:
/// in-memory history + SSE fan-out, loopback REST/OpenAPI server, generic HTTP
/// webhook, MQTT/Sparkplug B publisher and the JSONL audit log.
/// </summary>
public sealed class IntegrationHub : IDisposable
{
    private readonly InspectionResultStore _store = new();
    private readonly LocalApiServer? _api;
    private readonly FeasibilityRunService? _feasibility;
    private readonly WebhookPublisher? _webhook;
    private readonly MqttPublisher? _mqtt;
    private readonly AuditLogWriter? _audit;
    private readonly Action<LogEntry>? _auditHandler;
    private readonly AppLogger? _logger;
    private readonly object _errorGate = new();
    private string? _lastError;
    private int _disposed;

    public IntegrationHub(IntegrationConfig config, AppLogger? logger = null)
    {
        if (config == null) throw new ArgumentNullException(nameof(config));
        _logger = logger;
        DeviceId = string.IsNullOrWhiteSpace(config.DeviceId)
            ? Environment.MachineName
            : config.DeviceId.Trim();

        if (config.Api.Enabled)
        {
            try
            {
                FeasibilityConfig feasibilityConfig = config.Feasibility ?? new FeasibilityConfig();
                var feasibilityOptions = new FeasibilityOptions
                {
                    ArtifactsRoot = feasibilityConfig.ArtifactsRoot ?? string.Empty,
                    DefaultSampleCount = Math.Max(0, feasibilityConfig.DefaultSampleCount)
                };
                _feasibility = new FeasibilityRunService(new FeasibilityValidator(feasibilityOptions));
                _api = new LocalApiServer(_store, config.Api.Port, config.Api.Token, _feasibility);
            }
            catch (Exception ex)
            {
                SetError($"Local API server failed to start on port {config.Api.Port}: {ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(config.Webhook.Url))
        {
            try
            {
                _webhook = new WebhookPublisher(config.Webhook.Url, config.Webhook.Token);
            }
            catch (Exception ex)
            {
                SetError($"Webhook disabled: {ex.Message}");
            }
        }

        if (config.Mqtt.Enabled && !string.IsNullOrWhiteSpace(config.Mqtt.Host))
        {
            try
            {
                _mqtt = new MqttPublisher(config.Mqtt);
            }
            catch (Exception ex)
            {
                SetError($"MQTT publisher disabled: {ex.Message}");
            }
        }

        if (config.Audit.Enabled && !string.IsNullOrWhiteSpace(config.Audit.Path))
        {
            try
            {
                _audit = new AuditLogWriter(config.Audit.Path);
                if (logger != null)
                {
                    _auditHandler = entry => _audit.Write(entry);
                    logger.OnLogAdded += _auditHandler;
                }
            }
            catch (Exception ex)
            {
                SetError($"Audit log disabled: {ex.Message}");
            }
        }
    }

    public InspectionResultStore Store => _store;
    public string DeviceId { get; }
    public int? ApiPort => _api?.Port;
    public string? ApiBaseUrl => _api?.BaseUrl;
    public FeasibilityRunService? Feasibility => _feasibility;
    public bool WebhookEnabled => _webhook != null;
    public bool MqttEnabled => _mqtt != null;
    public bool AuditEnabled => _audit != null;
    public string? AuditPath => _audit?.FilePath;

    public string? LastError
    {
        get { lock (_errorGate) return _lastError; }
    }

    /// <summary>Raised when a delivery or startup failure occurs (never contains secrets).</summary>
    public event Action<string>? OnError;

    /// <summary>Non-blocking publish used on the capture/reporting path.</summary>
    public void Publish(InspectionResultEvent result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        if (Volatile.Read(ref _disposed) != 0) return;
        _ = Task.Run(() => PublishAsync(result));
    }

    /// <summary>Awaitable publish (used by tests and callers that need completion).</summary>
    public async Task PublishAsync(InspectionResultEvent result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        if (Volatile.Read(ref _disposed) != 0) return;

        // Ring buffer + live SSE subscribers are updated synchronously.
        _store.Add(result);

        Task<bool>? webhookTask = null;
        Task<bool>? mqttTask = null;
        if (_webhook != null) webhookTask = _webhook.PublishAsync(result);
        if (_mqtt != null) mqttTask = _mqtt.PublishAsync(result);

        if (webhookTask != null)
        {
            bool ok = await webhookTask.ConfigureAwait(false);
            if (!ok) SetError("Webhook publish failed");
        }

        if (mqttTask != null)
        {
            bool ok = await mqttTask.ConfigureAwait(false);
            if (!ok) SetError($"MQTT publish failed: {_mqtt!.LastError ?? "unknown error"}");
        }
    }

    public void WriteAudit(string level, string message)
    {
        _audit?.Write(level, message);
    }

    private void SetError(string message)
    {
        lock (_errorGate) _lastError = message;
        OnError?.Invoke(message);
        try { _logger?.Warn($"Integration: {message}"); } catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_auditHandler != null && _logger != null)
            _logger.OnLogAdded -= _auditHandler;

        _api?.Dispose();
        _webhook?.Dispose();
        _mqtt?.Dispose();
        _audit?.Dispose();
    }
}
