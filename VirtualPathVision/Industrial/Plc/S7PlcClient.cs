using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using S7.Net;
using S7Plc = S7.Net.Plc;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>
    /// S7 adapter backed by S7.NetPlus. It shares the DB/memory-bit layout with
    /// InMemoryPlcClient and can connect to an S7-1200/1500 or Snap7 simulator.
    /// </summary>
    public sealed class S7PlcClient : IPlcClient
    {
        public const int DefaultPort = 102;
        public const int DefaultTimeoutMilliseconds = 3000;

        private readonly S7Plc _plc;
        private readonly int _timeoutMilliseconds;
        private DeviceDriverState _state = DeviceDriverState.Disconnected;
        private bool _disposed;

        public string Name => "S7 (S7.NetPlus)";

        public DeviceDriverState State => _state;

        public event Action<DeviceDriverState>? OnStateChanged;
        public event Action<string>? OnError;

        public S7PlcClient(
            string ip,
            CpuType cpuType = CpuType.S71200,
            short rack = 0,
            short slot = 0,
            int port = DefaultPort,
            int timeoutMilliseconds = DefaultTimeoutMilliseconds)
        {
            if (string.IsNullOrWhiteSpace(ip))
                throw new ArgumentException("PLC IP address is required.", nameof(ip));
            if (port < 1 || port > 65535)
                throw new ArgumentOutOfRangeException(nameof(port), port, "S7 port must be 1..65535.");
            if (timeoutMilliseconds <= 0 || timeoutMilliseconds > 600_000)
                throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds), timeoutMilliseconds, "Timeout must be 1..600000 ms.");

            _timeoutMilliseconds = timeoutMilliseconds;
            _plc = new S7Plc(cpuType, ip, port, rack, slot)
            {
                ReadTimeout = timeoutMilliseconds,
                WriteTimeout = timeoutMilliseconds
            };
        }

        public async Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (_plc.IsConnected)
            {
                SetState(DeviceDriverState.Connected);
                return true;
            }

            SetState(DeviceDriverState.Connecting);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_timeoutMilliseconds);

            try
            {
                await _plc.OpenAsync(timeout.Token).ConfigureAwait(false);
                if (!_plc.IsConnected)
                {
                    OnError?.Invoke("S7 connection reported not connected.");
                    SetState(DeviceDriverState.Failed);
                    return false;
                }

                SetState(DeviceDriverState.Connected);
                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                OnError?.Invoke($"S7 connect timed out after {_timeoutMilliseconds} ms.");
                SetState(DeviceDriverState.Failed);
                return false;
            }
            catch (OperationCanceledException)
            {
                SetState(DeviceDriverState.Failed);
                throw;
            }
            catch (Exception ex)
            {
                OnError?.Invoke($"{ex.GetType().Name}: {ex.Message}");
                SetState(DeviceDriverState.Failed);
                return false;
            }
        }

        public void Disconnect()
        {
            try
            {
                _plc.Close();
            }
            catch (Exception ex)
            {
                OnError?.Invoke($"{ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                SetState(DeviceDriverState.Disconnected);
            }
        }

        public ushort[] ReadBlock(int block, int start, int count)
        {
            EnsureConnected();
            if (count == 0)
                return Array.Empty<ushort>();
            ValidateWordRange(start, count);

            byte[] bytes = _plc.ReadBytes(DataType.DataBlock, block, checked(start * 2), checked(count * 2));
            var words = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                int offset = i * 2;
                words[i] = (ushort)((bytes[offset] << 8) | bytes[offset + 1]);
            }
            return words;
        }

        public void WriteBlock(int block, int start, IReadOnlyList<ushort> values)
        {
            EnsureConnected();
            if (values is null) throw new ArgumentNullException(nameof(values));
            if (values.Count == 0)
                return;
            ValidateWordRange(start, values.Count);

            var bytes = new byte[values.Count * 2];
            for (int i = 0; i < values.Count; i++)
            {
                ushort word = values[i];
                bytes[i * 2] = (byte)(word >> 8);
                bytes[i * 2 + 1] = (byte)(word & 0xFF);
            }
            _plc.WriteBytes(DataType.DataBlock, block, checked(start * 2), bytes);
        }

        public bool ReadBit(int byteOffset, int bitOffset)
        {
            EnsureConnected();
            ValidateBitAddress(byteOffset, bitOffset);
            byte[] bytes = _plc.ReadBytes(DataType.Memory, 0, byteOffset, 1);
            return (bytes[0] & (1 << bitOffset)) != 0;
        }

        public void WriteBit(int byteOffset, int bitOffset, bool value)
        {
            EnsureConnected();
            ValidateBitAddress(byteOffset, bitOffset);
            _plc.WriteBit(DataType.Memory, 0, byteOffset, bitOffset, value);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _plc.Close();
            }
            catch
            {
            }
            _state = DeviceDriverState.Disconnected;
        }

        private void EnsureConnected()
        {
            ThrowIfDisposed();
            if (!_plc.IsConnected || _state != DeviceDriverState.Connected)
                throw new InvalidOperationException("S7 PLC is not connected.");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(S7PlcClient));
        }

        private void SetState(DeviceDriverState state)
        {
            if (_state == state) return;
            _state = state;
            OnStateChanged?.Invoke(state);
        }

        private static void ValidateWordRange(int start, int count)
        {
            if (start < 0 || count < 0 || start > short.MaxValue || count > short.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(start), "S7 word range is out of bounds.");
        }

        private static void ValidateBitAddress(int byteOffset, int bitOffset)
        {
            if (byteOffset < 0 || byteOffset > 65535)
                throw new ArgumentOutOfRangeException(nameof(byteOffset), byteOffset, "Memory byte offset is out of range.");
            if (bitOffset < 0 || bitOffset > 7)
                throw new ArgumentOutOfRangeException(nameof(bitOffset), bitOffset, "Bit offset must be 0..7.");
        }
    }
}
