using System;
using System.Collections.Generic;
using System.Text;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>Inspection verdict written to the PLC result interface.</summary>
    public enum InspectionVerdict
    {
        /// <summary>Part passed (OK).</summary>
        Pass = 0,

        /// <summary>Part failed (NG, reject).</summary>
        Ng = 1,

        /// <summary>Manual review / recheck required.</summary>
        Recheck = 2
    }

    public static class InspectionVerdictExtensions
    {
        public static string ToWireValue(this InspectionVerdict verdict) => verdict switch
        {
            InspectionVerdict.Pass => "PASS",
            InspectionVerdict.Ng => "NG",
            InspectionVerdict.Recheck => "RECHECK",
            _ => "UNKNOWN"
        };

        public static InspectionVerdict FromPassed(bool passed)
            => passed ? InspectionVerdict.Pass : InspectionVerdict.Ng;

        /// <summary>Parses PASS/OK, NG/FAIL/REJECT and RECHECK/REVIEW (case-insensitive).</summary>
        public static bool TryParseInspectionVerdict(string? text, out InspectionVerdict verdict)
        {
            verdict = InspectionVerdict.Pass;
            if (string.IsNullOrWhiteSpace(text)) return false;
            switch (text.Trim().ToUpperInvariant())
            {
                case "PASS":
                case "PASSED":
                case "OK":
                    verdict = InspectionVerdict.Pass;
                    return true;
                case "NG":
                case "FAIL":
                case "FAILED":
                case "REJECT":
                    verdict = InspectionVerdict.Ng;
                    return true;
                case "RECHECK":
                case "RE-CHECK":
                case "REVIEW":
                case "QUARANTINE":
                    verdict = InspectionVerdict.Recheck;
                    return true;
                default:
                    return false;
            }
        }
    }

    public enum PlcPointKind
    {
        /// <summary>Memory bit: <see cref="PlcPoint.Area"/> = byte offset, <see cref="PlcPoint.Index"/> = bit offset (M10.0 is <c>Bit(10, 0)</c>).</summary>
        Bit,

        /// <summary>Data-block word: <see cref="PlcPoint.Area"/> = block number, <see cref="PlcPoint.Index"/> = 0-based word offset.</summary>
        Word
    }

    /// <summary>
    /// Protocol-neutral PLC point address used by <see cref="InspectionPlcBinding"/>.
    /// Works with any <see cref="IPlcClient"/> (in-memory simulator, S7.NetPlus, Modbus RTU).
    /// </summary>
    public readonly record struct PlcPoint
    {
        private PlcPoint(PlcPointKind kind, int area, int index)
        {
            Kind = kind;
            Area = area;
            Index = index;
        }

        public PlcPointKind Kind { get; }

        /// <summary>Byte offset for bits (M area) or data-block number for words.</summary>
        public int Area { get; }

        /// <summary>Bit offset (0..7) for bits or 0-based word index for words.</summary>
        public int Index { get; }

        /// <summary>Memory bit, e.g. <c>Bit(10, 0)</c> is M10.0.</summary>
        public static PlcPoint Bit(int byteOffset, int bitOffset)
        {
            if (byteOffset < 0) throw new ArgumentOutOfRangeException(nameof(byteOffset));
            if (bitOffset < 0 || bitOffset > 7) throw new ArgumentOutOfRangeException(nameof(bitOffset), "Bit offset must be 0..7.");
            return new PlcPoint(PlcPointKind.Bit, byteOffset, bitOffset);
        }

        /// <summary>Data-block word, e.g. <c>Word(3, 0)</c> is DB3.DBW0.</summary>
        public static PlcPoint Word(int block, int wordIndex)
        {
            if (block <= 0) throw new ArgumentOutOfRangeException(nameof(block), "Block number must be positive.");
            if (wordIndex < 0) throw new ArgumentOutOfRangeException(nameof(wordIndex));
            return new PlcPoint(PlcPointKind.Word, block, wordIndex);
        }

        /// <summary>Reads a bit as 0/1 or one word.</summary>
        public ushort Read(IPlcClient client)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            return Kind == PlcPointKind.Bit
                ? (ushort)(client.ReadBit(Area, Index) ? 1 : 0)
                : client.ReadBlock(Area, Index, 1)[0];
        }

        /// <summary>Writes a bit (non-zero = true) or one word.</summary>
        public void Write(IPlcClient client, ushort value)
        {
            if (client == null) throw new ArgumentNullException(nameof(client));
            if (Kind == PlcPointKind.Bit)
                client.WriteBit(Area, Index, value != 0);
            else
                client.WriteBlock(Area, Index, new[] { value });
        }

        public override string ToString()
            => Kind == PlcPointKind.Bit ? $"M{Area}.{Index}" : $"DB{Area}.DBW{Index}";
    }

    /// <summary>
    /// Configurable mapping from an inspection verdict (PASS / NG / RECHECK) to PLC points,
    /// plus optional order-id words and an ASCII SN word range.
    /// <para><b>Default memory map</b> (disjoint from the recipe/alarm handshake M10/DB1/DB2):</para>
    /// <list type="bullet">
    /// <item>PASS  → M20.0</item>
    /// <item>NG    → M20.1</item>
    /// <item>RECHECK → M20.2</item>
    /// <item>Result ready latch → M20.3 (optional)</item>
    /// </list>
    /// Order id and SN bindings are optional word points; when configured, the publisher keeps
    /// them in sync (zeroed when absent) and the readback reconstructs them.
    /// </summary>
    public sealed class InspectionPlcBinding
    {
        public PlcPoint PassBit { get; set; } = PlcPoint.Bit(20, 0);
        public PlcPoint NgBit { get; set; } = PlcPoint.Bit(20, 1);
        public PlcPoint RecheckBit { get; set; } = PlcPoint.Bit(20, 2);

        /// <summary>Optional "result ready" latch bit: cleared before a result is written, set afterwards.</summary>
        public PlcPoint? ResultReadyBit { get; set; } = PlcPoint.Bit(20, 3);

        /// <summary>Optional word receiving orderId bits 0..15.</summary>
        public PlcPoint? OrderIdLowWord { get; set; }

        /// <summary>Optional word receiving orderId bits 16..31 (requires <see cref="OrderIdLowWord"/>).</summary>
        public PlcPoint? OrderIdHighWord { get; set; }

        /// <summary>Optional first word of a contiguous ASCII SN range (2 chars per word, high byte first, zero padded).</summary>
        public PlcPoint? SnWordStart { get; set; }

        /// <summary>Number of words in the SN range (default 8 → up to 16 characters).</summary>
        public int SnWordCount { get; set; } = 8;

        public PlcPoint PointFor(InspectionVerdict verdict) => verdict switch
        {
            InspectionVerdict.Pass => PassBit,
            InspectionVerdict.Ng => NgBit,
            InspectionVerdict.Recheck => RecheckBit,
            _ => throw new ArgumentOutOfRangeException(nameof(verdict))
        };

        /// <summary>Validates point kinds, uniqueness, order-word pairing and address overlap. Returns this binding.</summary>
        public InspectionPlcBinding Validate()
        {
            RequireBit(PassBit, nameof(PassBit));
            RequireBit(NgBit, nameof(NgBit));
            RequireBit(RecheckBit, nameof(RecheckBit));
            if (ResultReadyBit.HasValue) RequireBit(ResultReadyBit.Value, nameof(ResultReadyBit));

            var distinct = new HashSet<PlcPoint> { PassBit, NgBit, RecheckBit };
            if (distinct.Count != 3)
                throw new ArgumentException("PassBit, NgBit and RecheckBit must map to three distinct PLC bits.");
            if (ResultReadyBit.HasValue && !distinct.Add(ResultReadyBit.Value))
                throw new ArgumentException("ResultReadyBit must differ from the verdict bits.");

            if (OrderIdLowWord.HasValue) RequireWord(OrderIdLowWord.Value, nameof(OrderIdLowWord));
            if (OrderIdHighWord.HasValue)
            {
                RequireWord(OrderIdHighWord.Value, nameof(OrderIdHighWord));
                if (!OrderIdLowWord.HasValue)
                    throw new ArgumentException("OrderIdHighWord requires OrderIdLowWord.");
                if (OrderIdHighWord.Value == OrderIdLowWord!.Value)
                    throw new ArgumentException("OrderIdLowWord and OrderIdHighWord must differ.");
            }

            if (SnWordStart.HasValue)
            {
                RequireWord(SnWordStart.Value, nameof(SnWordStart));
                if (SnWordCount < 1 || SnWordCount > 64)
                    throw new ArgumentOutOfRangeException(nameof(SnWordCount), "SnWordCount must be between 1 and 64.");
                if (OrderIdLowWord.HasValue && OrderIdLowWord.Value.Area == SnWordStart.Value.Area &&
                    RangesOverlap(OrderIdLowWord.Value.Index, 1, SnWordStart.Value.Index, SnWordCount))
                {
                    throw new ArgumentException("OrderIdLowWord overlaps the SN word range.");
                }
                if (OrderIdHighWord.HasValue && OrderIdHighWord.Value.Area == SnWordStart.Value.Area &&
                    RangesOverlap(OrderIdHighWord.Value.Index, 1, SnWordStart.Value.Index, SnWordCount))
                {
                    throw new ArgumentException("OrderIdHighWord overlaps the SN word range.");
                }
            }
            else if (SnWordCount < 1 || SnWordCount > 64)
            {
                throw new ArgumentOutOfRangeException(nameof(SnWordCount), "SnWordCount must be between 1 and 64.");
            }

            return this;
        }

        /// <summary>Encodes an ASCII SN into <paramref name="wordCount"/> words (2 chars/word, high byte first, zero padded). Longer SNs are truncated.</summary>
        public static ushort[] EncodeSn(string? sn, int wordCount)
        {
            if (wordCount < 0) throw new ArgumentOutOfRangeException(nameof(wordCount));
            var words = new ushort[wordCount];
            if (string.IsNullOrEmpty(sn)) return words;

            int charIndex = 0;
            for (int i = 0; i < wordCount && charIndex < sn.Length; i++)
            {
                byte hi = ToAscii(sn[charIndex++]);
                byte lo = charIndex < sn.Length ? ToAscii(sn[charIndex++]) : (byte)0;
                words[i] = (ushort)((hi << 8) | lo);
            }
            return words;
        }

        /// <summary>Decodes words written by <see cref="EncodeSn"/>; stops at the first zero byte.</summary>
        public static string DecodeSn(IReadOnlyList<ushort>? words)
        {
            if (words == null || words.Count == 0) return string.Empty;
            var sb = new StringBuilder(words.Count * 2);
            foreach (ushort word in words)
            {
                byte hi = (byte)(word >> 8);
                byte lo = (byte)(word & 0xFF);
                if (hi == 0) break;
                sb.Append((char)hi);
                if (lo == 0) break;
                sb.Append((char)lo);
            }
            return sb.ToString();
        }

        private static byte ToAscii(char c) => c <= 0x7F ? (byte)c : (byte)'?';

        private static void RequireBit(PlcPoint point, string name)
        {
            if (point.Kind != PlcPointKind.Bit)
                throw new ArgumentException($"{name} must be a memory bit point (M byte.bit).");
        }

        private static void RequireWord(PlcPoint point, string name)
        {
            if (point.Kind != PlcPointKind.Word)
                throw new ArgumentException($"{name} must be a data-block word point (DB block.word).");
        }

        private static bool RangesOverlap(int startA, int countA, int startB, int countB)
            => startA < startB + countB && startB < startA + countA;
    }
}
