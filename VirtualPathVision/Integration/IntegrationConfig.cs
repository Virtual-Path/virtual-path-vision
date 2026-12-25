namespace VirtualPathVision.Integration;

/// <summary>
/// Optional machine-to-machine integration endpoints. Configure under
/// <c>Integration</c> in <c>appsettings.json</c>.
/// </summary>
public sealed class IntegrationConfig
{
    /// <summary>Stable device identifier included in every event.</summary>
    public string DeviceId { get; set; } = System.Environment.MachineName;

    public ApiConfig Api { get; set; } = new();
    public WebhookConfig Webhook { get; set; } = new();
    public MqttConfig Mqtt { get; set; } = new();
    public AuditConfig Audit { get; set; } = new();
    public FeasibilityConfig Feasibility { get; set; } = new();
}

/// <summary>Quality feasibility validation exposed by <c>POST /api/v1/feasibility</c>.</summary>
public sealed class FeasibilityConfig
{
    /// <summary>Root folder for per-run evidence and report JSON. Relative paths resolve against the process working directory; empty disables artifact output.</summary>
    public string ArtifactsRoot { get; set; } = System.IO.Path.Combine("artifacts", "feasibility");

    /// <summary>Synthetic sample count used when a request omits <c>sampleCount</c>.</summary>
    public int DefaultSampleCount { get; set; } = 30;
}

/// <summary>Loopback REST/OpenAPI/SSE endpoint for status and recent inspection results.</summary>
public sealed class ApiConfig
{
    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 8099;

    /// <summary>Optional bearer token. Empty means loopback-only with no token.</summary>
    public string Token { get; set; } = "";
}

/// <summary>Generic outbound HTTP webhook (POST JSON per settled piece).</summary>
public sealed class WebhookConfig
{
    public string Url { get; set; } = "";

    /// <summary>Optional bearer token sent as Authorization: Bearer &lt;token&gt;.</summary>
    public string Token { get; set; } = "";
}

/// <summary>
/// Generic MQTT 3.1.1 publisher (QoS 0). Supports plain JSON payloads and
/// Sparkplug B DDATA payloads (protobuf encoded). A connection is opened per
/// event so a broker restart never leaves a stale socket behind.
/// </summary>
public sealed class MqttConfig
{
    public bool Enabled { get; set; } = false;
    public string Host { get; set; } = "";
    public int Port { get; set; } = 1883;
    public bool UseTls { get; set; } = false;
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string ClientId { get; set; } = "virtual-path-vision";
    public string TopicPrefix { get; set; } = "factory/vision";

    /// <summary><c>json</c> (default) or <c>sparkplug_b</c>.</summary>
    public string Protocol { get; set; } = "json";

    /// <summary>Sparkplug B group id.</summary>
    public string GroupId { get; set; } = "VirtualPath";

    /// <summary>Sparkplug B edge node id.</summary>
    public string EdgeNodeId { get; set; } = "Vision";

    /// <summary>Sparkplug B device id (JSON mode uses the event's deviceId).</summary>
    public string DeviceId { get; set; } = "Line1";

    public int TimeoutMilliseconds { get; set; } = 3000;
}

/// <summary>Standardized JSON Lines audit trail of application log entries.</summary>
public sealed class AuditConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>Supports environment variables, e.g. <c>%LOCALAPPDATA%/VirtualPathVision/audit.jsonl</c>.</summary>
    public string Path { get; set; } = "%LOCALAPPDATA%/VirtualPathVision/audit.jsonl";
}
