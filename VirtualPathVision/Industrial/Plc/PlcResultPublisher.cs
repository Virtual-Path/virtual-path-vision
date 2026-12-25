using System;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>Snapshot read back from the PLC result points.</summary>
    public sealed record PlcResultReadback(
        InspectionVerdict? Verdict,
        bool PassBit,
        bool NgBit,
        bool RecheckBit,
        bool Ready,
        long? OrderId,
        string? Sn)
    {
        public int ActiveVerdictBits => (PassBit ? 1 : 0) + (NgBit ? 1 : 0) + (RecheckBit ? 1 : 0);

        public bool HasSingleVerdict => ActiveVerdictBits == 1;
    }

    /// <summary>Outcome of publishing one inspection verdict to the PLC (including readback verification).</summary>
    public sealed record PlcPublishedResult(
        InspectionVerdict Verdict,
        long? OrderId,
        string? Sn,
        int WriteOperations,
        PlcResultReadback Readback,
        DateTimeOffset WrittenAtUtc);

    /// <summary>
    /// Writes inspection verdicts to the PLC through <see cref="InspectionPlcBinding"/> and any
    /// <see cref="IPlcClient"/> (in-memory simulator, S7, Modbus RTU).
    /// <para><b>Write sequence</b>: clear the optional ready latch → write the three verdict bits
    /// (exactly one active) → write optional order-id words and SN words (zeroed when absent) →
    /// set the ready latch → read everything back. Calls are serialised by a single-flight gate;
    /// the client is auto-connected when disconnected.</para>
    /// </summary>
    public sealed class PlcResultPublisher
    {
        private readonly IPlcClient _client;
        private readonly InspectionPlcBinding _binding;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly object _lastGate = new();
        private PlcPublishedResult? _lastResult;

        public PlcResultPublisher(IPlcClient client, InspectionPlcBinding? binding = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _binding = (binding ?? new InspectionPlcBinding()).Validate();
        }

        public InspectionPlcBinding Binding => _binding;

        public PlcPublishedResult? LastResult
        {
            get { lock (_lastGate) return _lastResult; }
        }

        public bool IsConnected => _client.State == DeviceDriverState.Connected;

        /// <summary>Synchronous wrapper around <see cref="PublishAsync"/>.</summary>
        public PlcPublishedResult Publish(InspectionVerdict verdict, long? orderId = null, string? sn = null)
            => PublishAsync(verdict, orderId, sn, CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();

        /// <summary>Auto-connects if needed, writes the verdict (plus optional order id / SN) and returns the readback.</summary>
        public async Task<PlcPublishedResult> PublishAsync(
            InspectionVerdict verdict,
            long? orderId = null,
            string? sn = null,
            CancellationToken cancellationToken = default)
        {
            if (!Enum.IsDefined(typeof(InspectionVerdict), verdict))
                throw new ArgumentOutOfRangeException(nameof(verdict));

            if (orderId.HasValue)
            {
                if (orderId.Value < 0 || orderId.Value > uint.MaxValue)
                    throw new ArgumentOutOfRangeException(nameof(orderId), "orderId must fit an unsigned 32-bit value.");
                if (!_binding.OrderIdLowWord.HasValue)
                    throw new InvalidOperationException("orderId was supplied but the binding configures no order-id word points.");
                if (orderId.Value > ushort.MaxValue && !_binding.OrderIdHighWord.HasValue)
                    throw new InvalidOperationException("orderId exceeds 16 bits but the binding has no OrderIdHighWord.");
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
                PlcPublishedResult result = WriteResult(verdict, orderId, sn);
                lock (_lastGate) _lastResult = result;
                return result;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Reads the result points (verdict bits, ready latch, order id, SN) without writing.</summary>
        public PlcResultReadback ReadResult()
        {
            if (_client.State != DeviceDriverState.Connected)
                throw new InvalidOperationException("PLC is not connected.");
            return ReadBack();
        }

        private async Task EnsureConnectedAsync(CancellationToken ct)
        {
            if (_client.State == DeviceDriverState.Connected) return;
            bool ok = false;
            try
            {
                ok = await _client.ConnectAsync(ct).ConfigureAwait(false) && _client.State == DeviceDriverState.Connected;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                ok = false;
            }
            if (!ok) throw new InvalidOperationException("PLC is not connected and could not be connected.");
        }

        private PlcPublishedResult WriteResult(InspectionVerdict verdict, long? orderId, string? sn)
        {
            int writes = 0;

            // 1. Drop the ready latch so the PLC never consumes a half-updated result.
            if (_binding.ResultReadyBit is PlcPoint ready)
            {
                ready.Write(_client, 0);
                writes++;
            }

            // 2. Verdict bits: exactly one active.
            _binding.PassBit.Write(_client, verdict == InspectionVerdict.Pass ? (ushort)1 : (ushort)0);
            _binding.NgBit.Write(_client, verdict == InspectionVerdict.Ng ? (ushort)1 : (ushort)0);
            _binding.RecheckBit.Write(_client, verdict == InspectionVerdict.Recheck ? (ushort)1 : (ushort)0);
            writes += 3;

            // 3. Order id / SN words: always written so stale values from a previous result cannot linger.
            if (_binding.OrderIdLowWord is PlcPoint low)
            {
                uint id = orderId.HasValue ? (uint)orderId.Value : 0u;
                low.Write(_client, (ushort)(id & 0xFFFF));
                writes++;
                if (_binding.OrderIdHighWord is PlcPoint high)
                {
                    high.Write(_client, (ushort)((id >> 16) & 0xFFFF));
                    writes++;
                }
            }
            if (_binding.SnWordStart is PlcPoint snStart)
            {
                ushort[] words = InspectionPlcBinding.EncodeSn(sn, _binding.SnWordCount);
                _client.WriteBlock(snStart.Area, snStart.Index, words);
                writes++;
            }

            // 4. Latch ready after all points are stable.
            if (_binding.ResultReadyBit is PlcPoint readyBit)
            {
                readyBit.Write(_client, 1);
                writes++;
            }

            PlcResultReadback readback = ReadBack();
            return new PlcPublishedResult(verdict, orderId, sn, writes, readback, DateTimeOffset.UtcNow);
        }

        private PlcResultReadback ReadBack()
        {
            bool pass = _binding.PassBit.Read(_client) != 0;
            bool ng = _binding.NgBit.Read(_client) != 0;
            bool recheck = _binding.RecheckBit.Read(_client) != 0;
            // Without a ready latch the result is always considered ready.
            bool ready = !_binding.ResultReadyBit.HasValue || _binding.ResultReadyBit.Value.Read(_client) != 0;

            int active = (pass ? 1 : 0) + (ng ? 1 : 0) + (recheck ? 1 : 0);
            InspectionVerdict? verdict = active != 1
                ? null
                : pass ? InspectionVerdict.Pass
                : ng ? InspectionVerdict.Ng
                : InspectionVerdict.Recheck;

            long? orderId = null;
            if (_binding.OrderIdLowWord.HasValue)
            {
                uint low = _binding.OrderIdLowWord.Value.Read(_client);
                uint high = _binding.OrderIdHighWord.HasValue ? _binding.OrderIdHighWord.Value.Read(_client) : 0u;
                orderId = (long)((high << 16) | low);
            }

            string? sn = null;
            if (_binding.SnWordStart is PlcPoint snStart)
                sn = InspectionPlcBinding.DecodeSn(_client.ReadBlock(snStart.Area, snStart.Index, _binding.SnWordCount));

            return new PlcResultReadback(verdict, pass, ng, recheck, ready, orderId, sn);
        }
    }
}
