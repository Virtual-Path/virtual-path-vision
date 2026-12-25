using System;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>
    /// Converts the protocol-neutral PLC block/bit addresses used by <see cref="IPlcClient"/>
    /// into Modbus holding-register / coil addresses (shared by the Modbus RTU and Modbus TCP
    /// adapters and by the loopback tests):
    /// <list type="bullet">
    /// <item>DB1 (recipe) → <c>recipeRegisterBase + start</c></item>
    /// <item>DB2 (alarms) → <c>alarmRegisterBase + start</c></item>
    /// <item>DB3+ (for example the DB3 order-id / SN words of <see cref="InspectionPlcBinding"/>) →
    /// <c>dataBlockRegisterBase + (block - 3) * dataBlockRegisterStride + start</c></item>
    /// <item>memory bits → coil <c>coilBase + byteOffset * 8 + bitOffset</c> (M20.0 = coil 1000 + 160)</item>
    /// </list>
    /// With the defaults DB1 occupies registers 0–15, DB2 registers 100–107, DB3 registers 200+,
    /// and memory bytes 0–255 map to coils 1000–3047.
    /// </summary>
    public static class ModbusPlcMapping
    {
        /// <summary>First data block mapped through <c>dataBlockRegisterBase</c> (DB1/DB2 have dedicated bases).</summary>
        public const int FirstDataBlock = 3;

        public const ushort DefaultRecipeRegisterBase = 0;
        public const ushort DefaultAlarmRegisterBase = 100;
        public const ushort DefaultDataBlockRegisterBase = 200;
        public const ushort DefaultDataBlockRegisterStride = 100;
        public const ushort DefaultCoilBase = 1000;

        /// <summary>Maximum bit byte offset accepted by <see cref="CoilAddress"/> (256 bytes = 2048 coils).</summary>
        public const int MaxBitByteOffset = 255;

        /// <summary>
        /// Computes the holding-register start address for a block range. Throws
        /// <see cref="ArgumentOutOfRangeException"/> for negative ranges, non-positive blocks,
        /// addresses outside the 16-bit Modbus register space, or a data block when
        /// <paramref name="dataBlockRegisterStride"/> is 0.
        /// </summary>
        public static ushort BlockAddress(
            int block,
            int start,
            int count,
            ushort recipeRegisterBase,
            ushort alarmRegisterBase,
            ushort dataBlockRegisterBase = DefaultDataBlockRegisterBase,
            ushort dataBlockRegisterStride = DefaultDataBlockRegisterStride)
        {
            if (start < 0 || count < 0)
                throw new ArgumentOutOfRangeException(nameof(start), "Block range must be non-negative.");
            if (block <= 0)
                throw new ArgumentOutOfRangeException(nameof(block), block, "Data block number must be positive.");

            long address;
            switch (block)
            {
                case PlcMemoryMap.RecipeBlock:
                    address = recipeRegisterBase + (long)start;
                    break;
                case PlcMemoryMap.AlarmBlock:
                    address = alarmRegisterBase + (long)start;
                    break;
                default:
                    if (dataBlockRegisterStride == 0)
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(block), block,
                            "Only DB1 recipe and DB2 alarm blocks are mapped when DataBlockRegisterStride is 0.");
                    }
                    address = dataBlockRegisterBase + (long)(block - FirstDataBlock) * dataBlockRegisterStride + start;
                    break;
            }

            if (address < 0 || address > ushort.MaxValue - count)
                throw new ArgumentOutOfRangeException(nameof(start), "Modbus register range is out of bounds.");
            return (ushort)address;
        }

        /// <summary>Computes the coil address for a memory bit (M<paramref name="byteOffset"/>.<paramref name="bitOffset"/>).</summary>
        public static ushort CoilAddress(int byteOffset, int bitOffset, ushort coilBase = DefaultCoilBase)
        {
            if (byteOffset < 0 || byteOffset > MaxBitByteOffset)
                throw new ArgumentOutOfRangeException(nameof(byteOffset), byteOffset, "Modbus memory bit byte offset is out of range (0..255).");
            if (bitOffset < 0 || bitOffset > 7)
                throw new ArgumentOutOfRangeException(nameof(bitOffset), bitOffset, "Bit offset must be 0..7.");

            int address = coilBase + byteOffset * 8 + bitOffset;
            if (address < 0 || address > ushort.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(byteOffset), byteOffset, "Modbus coil address is out of range.");
            return (ushort)address;
        }
    }
}
