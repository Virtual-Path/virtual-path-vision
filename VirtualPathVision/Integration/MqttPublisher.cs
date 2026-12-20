using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.Integration;

/// <summary>
/// Dependency-free MQTT 3.1.1 publisher (QoS 0, one connection per event).
/// Two payload modes are supported:
/// <list type="bullet">
/// <item><c>json</c> — the full <see cref="InspectionResultEvent"/> JSON on
///   <c>{TopicPrefix}/{DeviceId}/result</c>.</item>
/// <item><c>sparkplug_b</c> — Sparkplug B protobuf DDATA payload on
///   <c>spBv1.0/{GroupId}/DDATA/{EdgeNodeId}/{DeviceId}</c>.</item>
/// </list>
/// Credentials are sent only in the MQTT CONNECT packet and never logged.
/// </summary>
public sealed class MqttPublisher : IDisposable
{
    private readonly MqttConfig _config;
    private int _sequence;
    private int _disposed;

    public MqttPublisher(MqttConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (string.IsNullOrWhiteSpace(config.Host))
            throw new ArgumentException("MQTT host is required", nameof(config));
        if (config.Port < 1 || config.Port > 65535)
            throw new ArgumentException("MQTT port must be 1..65535", nameof(config));
    }

    public string? LastError { get; private set; }

    public string Protocol =>
        string.Equals(_config.Protocol?.Trim(), "sparkplug_b", StringComparison.OrdinalIgnoreCase)
            ? "sparkplug_b"
            : "json";

    public string TopicFor(InspectionResultEvent result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        if (Protocol == "sparkplug_b")
        {
            static string Clean(string? value, string fallback)
            {
                string s = (value ?? "").Trim().Replace('/', '_').Replace(' ', '_');
                return s.Length == 0 ? fallback : s;
            }
            return "spBv1.0/" + Clean(_config.GroupId, "VirtualPath") + "/DDATA/" +
                   Clean(_config.EdgeNodeId, "Vision") + "/" + Clean(_config.DeviceId, "Line1");
        }

        string prefix = (_config.TopicPrefix ?? "").Trim().Trim('/');
        if (prefix.Length == 0) prefix = "factory/vision";
        string device = (result.DeviceId ?? _config.ClientId ?? "device").Trim().Replace('/', '_').Replace(' ', '_');
        if (device.Length == 0) device = "device";
        return $"{prefix}/{device}/result";
    }

