using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>
    /// Deterministic in-memory PLC used by tests and local demos. It implements the
    /// S7-style block layout (DB1 recipe, DB2 alarms, M10 handshake bits) and can
    /// optionally acknowledge a recipe request immediately.
    /// </summary>
    public sealed class InMemoryPlcClient : IPlcClient
    {
        private const int MemoryByteCount = 32;
        private readonly object _sync = new();
        private readonly Dictionary<int, ushort[]> _blocks = new();
        private readonly bool[] _memoryBits = new bool[MemoryByteCount * 8];
        private DeviceDriverState _state = DeviceDriverState.Disconnected;
        private bool _disposed;

        public bool AutoRespondToHandshake { get; set; } = true;
        public bool SimulatedNg { get; set; }

        public string Name => "In-memory PLC simulator";

        public DeviceDriverState State
        {
            get { lock (_sync) return _state; }
        }

        public event Action<DeviceDriverState>? OnStateChanged;
        public event Action<string>? OnError;

        public InMemoryPlcClient()
        {
            _blocks[PlcMemoryMap.RecipeBlock] = new ushort[PlcMemoryMap.RecipeWordCount];
            _blocks[PlcMemoryMap.AlarmBlock] = new ushort[PlcMemoryMap.AlarmWordCount];
        }

        public Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                ThrowIfDisposed();
                if (_state == DeviceDriverState.Connected)
                    return Task.FromResult(true);
                _state = DeviceDriverState.Connected;
            }

            OnStateChanged?.Invoke(DeviceDriverState.Connected);
            return Task.FromResult(true);
        }

        public void Disconnect()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _state = DeviceDriverState.Disconnected;
            }
            OnStateChanged?.Invoke(DeviceDriverState.Disconnected);
        }

        public ushort[] ReadBlock(int block, int start, int count)
        {
            lock (_sync)
            {
                EnsureConnected();
                var words = GetBlockLocked(block);
                ValidateRange(words.Length, start, count);
                var result = new ushort[count];
                Array.Copy(words, start, result, 0, count);
                return result;
            }
        }

        public void WriteBlock(int block, int start, IReadOnlyList<ushort> values)
        {
            if (values is null) throw new ArgumentNullException(nameof(values));
            lock (_sync)
            {
                EnsureConnected();
                var words = GetBlockLocked(block);
                ValidateRange(words.Length, start, values.Count);
                for (int i = 0; i < values.Count; i++)
                    words[start + i] = values[i];
            }
        }

        public bool ReadBit(int byteOffset, int bitOffset)
        {
            lock (_sync)
            {
                EnsureConnected();
                return GetBitLocked(byteOffset, bitOffset);
            }
        }

        public void WriteBit(int byteOffset, int bitOffset, bool value)
        {
            lock (_sync)
            {
                EnsureConnected();
                SetBitLocked(byteOffset, bitOffset, value);

                if (byteOffset != PlcMemoryMap.HandshakeByte)
                    return;

                if (bitOffset == PlcMemoryMap.RequestBit && AutoRespondToHandshake)
                {
                    if (value)
                    {
                        SetBitLocked(PlcMemoryMap.HandshakeByte, PlcMemoryMap.AcknowledgeBit, true);
                        SetBitLocked(PlcMemoryMap.HandshakeByte, PlcMemoryMap.CompleteBit, true);
                        SetBitLocked(PlcMemoryMap.HandshakeByte, PlcMemoryMap.NgBit, SimulatedNg);
                    }
                    else
                    {
                        SetBitLocked(PlcMemoryMap.HandshakeByte, PlcMemoryMap.AcknowledgeBit, false);
                        SetBitLocked(PlcMemoryMap.HandshakeByte, PlcMemoryMap.CompleteBit, false);
                        SetBitLocked(PlcMemoryMap.HandshakeByte, PlcMemoryMap.NgBit, false);
                    }
                }
            }
        }

        /// <summary>Seeds a block directly; intended for simulator setup and tests.</summary>
        public void SeedBlock(int block, params ushort[] words)
        {
            if (words is null) throw new ArgumentNullException(nameof(words));
            lock (_sync)
            {
                ThrowIfDisposed();
                _blocks[block] = (ushort[])words.Clone();
            }
        }

        /// <summary>Raises the simulated transport error event for tests.</summary>
        public void SimulateError(string message) => OnError?.Invoke(message);

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _state = DeviceDriverState.Disconnected;
                _disposed = true;
            }
        }

        private ushort[] GetBlockLocked(int block)
        {
            if (!_blocks.TryGetValue(block, out var words))
                throw new ArgumentOutOfRangeException(nameof(block), block, $"PLC block DB{block} is not defined.");
            return words;
        }

        private bool GetBitLocked(int byteOffset, int bitOffset)
        {
            int index = BitIndex(byteOffset, bitOffset);
            return _memoryBits[index];
        }

        private void SetBitLocked(int byteOffset, int bitOffset, bool value)
        {
            int index = BitIndex(byteOffset, bitOffset);
            _memoryBits[index] = value;
        }

        private static int BitIndex(int byteOffset, int bitOffset)
        {
            if (byteOffset < 0 || byteOffset >= MemoryByteCount)
                throw new ArgumentOutOfRangeException(nameof(byteOffset), byteOffset, "Memory byte offset is out of range.");
            if (bitOffset < 0 || bitOffset > 7)
                throw new ArgumentOutOfRangeException(nameof(bitOffset), bitOffset, "Bit offset must be 0..7.");
            return byteOffset * 8 + bitOffset;
        }

        private static void ValidateRange(int length, int start, int count)
        {
            if (start < 0 || count < 0 || start + count > length)
                throw new ArgumentOutOfRangeException(nameof(start), $"Range [{start}, {start + count}) exceeds block length {length}.");
        }

        private void EnsureConnected()
        {
            ThrowIfDisposed();
            if (_state != DeviceDriverState.Connected)
                throw new InvalidOperationException("PLC is not connected.");
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(InMemoryPlcClient));
        }
    }
}
