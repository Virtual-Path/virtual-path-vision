using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NModbus;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>
    /// Modbus TCP adapter for the protocol-neutral PLC layer. Uses an NModbus TCP master over a
    /// real <see cref="TcpClient"/> connection so recipe/alarm blocks and inspection result
    /// points share the same <see cref="IPlcClient"/> contract as the in-memory simulator, S7 and
    /// Modbus RTU adapters.
    /// <para><b>Address map</b> (see <see cref="ModbusPlcMapping"/>): DB1 recipe → holding
    /// registers <c>RecipeRegisterBase</c> (0–15), DB2 alarms → <c>AlarmRegisterBase</c> (100–107),
    /// DB3+ → <c>DataBlockRegisterBase + (block - 3) * DataBlockRegisterStride</c> (DB3 at 200+,
    /// used by the inspection order-id/SN words), memory bits → coils from <c>CoilBase</c> (1000,
    /// so M20.0 is coil 1160).</para>
    /// Every read/write is bounded by <see cref="ModbusTcpPlcClientOptions.TimeoutMilliseconds"/>
    /// (NModbus transports default to an infinite timeout) and serialised under one lock.
    /// </summary>
    public sealed class ModbusTcpPlcClient : IPlcClient
    {
        private readonly ModbusTcpPlcClientOptions _options;
        private readonly object _sync = new();
        private TcpClient? _client;
        private IModbusMaster? _master;
        private DeviceDriverState _state = DeviceDriverState.Disconnected;
        private bool _disposed;

        public string Name => "Modbus TCP";

        public DeviceDriverState State
        {
            get { lock (_sync) return _state; }
        }

        public event Action<DeviceDriverState>? OnStateChanged;
        public event Action<string>? OnError;

        public ModbusTcpPlcClient(ModbusTcpPlcClientOptions? options = null)
        {
            _options = options ?? new ModbusTcpPlcClientOptions();
            _options.Validate();
        }

        public async Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                ThrowIfDisposed();
                if (_state == DeviceDriverState.Connected && _master != null) return true;
            }

            SetState(DeviceDriverState.Connecting);
            DisconnectCore();

            TcpClient? client = null;
            IModbusMaster? master = null;
            try
            {
                client = new TcpClient
                {
                    NoDelay = true,
                    ReceiveTimeout = _options.TimeoutMilliseconds,
                    SendTimeout = _options.TimeoutMilliseconds
                };
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    timeout.CancelAfter(_options.TimeoutMilliseconds);
                    await client.ConnectAsync(_options.Ip, _options.Port, timeout.Token).ConfigureAwait(false);
                }

                master = new ModbusFactory().CreateMaster(client);
                if (master.Transport is { } transport)
                {
                    transport.ReadTimeout = _options.TimeoutMilliseconds;
                    transport.WriteTimeout = _options.TimeoutMilliseconds;
                }

                lock (_sync)
                {
                    _client = client;
                    _master = master;
                }
                client = null; // ownership moved to _client
                master = null;

                SetState(DeviceDriverState.Connected);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                DisposeQuietly(master);
                DisposeQuietly(client);
                SetState(DeviceDriverState.Disconnected);
                throw;
            }
            catch (Exception ex)
            {
                DisposeQuietly(master);
                DisposeQuietly(client);
                OnError?.Invoke($"{ex.GetType().Name}: {ex.Message}");
                SetState(DeviceDriverState.Failed);
                return false;
            }
        }

        public void Disconnect()
        {
            DisconnectCore();
            if (!Volatile.Read(ref _disposed))
                SetState(DeviceDriverState.Disconnected);
        }

        public ushort[] ReadBlock(int block, int start, int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            ushort address = ModbusPlcMapping.BlockAddress(
                block, start, count, _options.RecipeRegisterBase, _options.AlarmRegisterBase,
                _options.DataBlockRegisterBase, _options.DataBlockRegisterStride);
            if (count == 0) return Array.Empty<ushort>();

            lock (_sync)
            {
                IModbusMaster master = RequireMaster();
                return master.ReadHoldingRegisters(_options.UnitId, address, checked((ushort)count));
            }
        }

        public void WriteBlock(int block, int start, IReadOnlyList<ushort> values)
        {
            if (values is null) throw new ArgumentNullException(nameof(values));
            ushort address = ModbusPlcMapping.BlockAddress(
                block, start, values.Count, _options.RecipeRegisterBase, _options.AlarmRegisterBase,
                _options.DataBlockRegisterBase, _options.DataBlockRegisterStride);
            if (values.Count == 0) return;
            if (values.Count > 123)
                throw new ArgumentOutOfRangeException(nameof(values), "Modbus FC16 supports at most 123 registers per request.");

            var copy = new ushort[values.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = values[i];

            lock (_sync)
            {
                IModbusMaster master = RequireMaster();
                master.WriteMultipleRegisters(_options.UnitId, address, copy);
            }
        }

        public bool ReadBit(int byteOffset, int bitOffset)
        {
            ushort address = ModbusPlcMapping.CoilAddress(byteOffset, bitOffset, _options.CoilBase);
            lock (_sync)
            {
                IModbusMaster master = RequireMaster();
                return master.ReadCoils(_options.UnitId, address, 1)[0];
            }
        }

        public void WriteBit(int byteOffset, int bitOffset, bool value)
        {
            ushort address = ModbusPlcMapping.CoilAddress(byteOffset, bitOffset, _options.CoilBase);
            lock (_sync)
            {
                IModbusMaster master = RequireMaster();
                master.WriteSingleCoil(_options.UnitId, address, value);
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
            }
            DisconnectCore();
            SetState(DeviceDriverState.Disconnected);
        }

        private IModbusMaster RequireMaster()
        {
            ThrowIfDisposed();
            if (_state != DeviceDriverState.Connected || _master == null)
                throw new InvalidOperationException("Modbus TCP PLC is not connected.");
            return _master;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ModbusTcpPlcClient));
        }

        private void SetState(DeviceDriverState state)
        {
            lock (_sync)
            {
                if (_state == state) return;
                _state = state;
            }
            OnStateChanged?.Invoke(state);
        }

        private void DisconnectCore()
        {
            IModbusMaster? master;
            TcpClient? client;
            lock (_sync)
            {
                master = _master;
                client = _client;
                _master = null;
                _client = null;
            }
            DisposeQuietly(master);
            DisposeQuietly(client);
        }

        private static void DisposeQuietly(IDisposable? resource)
        {
            try { resource?.Dispose(); } catch { }
        }
    }

    /// <summary>Connection and address-map options for <see cref="ModbusTcpPlcClient"/>.</summary>
    public sealed class ModbusTcpPlcClientOptions
    {
        public string Ip { get; set; } = "127.0.0.1";
        public int Port { get; set; } = 502;
        public byte UnitId { get; set; } = 1;

        /// <summary>Connect and request timeout in milliseconds (must be finite, 1..600000).</summary>
        public int TimeoutMilliseconds { get; set; } = 3000;

        public ushort RecipeRegisterBase { get; set; } = ModbusPlcMapping.DefaultRecipeRegisterBase;
        public ushort AlarmRegisterBase { get; set; } = ModbusPlcMapping.DefaultAlarmRegisterBase;
        public ushort DataBlockRegisterBase { get; set; } = ModbusPlcMapping.DefaultDataBlockRegisterBase;
        public ushort DataBlockRegisterStride { get; set; } = ModbusPlcMapping.DefaultDataBlockRegisterStride;
        public ushort CoilBase { get; set; } = ModbusPlcMapping.DefaultCoilBase;

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(Ip) || !IPAddress.TryParse(Ip.Trim(), out _))
                throw new ArgumentException("A valid PLC IP address is required.", nameof(Ip));
            if (Port < 1 || Port > 65535)
                throw new ArgumentOutOfRangeException(nameof(Port), Port, "Modbus TCP port must be 1..65535.");
            if (TimeoutMilliseconds <= 0 || TimeoutMilliseconds > 600_000)
                throw new ArgumentOutOfRangeException(nameof(TimeoutMilliseconds), "Timeout must be 1..600000 ms.");
            if (DataBlockRegisterStride == 0)
                throw new ArgumentOutOfRangeException(nameof(DataBlockRegisterStride), "DataBlockRegisterStride must be positive.");
        }
    }
}