    public async Task<bool> PublishAsync(InspectionResultEvent result, CancellationToken ct = default)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        byte[] payload;
        string topic = TopicFor(result);
        if (Protocol == "sparkplug_b")
        {
            uint seq = unchecked((uint)Interlocked.Increment(ref _sequence));
            payload = EncodeSparkplugPayload(result, seq);
        }
        else
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(result, IntegrationJson.Options);
        }

        try
        {
            LastError = null;
            await PublishOnceAsync(topic, payload, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Never include credentials; exceptions here only describe network/protocol state.
            LastError = ex.Message;
            return false;
        }
    }

    private async Task PublishOnceAsync(string topic, byte[] payload, CancellationToken ct)
    {
        int timeoutMs = Math.Clamp(_config.TimeoutMilliseconds, 100, 60000);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        CancellationToken token = timeoutCts.Token;

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(_config.Host.Trim(), _config.Port, token).ConfigureAwait(false);
        tcp.NoDelay = true;

        Stream stream = tcp.GetStream();
        SslStream? ssl = null;
        try
        {
            if (_config.UseTls)
            {
                ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = _config.Host.Trim()
                }, token).ConfigureAwait(false);
                stream = ssl;
            }

            byte[] connect = BuildConnectPacket(_config);
            await stream.WriteAsync(connect, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);

            byte[] connack = new byte[4];
            await ReadExactAsync(stream, connack, token).ConfigureAwait(false);
            if (connack[0] != 0x20 || connack[1] != 0x02)
                throw new IOException("MQTT broker did not return CONNACK");
            if (connack[3] != 0x00)
                throw new IOException($"MQTT broker rejected connection (return code {connack[3]})");

            byte[] publish = BuildPublishPacket(topic, payload);
            await stream.WriteAsync(publish, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);

            byte[] disconnect = { 0xE0, 0x00 };
            try { await stream.WriteAsync(disconnect, token).ConfigureAwait(false); } catch { }
        }
        finally
        {
            if (ssl != null)
            {
                try { await ssl.DisposeAsync().ConfigureAwait(false); } catch { }
            }
        }
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("MQTT connection closed");
            offset += read;
        }
    }

    /// <summary>Builds an MQTT 3.1.1 CONNECT packet (clean session, optional user/password).</summary>
    public static byte[] BuildConnectPacket(MqttConfig config)
    {
        string clientId = string.IsNullOrWhiteSpace(config.ClientId) ? "virtual-path-vision" : config.ClientId.Trim();
        string username = config.Username ?? "";
        string password = config.Password ?? "";
        bool hasUser = username.Length > 0;
        bool hasPassword = hasUser && password.Length > 0;

        using var body = new MemoryStream();
        WriteUtf8(body, "MQTT");
        body.WriteByte(0x04); // protocol level 3.1.1
        byte flags = 0x02;    // clean session
        if (hasUser) flags |= 0x80;
        if (hasPassword) flags |= 0x40;
        body.WriteByte(flags);
        body.WriteByte(0x00);
        body.WriteByte(0x3C); // keep alive 60s
        WriteUtf8(body, clientId);
        if (hasUser) WriteUtf8(body, username);
        if (hasPassword) WriteUtf8(body, password);

        return BuildPacket(0x10, body.ToArray());
    }

    /// <summary>Builds an MQTT 3.1.1 PUBLISH packet (QoS 0, no retain).</summary>
    public static byte[] BuildPublishPacket(string topic, byte[] payload)
    {
        if (string.IsNullOrWhiteSpace(topic)) throw new ArgumentException("topic required", nameof(topic));
        if (topic.IndexOf('\u0000') >= 0) throw new ArgumentException("topic contains NUL", nameof(topic));
        using var body = new MemoryStream();
        WriteUtf8(body, topic);
        body.Write(payload ?? Array.Empty<byte>(), 0, payload?.Length ?? 0);
        return BuildPacket(0x30, body.ToArray());
    }

    private static byte[] BuildPacket(byte fixedHeader, byte[] body)
    {
        using var packet = new MemoryStream();
        packet.WriteByte(fixedHeader);
        WriteVarint(packet, (uint)body.Length);
        packet.Write(body, 0, body.Length);
        return packet.ToArray();
    }

    private static void WriteUtf8(Stream stream, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        stream.WriteByte((byte)(bytes.Length >> 8));
        stream.WriteByte((byte)bytes.Length);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static void WriteVarint(Stream stream, uint value)
    {
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0) b |= 0x80;
            stream.WriteByte(b);
        } while (value != 0);
    }

    // ---- Sparkplug B protobuf encoding ---------------------------------

    private enum SparkplugDataType : uint
    {
        Int64 = 4,
        UInt32 = 7,
        Double = 10,
        Boolean = 11,
        String = 12
    }

    /// <summary>
    /// Encodes a Sparkplug B Payload: timestamp(1), metrics(2), seq(3).
    /// Metric fields: name(1), timestamp(3), datatype(4), value(10..15).
    /// </summary>
    public static byte[] EncodeSparkplugPayload(InspectionResultEvent result, uint seq)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        long ts = result.TimestampUtc.ToUnixTimeMilliseconds();

        using var payload = new MemoryStream();
        WriteTag(payload, 1, 0);
        WriteVarint64(payload, unchecked((ulong)ts));

        WriteMetric(payload, "eventId", ts, SparkplugDataType.String, result.EventId);
        WriteMetric(payload, "deviceId", ts, SparkplugDataType.String, result.DeviceId);
        WriteMetric(payload, "source", ts, SparkplugDataType.String, result.Source);
        WriteMetric(payload, "sn", ts, SparkplugDataType.String, result.Sn);
        WriteMetric(payload, "passed", ts, SparkplugDataType.Boolean, result.Passed);
        WriteMetric(payload, "verdict", ts, SparkplugDataType.String, result.Verdict);
        WriteMetric(payload, "stableFrames", ts, SparkplugDataType.UInt32, (uint)Math.Max(0, result.StableFrames));
        WriteMetric(payload, "confidence", ts, SparkplugDataType.Double, result.Confidence);
        if (result.DefectType != null)
            WriteMetric(payload, "defectType", ts, SparkplugDataType.String, result.DefectType);
        if (result.DefectDesc != null)
            WriteMetric(payload, "defectDesc", ts, SparkplugDataType.String, result.DefectDesc);
        WriteMetric(payload, "passedCount", ts, SparkplugDataType.UInt32, (uint)Math.Max(0, result.PassedCount));
        WriteMetric(payload, "failedCount", ts, SparkplugDataType.UInt32, (uint)Math.Max(0, result.FailedCount));
        WriteMetric(payload, "yieldRate", ts, SparkplugDataType.Double, result.YieldRate);
        if (result.WorkOrderId.HasValue)
            WriteMetric(payload, "workOrderId", ts, SparkplugDataType.Int64, result.WorkOrderId.Value);

        WriteTag(payload, 3, 0);
        WriteVarint(payload, seq);
        return payload.ToArray();
    }

    private static void WriteMetric(Stream payload, string name, long ts, SparkplugDataType type, bool value)
    {
        using var metric = new MemoryStream();
        WriteMetricHeader(metric, name, ts, type);
        WriteTag(metric, 14, 0);
        WriteVarint(metric, value ? 1u : 0u);
        WriteEmbedded(payload, 2, metric);
    }

    private static void WriteMetric(Stream payload, string name, long ts, SparkplugDataType type, string value)
    {
        using var metric = new MemoryStream();
        WriteMetricHeader(metric, name, ts, type);
        WriteTag(metric, 15, 2);
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? "");
        WriteVarint(metric, (uint)bytes.Length);
        metric.Write(bytes, 0, bytes.Length);
        WriteEmbedded(payload, 2, metric);
    }

    private static void WriteMetric(Stream payload, string name, long ts, SparkplugDataType type, uint value)
    {
        using var metric = new MemoryStream();
        WriteMetricHeader(metric, name, ts, type);
        WriteTag(metric, 10, 0);
        WriteVarint(metric, value);
        WriteEmbedded(payload, 2, metric);
    }

    private static void WriteMetric(Stream payload, string name, long ts, SparkplugDataType type, long value)
    {
        using var metric = new MemoryStream();
        WriteMetricHeader(metric, name, ts, type);
        WriteTag(metric, 11, 0);
        WriteVarint64(metric, unchecked((ulong)value));
        WriteEmbedded(payload, 2, metric);
    }

    private static void WriteMetric(Stream payload, string name, long ts, SparkplugDataType type, double value)
    {
        using var metric = new MemoryStream();
        WriteMetricHeader(metric, name, ts, type);
        WriteTag(metric, 13, 1);
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(buf, value);
        metric.Write(buf);
        WriteEmbedded(payload, 2, metric);
    }

    private static void WriteMetricHeader(Stream metric, string name, long ts, SparkplugDataType type)
    {
        WriteTag(metric, 1, 2);
        byte[] nameBytes = Encoding.UTF8.GetBytes(name);
        WriteVarint(metric, (uint)nameBytes.Length);
        metric.Write(nameBytes, 0, nameBytes.Length);
        WriteTag(metric, 3, 0);
        WriteVarint64(metric, unchecked((ulong)ts));
        WriteTag(metric, 4, 0);
        WriteVarint(metric, (uint)type);
    }

    private static void WriteEmbedded(Stream parent, int fieldNumber, MemoryStream child)
    {
        WriteTag(parent, fieldNumber, 2);
        WriteVarint(parent, (uint)child.Length);
        child.Position = 0;
        child.CopyTo(parent);
    }

    private static void WriteTag(Stream stream, int fieldNumber, int wireType)
    {
        WriteVarint(stream, (uint)((fieldNumber << 3) | wireType));
    }

    private static void WriteVarint64(Stream stream, ulong value)
    {
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0) b |= 0x80;
            stream.WriteByte(b);
        } while (value != 0);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }
}
