using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>
    /// Protocol-neutral PLC client. S7, Modbus and in-memory simulators can implement
    /// the same contract so recipe, alarm and handshake logic is testable without hardware.
    /// </summary>
    public interface IPlcClient : IDisposable
    {
        string Name { get; }

        DeviceDriverState State { get; }

        event Action<DeviceDriverState>? OnStateChanged;

        event Action<string>? OnError;

        Task<bool> ConnectAsync(CancellationToken cancellationToken = default);

        void Disconnect();

        /// <summary>Reads a contiguous word range. Blocks are 1-based PLC data blocks.</summary>
        ushort[] ReadBlock(int block, int start, int count);

        void WriteBlock(int block, int start, IReadOnlyList<ushort> values);

        /// <summary>Reads a memory bit, e.g. byte 10 / bit 0 is M10.0.</summary>
        bool ReadBit(int byteOffset, int bitOffset);

        /// <summary>Writes a memory bit, e.g. byte 10 / bit 4 is M10.4.</summary>
        void WriteBit(int byteOffset, int bitOffset, bool value);
    }
}
