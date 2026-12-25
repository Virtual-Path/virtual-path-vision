using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.Industrial.Plc;

/// <summary>
/// View-model logic behind the PLC result binding dialog: editable text address fields
/// (PASS / NG / RECHECK bits, optional ready latch, order-id words, SN word range), conversion
/// into an <see cref="InspectionPlcBinding"/>, and publish / read-back operations through
/// <see cref="PlcResultPublisher"/> against any <see cref="IPlcClient"/> (by default a private
/// <see cref="InMemoryPlcClient"/> simulator). No WPF dependency; unit-testable headlessly.
/// </summary>
public sealed class PlcResultBindingController : IDisposable
{
    private readonly IPlcClient _client;
    private readonly bool _ownsClient;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PlcResultPublisher? _publisher;
    private bool _disposed;

    public PlcResultBindingController(IPlcClient? client = null)
    {
        if (client == null)
        {
            _client = new InMemoryPlcClient();
            _ownsClient = true;
        }
        else
        {
            _client = client;
            _ownsClient = false;
        }
    }

    // ───────────────────────────── editable binding grid ─────────────────────────────

    /// <summary>PASS verdict bit (required, bit point like <c>M20.0</c>).</summary>
    public string PassPoint { get; set; } = "M20.0";

    /// <summary>NG verdict bit (required, bit point like <c>M20.1</c>).</summary>
    public string NgPoint { get; set; } = "M20.1";

    /// <summary>RECHECK verdict bit (required, bit point like <c>M20.2</c>).</summary>
    public string RecheckPoint { get; set; } = "M20.2";

    /// <summary>Optional result-ready latch bit (empty disables the latch).</summary>
    public string ReadyPoint { get; set; } = "M20.3";

    /// <summary>Optional word point receiving orderId bits 0..15 (e.g. <c>DB3.DBW0</c>).</summary>
    public string OrderIdLowPoint { get; set; } = "";

    /// <summary>Optional word point receiving orderId bits 16..31 (requires <see cref="OrderIdLowPoint"/>).</summary>
    public string OrderIdHighPoint { get; set; } = "";

    /// <summary>Optional first word of the contiguous ASCII SN range (e.g. <c>DB3.DBW2</c>).</summary>
    public string SnStartPoint { get; set; } = "";

    /// <summary>Number of words in the SN range (1..64).</summary>
    public string SnWordCount { get; set; } = "8";

    public IPlcClient Client => _client;

    /// <summary>True when this controller created its own private in-memory PLC (no shared client was supplied).</summary>
    public bool IsStandalone => _ownsClient;

    public string ClientDescription => _client.Name;

    // ───────────────────────────── address parsing ─────────────────────────────

    /// <summary>
    /// Parses a PLC point address: memory bits as <c>M&lt;byte&gt;.&lt;bit&gt;</c> (for example
    /// <c>M20.0</c>) and data-block words as <c>DB&lt;block&gt;.DBW&lt;index&gt;</c> or
    /// <c>DB&lt;block&gt;.&lt;index&gt;</c> (for example <c>DB3.DBW0</c>).
    /// </summary>
    public static bool TryParsePoint(string? text, out PlcPoint point, out string? error)
    {
        point = default;
        error = null;
        string raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            error = "PLC point address is required.";
            return false;
        }

