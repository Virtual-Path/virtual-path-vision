using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NModbus;
using NModbus.IO;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>
    /// Modbus RTU adapter for the protocol-neutral PLC layer. The recipe and alarm
    /// blocks are mapped to holding registers; handshake bits are mapped to coils.
    /// </summary>
    public sealed class ModbusRtuPlcClient : IPlcClient
    {
        private readonly ModbusRtuPlcClientOptions _options;
        private readonly object _sync = new();
        private SerialPort? _port;
        private SerialPortResource? _resource;
        private IModbusMaster? _master;
        private DeviceDriverState _state = DeviceDriverState.Disconnected;
        private bool _disposed;

        public string Name => "Modbus RTU";

        public DeviceDriverState State
        {
            get { lock (_sync) return _state; }
        }

        public event Action<DeviceDriverState>? OnStateChanged;
        public event Action<string>? OnError;

        public ModbusRtuPlcClient(ModbusRtuPlcClientOptions? options = null)
        {
            _options = options ?? new ModbusRtuPlcClientOptions();
            _options.Validate();
        }

        public Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfDisposed();
            SetState(DeviceDriverState.Connecting);

            try
            {
                DisconnectCore();
                var port = new SerialPort(
                    _options.PortName,
                    _options.BaudRate,
                    _options.Parity,
                    _options.DataBits,
                    _options.StopBits)
                {
                    ReadTimeout = _options.TimeoutMilliseconds,
                    WriteTimeout = _options.TimeoutMilliseconds,
                    Handshake = Handshake.None
                };
                port.Open();

                var resource = new SerialPortResource(port);
                var factory = new ModbusFactory();
                var master = factory.CreateRtuMaster(resource);
                master.Transport.ReadTimeout = _options.TimeoutMilliseconds;
                master.Transport.WriteTimeout = _options.TimeoutMilliseconds;

                lock (_sync)
                {
                    _port = port;
                    _resource = resource;
                    _master = master;
                }

                SetState(DeviceDriverState.Connected);
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                OnError?.Invoke($"{ex.GetType().Name}: {ex.Message}");
                SetState(DeviceDriverState.Failed);
                DisconnectCore();
                return Task.FromResult(false);
            }
        }

        public void Disconnect()
        {
            DisconnectCore();
            SetState(DeviceDriverState.Disconnected);
        }

        public ushort[] ReadBlock(int block, int start, int count)
        {
            EnsureConnected();
            if (count == 0) return Array.Empty<ushort>();
            ushort address = BlockAddress(block, start, count);
            return Master.ReadHoldingRegisters(_options.UnitId, address, checked((ushort)count));
        }

        public void WriteBlock(int block, int start, IReadOnlyList<ushort> values)
        {
            EnsureConnected();
            if (values is null) throw new ArgumentNullException(nameof(values));
            if (values.Count == 0) return;
            ushort address = BlockAddress(block, start, values.Count);
            Master.WriteMultipleRegisters(_options.UnitId, address, values.ToArray());
        }

        public bool ReadBit(int byteOffset, int bitOffset)
        {
            EnsureConnected();
            ushort address = BitAddress(byteOffset, bitOffset);
            return Master.ReadCoils(_options.UnitId, address, 1)[0];
        }

        public void WriteBit(int byteOffset, int bitOffset, bool value)
        {
            EnsureConnected();
            ushort address = BitAddress(byteOffset, bitOffset);
            Master.WriteSingleCoil(_options.UnitId, address, value);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DisconnectCore();
            _state = DeviceDriverState.Disconnected;
        }

        private IModbusMaster Master
        {
            get
            {
                lock (_sync)
                {
                    if (_master is null)
                        throw new InvalidOperationException("Modbus RTU master is not connected.");
                    return _master;
                }
            }
        }

        private ushort BlockAddress(int block, int start, int count)
        {
            if (start < 0 || count < 0)
                throw new ArgumentOutOfRangeException(nameof(start), "Block range must be non-negative.");

            ushort baseAddress = block switch
            {
                PlcMemoryMap.RecipeBlock => _options.RecipeRegisterBase,
                PlcMemoryMap.AlarmBlock => _options.AlarmRegisterBase,
                _ => throw new ArgumentOutOfRangeException(nameof(block), block, "Only DB1 recipe and DB2 alarm blocks are mapped for Modbus RTU.")
            };
            int address = baseAddress + start;
            if (address < 0 || address > ushort.MaxValue - count)
                throw new ArgumentOutOfRangeException(nameof(start), "Modbus RTU register range is out of bounds.");
            return (ushort)address;
        }

        private ushort BitAddress(int byteOffset, int bitOffset)
        {
            if (byteOffset < 0 || byteOffset > 255 || bitOffset < 0 || bitOffset > 7)
                throw new ArgumentOutOfRangeException(nameof(byteOffset), "Modbus RTU bit address is out of range.");

            int address = _options.CoilBase + byteOffset * 8 + bitOffset;
            if (address > ushort.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(byteOffset), "Modbus RTU coil address is out of range.");
            return (ushort)address;
        }

        private void EnsureConnected()
        {
            ThrowIfDisposed();
            if (State != DeviceDriverState.Connected)
                throw new InvalidOperationException("Modbus RTU PLC is not connected.");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ModbusRtuPlcClient));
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
            SerialPort? port;
            SerialPortResource? resource;
            lock (_sync)
            {
                master = _master;
                port = _port;
                resource = _resource;
                _master = null;
                _port = null;
                _resource = null;
            }

            try { master?.Dispose(); } catch { }
            try { resource?.Dispose(); } catch { }
            try
            {
                if (port?.IsOpen == true) port.Close();
                port?.Dispose();
            }
            catch (Exception ex)
            {
                OnError?.Invoke($"{ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    public sealed class ModbusRtuPlcClientOptions
    {
        public string PortName { get; set; } = "COM1";
        public int BaudRate { get; set; } = 9600;
        public Parity Parity { get; set; } = Parity.None;
        public int DataBits { get; set; } = 8;
        public StopBits StopBits { get; set; } = StopBits.One;
        public byte UnitId { get; set; } = 1;
        public int TimeoutMilliseconds { get; set; } = 3000;
        public ushort RecipeRegisterBase { get; set; } = 0;
        public ushort AlarmRegisterBase { get; set; } = 100;
        public ushort CoilBase { get; set; } = 1000;

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(PortName))
                throw new ArgumentException("Serial port name is required.", nameof(PortName));
            if (BaudRate <= 0)
                throw new ArgumentOutOfRangeException(nameof(BaudRate), "Baud rate must be positive.");
            if (DataBits < 5 || DataBits > 8)
                throw new ArgumentOutOfRangeException(nameof(DataBits), "Data bits must be 5..8.");
            if (TimeoutMilliseconds <= 0 || TimeoutMilliseconds > 600_000)
                throw new ArgumentOutOfRangeException(nameof(TimeoutMilliseconds), "Timeout must be 1..600000 ms.");
        }
    }

    internal sealed class SerialPortResource : IStreamResource, IDisposable
    {
        private readonly SerialPort _port;

        public SerialPortResource(SerialPort port)
        {
            _port = port ?? throw new ArgumentNullException(nameof(port));
        }

        public int InfiniteTimeout => SerialPort.InfiniteTimeout;

        public int ReadTimeout
        {
            get => _port.ReadTimeout;
            set => _port.ReadTimeout = value;
        }

        public int WriteTimeout
        {
            get => _port.WriteTimeout;
            set => _port.WriteTimeout = value;
        }

        public void DiscardInBuffer() => _port.DiscardInBuffer();

        public int Read(byte[] buffer, int offset, int count) => _port.Read(buffer, offset, count);

        public void Write(byte[] buffer, int offset, int count) => _port.Write(buffer, offset, count);

        public void Dispose() => _port.Dispose();
    }
}
