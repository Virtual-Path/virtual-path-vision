using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>
    /// Runs the request / acknowledge / complete / NG handshake around DB1 recipe
    /// download and DB2 alarm reading. It is protocol-neutral: S7 and Modbus adapters
    /// only need to implement <see cref="IPlcClient"/>.
    /// </summary>
    public sealed class PlcRecipeController
    {
        private readonly IPlcClient _client;
        private readonly PlcRecipeControllerOptions _options;
        private readonly TimeProvider _timeProvider;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private DateTimeOffset _lastHeartbeat = DateTimeOffset.MinValue;
        private bool _heartbeatState;

        public PlcRecipeController(
            IPlcClient client,
            PlcRecipeControllerOptions? options = null,
            TimeProvider? timeProvider = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _options = options ?? new PlcRecipeControllerOptions();
            _timeProvider = timeProvider ?? TimeProvider.System;

            if (_options.HandshakeTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(options), "HandshakeTimeout must be positive.");
            if (_options.PollInterval <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(options), "PollInterval must be positive.");
            if (_options.MaxAttempts < 1)
                throw new ArgumentOutOfRangeException(nameof(options), "MaxAttempts must be at least 1.");
        }

        public bool IsConnected => _client.State == DeviceDriverState.Connected;

        public bool HeartbeatState => _heartbeatState;

        public async Task<PlcCycleResult> DownloadRecipeAsync(PlcRecipe recipe, CancellationToken cancellationToken = default)
        {
            if (recipe is null) throw new ArgumentNullException(nameof(recipe));

            if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
                return PlcCycleResult.Fail(PlcCycleOutcome.Busy, "A PLC recipe cycle is already running.");

            try
            {
                if (!await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false))
                    return PlcCycleResult.Fail(PlcCycleOutcome.NotConnected, "PLC is not connected.");

                int attempts = 0;
                int maxAttempts = Math.Max(1, _options.MaxAttempts);

                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    attempts = attempt;
                    try
                    {
                        await ClearRequestAndWaitAsync(cancellationToken).ConfigureAwait(false);

                        ushort[] words = recipe.ToRegisters();
                        _client.WriteBlock(PlcMemoryMap.RecipeBlock, 0, words);
                        _client.WriteBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.RequestBit, true);

                        PlcTerminal terminal = await WaitForTerminalAsync(cancellationToken).ConfigureAwait(false);
                        if (terminal == PlcTerminal.Ng)
                        {
                            await ClearRequestAndWaitAsync(cancellationToken).ConfigureAwait(false);
                            return PlcCycleResult.Fail(
                                PlcCycleOutcome.Ng,
                                "PLC rejected the recipe with the NG handshake bit.",
                                attempts);
                        }

                        if (terminal == PlcTerminal.Timeout)
                        {
                            await ClearRequestAndWaitAsync(cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        ushort[] readBack = _client.ReadBlock(PlcMemoryMap.RecipeBlock, 0, PlcMemoryMap.RecipeWordCount);
                        if (!recipe.MatchesRegisters(readBack))
                        {
                            await ClearRequestAndWaitAsync(cancellationToken).ConfigureAwait(false);
                            return PlcCycleResult.Fail(
                                PlcCycleOutcome.RecipeMismatch,
                                "Recipe readback does not match the downloaded words.",
                                attempts,
                                readBack);
                        }

                        await ClearRequestAndWaitAsync(cancellationToken).ConfigureAwait(false);
                        return PlcCycleResult.Ok(readBack, attempts);
                    }
                    catch (OperationCanceledException)
                    {
                        await TryClearRequestAsync().ConfigureAwait(false);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        await TryClearRequestAsync().ConfigureAwait(false);
                        if (attempt == maxAttempts)
                        {
                            return PlcCycleResult.Fail(
                                PlcCycleOutcome.CommunicationError,
                                $"{ex.GetType().Name}: {ex.Message}",
                                attempts);
                        }
                    }
                }

                return PlcCycleResult.Fail(
                    PlcCycleOutcome.Timeout,
                    $"PLC did not complete the handshake after {attempts} attempt(s).",
                    attempts);
            }
            finally
            {
                _gate.Release();
            }
        }

        public PlcRecipe ReadRecipe(string name = "Readback")
        {
            EnsureConnected();
            ushort[] words = _client.ReadBlock(PlcMemoryMap.RecipeBlock, 0, PlcMemoryMap.RecipeWordCount);
            return PlcRecipe.FromRegisters(words, name);
        }

        public PlcAlarmSnapshot ReadAlarms()
        {
            EnsureConnected();
            ushort[] words = _client.ReadBlock(PlcMemoryMap.AlarmBlock, 0, PlcMemoryMap.AlarmWordCount);
            return PlcAlarmSnapshot.FromWords(words);
        }

        /// <summary>
        /// Toggles M10.4 at most once per configured heartbeat interval. Call from a
        /// periodic timer or dispatcher tick; returns true when the bit was written.
        /// </summary>
        public bool HeartbeatTick(DateTimeOffset? now = null)
        {
            if (_client.State != DeviceDriverState.Connected)
                return false;

            DateTimeOffset current = now ?? _timeProvider.GetUtcNow();
            if (_lastHeartbeat != DateTimeOffset.MinValue &&
                current - _lastHeartbeat < _options.HeartbeatInterval)
            {
                return false;
            }

            _heartbeatState = !_heartbeatState;
            _client.WriteBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.HeartbeatBit, _heartbeatState);
            _lastHeartbeat = current;
            return true;
        }

        private async Task<bool> EnsureConnectedAsync(CancellationToken cancellationToken)
        {
            if (_client.State == DeviceDriverState.Connected)
                return true;

            try
            {
                return await _client.ConnectAsync(cancellationToken).ConfigureAwait(false) &&
                       _client.State == DeviceDriverState.Connected;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return false;
            }
        }

        private void EnsureConnected()
        {
            if (_client.State != DeviceDriverState.Connected)
                throw new InvalidOperationException("PLC is not connected.");
        }

        private async Task<PlcTerminal> WaitForTerminalAsync(CancellationToken cancellationToken)
        {
            DateTime deadline = DateTime.UtcNow + _options.HandshakeTimeout;
            while (DateTime.UtcNow < deadline)
            {
                bool ack = _client.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.AcknowledgeBit);
                bool complete = _client.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.CompleteBit);
                bool ng = _client.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.NgBit);

                if (ack && (complete || ng))
                    return ng ? PlcTerminal.Ng : PlcTerminal.Ok;

                await Task.Delay(_options.PollInterval, cancellationToken).ConfigureAwait(false);
            }
            return PlcTerminal.Timeout;
        }

        private async Task WaitForIdleAsync(CancellationToken cancellationToken)
        {
            DateTime deadline = DateTime.UtcNow + _options.IdleTimeout;
            while (DateTime.UtcNow < deadline)
            {
                if (!_client.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.AcknowledgeBit) &&
                    !_client.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.CompleteBit) &&
                    !_client.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.NgBit))
                {
                    return;
                }
                await Task.Delay(_options.PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task ClearRequestAndWaitAsync(CancellationToken cancellationToken)
        {
            _client.WriteBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.RequestBit, false);
            await WaitForIdleAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task TryClearRequestAsync()
        {
            try
            {
                _client.WriteBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.RequestBit, false);
                await WaitForIdleAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort cleanup on the failure path.
            }
        }

        private enum PlcTerminal
        {
            Ok,
            Ng,
            Timeout
        }
    }
}