        string upper = raw.ToUpperInvariant();
        if (upper.StartsWith("M", StringComparison.Ordinal))
        {
            string[] parts = upper[1..].Split('.');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int byteOffset) &&
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int bitOffset) &&
                byteOffset >= 0 && bitOffset >= 0 && bitOffset <= 7)
            {
                point = PlcPoint.Bit(byteOffset, bitOffset);
                return true;
            }
            error = $"Invalid bit point '{raw}' (expected M<byte>.<bit>, e.g. M20.0).";
            return false;
        }

        if (upper.StartsWith("DB", StringComparison.Ordinal))
        {
            string rest = upper[2..];
            int dot = rest.IndexOf('.');
            if (dot > 0 &&
                int.TryParse(rest[..dot], NumberStyles.None, CultureInfo.InvariantCulture, out int block) && block > 0)
            {
                string indexPart = rest[(dot + 1)..];
                if (indexPart.StartsWith("DBW", StringComparison.Ordinal)) indexPart = indexPart[3..];
                else if (indexPart.StartsWith("DW", StringComparison.Ordinal)) indexPart = indexPart[2..];
                if (int.TryParse(indexPart, NumberStyles.None, CultureInfo.InvariantCulture, out int wordIndex) && wordIndex >= 0)
                {
                    point = PlcPoint.Word(block, wordIndex);
                    return true;
                }
            }
            error = $"Invalid word point '{raw}' (expected DB<block>.DBW<index>, e.g. DB3.DBW0).";
            return false;
        }

        error = $"Invalid PLC point '{raw}' (expected M20.0 for bits or DB3.DBW0 for words).";
        return false;
    }

    /// <summary>
    /// Converts the editable grid fields into a validated <see cref="InspectionPlcBinding"/>.
    /// Returns false with a message when an address is malformed, a required point is missing or
    /// the binding is inconsistent (duplicate bits, overlapping words, …).
    /// </summary>
    public bool TryBuildBinding(out InspectionPlcBinding? binding, out string? error)
    {
        binding = null;
        error = null;

        if (!TryParseBit(PassPoint, "PASS", out PlcPoint pass, out error)) return false;
        if (!TryParseBit(NgPoint, "NG", out PlcPoint ng, out error)) return false;
        if (!TryParseBit(RecheckPoint, "RECHECK", out PlcPoint recheck, out error)) return false;

        PlcPoint? ready = null;
        if (!string.IsNullOrWhiteSpace(ReadyPoint))
        {
            if (!TryParseBit(ReadyPoint, "READY", out PlcPoint readyPoint, out error)) return false;
            ready = readyPoint;
        }

        PlcPoint? orderLow = null;
        if (!string.IsNullOrWhiteSpace(OrderIdLowPoint))
        {
            if (!TryParseWord(OrderIdLowPoint, "ORDER_ID_LOW", out PlcPoint low, out error)) return false;
            orderLow = low;
        }
        PlcPoint? orderHigh = null;
        if (!string.IsNullOrWhiteSpace(OrderIdHighPoint))
        {
            if (!TryParseWord(OrderIdHighPoint, "ORDER_ID_HIGH", out PlcPoint high, out error)) return false;
            orderHigh = high;
        }
        PlcPoint? snStart = null;
        if (!string.IsNullOrWhiteSpace(SnStartPoint))
        {
            if (!TryParseWord(SnStartPoint, "SN_START", out PlcPoint sn, out error)) return false;
            snStart = sn;
        }

        if (!int.TryParse((SnWordCount ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int snWords))
        {
            error = "SN word count must be an integer.";
            return false;
        }

        var candidate = new InspectionPlcBinding
        {
            PassBit = pass,
            NgBit = ng,
            RecheckBit = recheck,
            ResultReadyBit = ready,
            OrderIdLowWord = orderLow,
            OrderIdHighWord = orderHigh,
            SnWordStart = snStart,
            SnWordCount = snWords
        };
        try
        {
            binding = candidate.Validate();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryParseBit(string? text, string field, out PlcPoint point, out string? error)
    {
        if (!TryParsePoint(text, out point, out error))
        {
            error = $"{field}: {error}";
            return false;
        }
        if (point.Kind != PlcPointKind.Bit)
        {
            error = $"{field} must be a memory bit point (M<byte>.<bit>, e.g. M20.0).";
            return false;
        }
        return true;
    }

    private static bool TryParseWord(string? text, string field, out PlcPoint point, out string? error)
    {
        if (!TryParsePoint(text, out point, out error))
        {
            error = $"{field}: {error}";
            return false;
        }
        if (point.Kind != PlcPointKind.Word)
        {
            error = $"{field} must be a data-block word point (DB<block>.DBW<index>, e.g. DB3.DBW0).";
            return false;
        }
        return true;
    }

    // ───────────────────────────── publish / read back ─────────────────────────────

    /// <summary>Applies the binding grid, auto-connects the PLC when needed and publishes a verdict.</summary>
    /// <exception cref="InvalidOperationException">Binding invalid or PLC not reachable.</exception>
    public async Task<PlcPublishedResult> PublishAsync(
        InspectionVerdict verdict,
        long? orderId = null,
        string? sn = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PlcResultPublisher publisher = await EnsurePublisherAsync(cancellationToken).ConfigureAwait(false);
            return await publisher.PublishAsync(verdict, orderId, sn, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Applies the binding grid, auto-connects the PLC when needed and reads the result points back.</summary>
    public async Task<PlcResultReadback> ReadBackAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PlcResultPublisher publisher = await EnsurePublisherAsync(cancellationToken).ConfigureAwait(false);
            return publisher.ReadResult();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<PlcResultPublisher> EnsurePublisherAsync(CancellationToken ct)
    {
        if (!TryBuildBinding(out InspectionPlcBinding? binding, out string? error) || binding == null)
            throw new InvalidOperationException(error ?? "Invalid PLC binding.");

        if (_client.State != DeviceDriverState.Connected)
        {
            bool connected;
            try
            {
                connected = await _client.ConnectAsync(ct).ConfigureAwait(false) && _client.State == DeviceDriverState.Connected;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("PLC connect failed: " + ex.Message, ex);
            }
            if (!connected) throw new InvalidOperationException("PLC is not connected.");
        }

        EnsureSimulatorBlocks(binding);

        // A new binding means a new publisher; the publisher validates the binding again internally.
        _publisher = new PlcResultPublisher(_client, binding);
        return _publisher;
    }

    /// <summary>
    /// The in-memory simulator only knows blocks created up front (DB1 recipe, DB2 alarms). When the
    /// binding targets other word blocks (e.g. DB3 for order id / SN), create them on demand so
    /// optional word bindings work out of the box in the dialog. Real PLC clients are untouched.
    /// </summary>
    private void EnsureSimulatorBlocks(InspectionPlcBinding binding)
    {
        if (_client is not InMemoryPlcClient memory) return;

        var requiredEnd = new Dictionary<int, int>();
        void Add(PlcPoint? point, int count)
        {
            if (point is not PlcPoint word || word.Kind != PlcPointKind.Word) return;
            int end = word.Index + Math.Max(1, count);
            if (!requiredEnd.TryGetValue(word.Area, out int current) || end > current) requiredEnd[word.Area] = end;
        }
        Add(binding.OrderIdLowWord, 1);
        Add(binding.OrderIdHighWord, 1);
        Add(binding.SnWordStart, binding.SnWordCount);

        foreach (KeyValuePair<int, int> entry in requiredEnd)
        {
            bool defined;
            try
            {
                memory.ReadBlock(entry.Key, 0, 1);
                defined = true;
            }
            catch (ArgumentOutOfRangeException)
            {
                defined = false;
            }
            if (!defined)
                memory.SeedBlock(entry.Key, new ushort[Math.Max(64, entry.Value)]);
        }
    }

    // ───────────────────────────── output formatting ─────────────────────────────

    /// <summary>Formats a publish outcome including its read-back for display in the dialog.</summary>
    public static string Describe(PlcPublishedResult result)
    {
        if (result == null) return "";
        var sb = new StringBuilder();
        sb.Append("Published ").Append(result.Verdict.ToWireValue())
          .Append(" at ").Append(result.WrittenAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture))
          .Append(", ").Append(result.WriteOperations.ToString(CultureInfo.InvariantCulture)).Append(" write(s)");
        if (result.OrderId.HasValue) sb.Append(", orderId=").Append(result.OrderId.Value.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(result.Sn)) sb.Append(", SN=").Append(result.Sn);
        sb.AppendLine();
        sb.Append("Read back: ").Append(Describe(result.Readback));
        return sb.ToString();
    }

    /// <summary>Formats a PLC result read-back snapshot.</summary>
    public static string Describe(PlcResultReadback readback)
    {
        if (readback == null) return "";
        var sb = new StringBuilder();
        sb.Append("Verdict=").Append(readback.Verdict?.ToWireValue() ?? "none")
          .Append(" (PASS=").Append(On(readback.PassBit))
          .Append(" NG=").Append(On(readback.NgBit))
          .Append(" RECHECK=").Append(On(readback.RecheckBit)).Append(')')
          .Append(" Ready=").Append(readback.Ready ? "yes" : "no");
        if (readback.OrderId.HasValue) sb.Append(" OrderId=").Append(readback.OrderId.Value.ToString(CultureInfo.InvariantCulture));
        if (readback.Sn != null) sb.Append(" SN='").Append(readback.Sn).Append('\'');
        if (!readback.HasSingleVerdict) sb.Append(" [warning: verdict bits are not one-hot]");
        return sb.ToString();
    }

    private static string On(bool value) => value ? "1" : "0";

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PlcResultBindingController));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsClient) _client.Dispose();
        _gate.Dispose();
    }
}
