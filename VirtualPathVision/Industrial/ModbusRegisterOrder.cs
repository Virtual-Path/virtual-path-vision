using System;

namespace VirtualPathVision.Industrial;

/// <summary>
/// 32-bit value layout across two consecutive 16-bit Modbus holding registers.
/// Names follow the usual byte-pattern notation where A is the most significant byte.
/// </summary>
public enum ModbusRegisterOrder
{
    /// <summary>ABCD: high word first, bytes big-endian inside each word (default).</summary>
    BigEndian,

    /// <summary>BADC: high word first, bytes swapped inside each word.</summary>
    BigEndianByteSwap,

    /// <summary>CDAB: low word first, bytes big-endian inside each word (word swap only).</summary>
    LittleEndianByteSwap,

    /// <summary>DCBA: low word first, bytes swapped inside each word (full little-endian).</summary>
    LittleEndian
}

/// <summary>Pure 16/32-bit Modbus register conversion helpers.</summary>
public static class ModbusRegisterCodec
{
    private static ushort SwapBytes(ushort value) => (ushort)((value >> 8) | (value << 8));

    public static ushort[] Split(uint value, ModbusRegisterOrder order = ModbusRegisterOrder.BigEndian)
    {
        ushort hi = (ushort)(value >> 16);
        ushort lo = (ushort)(value & 0xFFFF);
        return order switch
        {
            ModbusRegisterOrder.BigEndian => new[] { hi, lo },
            ModbusRegisterOrder.BigEndianByteSwap => new[] { SwapBytes(hi), SwapBytes(lo) },
            ModbusRegisterOrder.LittleEndianByteSwap => new[] { lo, hi },
            ModbusRegisterOrder.LittleEndian => new[] { SwapBytes(lo), SwapBytes(hi) },
            _ => throw new ArgumentOutOfRangeException(nameof(order))
        };
    }

    public static uint Combine(ushort first, ushort second,
        ModbusRegisterOrder order = ModbusRegisterOrder.BigEndian)
    {
        ushort hi, lo;
        switch (order)
        {
            case ModbusRegisterOrder.BigEndian:
                hi = first; lo = second; break;
            case ModbusRegisterOrder.BigEndianByteSwap:
                hi = SwapBytes(first); lo = SwapBytes(second); break;
            case ModbusRegisterOrder.LittleEndianByteSwap:
                hi = second; lo = first; break;
            case ModbusRegisterOrder.LittleEndian:
                hi = SwapBytes(second); lo = SwapBytes(first); break;
            default:
                throw new ArgumentOutOfRangeException(nameof(order));
        }
        return ((uint)hi << 16) | lo;
    }

    public static ushort[] SplitInt32(int value, ModbusRegisterOrder order = ModbusRegisterOrder.BigEndian)
        => Split(unchecked((uint)value), order);

    public static int CombineInt32(ushort first, ushort second,
        ModbusRegisterOrder order = ModbusRegisterOrder.BigEndian)
        => unchecked((int)Combine(first, second, order));

    public static float CombineFloat32(ushort first, ushort second,
        ModbusRegisterOrder order = ModbusRegisterOrder.BigEndian)
        => BitConverter.UInt32BitsToSingle(Combine(first, second, order));

    public static ushort[] SplitFloat32(float value, ModbusRegisterOrder order = ModbusRegisterOrder.BigEndian)
        => Split(BitConverter.SingleToUInt32Bits(value), order);

    /// <summary>Parses common order labels: ABCD / BADC / CDAB / DCBA, BigEndian, etc.</summary>
    public static ModbusRegisterOrder ParseOrder(string? value)
    {
        return (value ?? "").Trim().ToUpperInvariant().Replace("_", "").Replace("-", "") switch
        {
            "BADC" or "BIGENDIANBYTESWAP" or "BYTESWAP" => ModbusRegisterOrder.BigEndianByteSwap,
            "CDAB" or "LITTLEENDIANBYTESWAP" or "WORDSWAP" => ModbusRegisterOrder.LittleEndianByteSwap,
            "DCBA" or "LITTLEENDIAN" => ModbusRegisterOrder.LittleEndian,
            _ => ModbusRegisterOrder.BigEndian
        };
    }
}
