using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.Industrial;
using VirtualPathVision.Industrial.Plc;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Headless tests for PLC result binding: InspectionPlcBinding point map, PlcResultPublisher
    /// verdict/order/SN writes and readback against the in-memory PLC simulator, SN packing,
    /// validation, concurrency and coexistence with the recipe handshake.
    /// </summary>
    internal static class PlcResultBindingTests
    {
        private static int _passed;
        private static int _failed;

        public static int Run()
        {
            Console.WriteLine("=== PLC result binding tests ===");
            _passed = 0;
            _failed = 0;

            Case("default binding verdicts", DefaultBinding_PublishesEachVerdict);
            Case("custom binding order/sn", CustomBinding_PublishesOrderAndSn);
            Case("sn encoding", SnEncoding_EdgeCases);
            Case("binding validation", Binding_Validation);
            Case("publisher validation", Publisher_ValidationAndNoReadyBit);
            Case("concurrency", Concurrency_SerializesPublishes);
            Case("recipe coexistence", Coexists_WithRecipeController);
            Case("verdict parsing", VerdictParsing);

            Console.WriteLine($"=== PLC result binding tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
        }

        private static void Case(string label, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Check($"{label}: completed without exception", false, $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        private static void Check(string name, bool condition, string detail = "")
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine($"  PASS  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
            else
            {
                _failed++;
                Console.WriteLine($"  FAIL  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
        }

        private static bool Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
                return false;
            }
            catch (T)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void DefaultBinding_PublishesEachVerdict()
        {
            using var plc = new InMemoryPlcClient();
            var publisher = new PlcResultPublisher(plc);
            Check("result: publisher starts disconnected", !publisher.IsConnected && plc.State == DeviceDriverState.Disconnected);

            PlcPublishedResult pass = publisher.Publish(InspectionVerdict.Pass);
            Check("result: publish auto-connects the PLC", plc.State == DeviceDriverState.Connected && publisher.IsConnected);
            Check("result: PASS sets M20.0, clears NG/RECHECK, sets ready M20.3",
                plc.ReadBit(20, 0) && !plc.ReadBit(20, 1) && !plc.ReadBit(20, 2) && plc.ReadBit(20, 3));
            Check("result: publish returns verified readback and write count",
                pass.Verdict == InspectionVerdict.Pass && pass.Readback.Verdict == InspectionVerdict.Pass &&
                pass.Readback.HasSingleVerdict && pass.Readback.Ready && pass.WriteOperations == 5 &&
                pass.Readback.OrderId == null && pass.Readback.Sn == null,
                $"writes={pass.WriteOperations} readback={pass.Readback.Verdict}");
            Check("result: LastResult recorded", ReferenceEquals(publisher.LastResult, pass));

            PlcPublishedResult ng = publisher.Publish(InspectionVerdict.Ng);
            Check("result: NG sets M20.1 and clears PASS/RECHECK",
                !plc.ReadBit(20, 0) && plc.ReadBit(20, 1) && !plc.ReadBit(20, 2) && plc.ReadBit(20, 3) &&
                ng.Readback.Verdict == InspectionVerdict.Ng && !ng.Readback.PassBit && ng.Readback.NgBit);

            PlcPublishedResult recheck = publisher.Publish(InspectionVerdict.Recheck);
            Check("result: RECHECK sets M20.2 and clears PASS/NG",
                !plc.ReadBit(20, 0) && !plc.ReadBit(20, 1) && plc.ReadBit(20, 2) && plc.ReadBit(20, 3) &&
                recheck.Readback.Verdict == InspectionVerdict.Recheck && recheck.Readback.ActiveVerdictBits == 1);

            PlcResultReadback readBack = publisher.ReadResult();
            Check("result: ReadResult reflects the PLC bits",
                readBack.HasSingleVerdict && readBack.Verdict == InspectionVerdict.Recheck && readBack.RecheckBit &&
                !readBack.PassBit && !readBack.NgBit && readBack.Ready && readBack.ActiveVerdictBits == 1);

            // A fresh publisher on the same PLC reads the same state back.
            var second = new PlcResultPublisher(plc);
            Check("result: a new publisher reads back the existing verdict",
                second.ReadResult().Verdict == InspectionVerdict.Recheck && second.LastResult == null);
        }

        private static void CustomBinding_PublishesOrderAndSn()
        {
            using var plc = new InMemoryPlcClient();
            plc.ConnectAsync().GetAwaiter().GetResult();
            plc.SeedBlock(3, new ushort[16]);

            var binding = new InspectionPlcBinding
            {
                PassBit = PlcPoint.Bit(22, 0),
                NgBit = PlcPoint.Bit(22, 1),
                RecheckBit = PlcPoint.Bit(22, 2),
                ResultReadyBit = PlcPoint.Bit(22, 3),
                OrderIdLowWord = PlcPoint.Word(3, 0),
                OrderIdHighWord = PlcPoint.Word(3, 1),
                SnWordStart = PlcPoint.Word(3, 2),
                SnWordCount = 6
            };
            var publisher = new PlcResultPublisher(plc, binding);

            PlcPublishedResult result = publisher.Publish(InspectionVerdict.Recheck, orderId: 0x0001_0002L, sn: "SN-2026-001");
            Check("result custom: verdict bits land on M22.0..M22.3 and leave defaults untouched",
                !plc.ReadBit(22, 0) && !plc.ReadBit(22, 1) && plc.ReadBit(22, 2) && plc.ReadBit(22, 3) &&
                !plc.ReadBit(20, 0) && !plc.ReadBit(20, 1) && !plc.ReadBit(20, 2) && !plc.ReadBit(20, 3));
            Check("result custom: order id split into low/high words",
                plc.ReadBlock(3, 0, 2).SequenceEqual(new ushort[] { 0x0002, 0x0001 }) && result.Readback.OrderId == 0x0001_0002L,
                string.Join(",", plc.ReadBlock(3, 0, 2).Select(w => w.ToString("X4"))));

            ushort[] snWords = plc.ReadBlock(3, 2, 6);
            Check("result custom: SN packed two ASCII chars per word (high byte first)",
                snWords[0] == (ushort)(('S' << 8) | 'N') && snWords[1] == (ushort)(('-' << 8) | '2') &&
                snWords[2] == (ushort)(('0' << 8) | '2') && snWords[3] == (ushort)(('6' << 8) | '-') &&
                snWords[4] == (ushort)(('0' << 8) | '0') && snWords[5] == (ushort)(('1' << 8) | 0),
                string.Join(",", snWords.Select(w => w.ToString("X4"))));
            Check("result custom: readback reconstructs verdict, order and SN",
                result.Readback.Verdict == InspectionVerdict.Recheck && result.Readback.OrderId == 65538 &&
                result.Readback.Sn == "SN-2026-001" && result.Readback.Ready && result.WriteOperations == 8,
                $"writes={result.WriteOperations} sn={result.Readback.Sn} order={result.Readback.OrderId}");

            PlcPublishedResult pass = publisher.Publish(InspectionVerdict.Pass);
            Check("result custom: publish without order/SN clears stale words",
                plc.ReadBlock(3, 0, 2).All(w => w == 0) && plc.ReadBlock(3, 2, 6).All(w => w == 0) &&
                pass.Readback.OrderId == 0 && pass.Readback.Sn == "" && pass.Readback.Verdict == InspectionVerdict.Pass &&
                plc.ReadBit(22, 0) && !plc.ReadBit(22, 2) && plc.ReadBit(22, 3));
        }

        private static void SnEncoding_EdgeCases()
        {
            Check("sn: null/empty encodes to zero words",
                InspectionPlcBinding.EncodeSn(null, 3).All(w => w == 0) && InspectionPlcBinding.EncodeSn("", 3).All(w => w == 0));
            ushort[] odd = InspectionPlcBinding.EncodeSn("ABC", 2);
            Check("sn: odd length pads low byte with zero",
                odd[0] == (ushort)(('A' << 8) | 'B') && odd[1] == (ushort)('C' << 8));
            Check("sn: decode stops at the first zero byte", InspectionPlcBinding.DecodeSn(odd) == "ABC");
            Check("sn: long SN truncated to word capacity",
                InspectionPlcBinding.DecodeSn(InspectionPlcBinding.EncodeSn("ABCDEFGH", 2)) == "ABCD");
            Check("sn: non-ASCII characters become '?'",
                InspectionPlcBinding.DecodeSn(InspectionPlcBinding.EncodeSn("A\u4E2D", 1)) == "A?");
            Check("sn: decode null/empty returns empty string",
                InspectionPlcBinding.DecodeSn(null) == "" && InspectionPlcBinding.DecodeSn(Array.Empty<ushort>()) == "");
            Check("plc point: address formatting",
                PlcPoint.Bit(20, 1).ToString() == "M20.1" && PlcPoint.Word(3, 2).ToString() == "DB3.DBW2");
            Check("plc point: invalid bit/word addresses rejected",
                Throws<ArgumentOutOfRangeException>(() => PlcPoint.Bit(-1, 0)) &&
                Throws<ArgumentOutOfRangeException>(() => PlcPoint.Bit(20, 8)) &&
                Throws<ArgumentOutOfRangeException>(() => PlcPoint.Word(0, 0)) &&
                Throws<ArgumentOutOfRangeException>(() => PlcPoint.Word(3, -1)));

            using var plc = new InMemoryPlcClient();
            plc.ConnectAsync().GetAwaiter().GetResult();
            plc.SeedBlock(5, new ushort[4]);
            PlcPoint.Word(5, 3).Write(plc, 0xBEEF);
            PlcPoint.Bit(25, 6).Write(plc, 1);
            Check("plc point: bit and word write/read round-trip",
                PlcPoint.Word(5, 3).Read(plc) == 0xBEEF && PlcPoint.Bit(25, 6).Read(plc) == 1 &&
                PlcPoint.Bit(25, 5).Read(plc) == 0 && plc.ReadBlock(5, 3, 1)[0] == 0xBEEF && plc.ReadBit(25, 6));
        }

        private static void Binding_Validation()
        {
            Check("binding validation: default binding is valid and uses M20 bits",
                new InspectionPlcBinding().Validate().PassBit == PlcPoint.Bit(20, 0));
            Check("binding validation: duplicate verdict bits rejected",
                Throws<ArgumentException>(() => new InspectionPlcBinding { NgBit = PlcPoint.Bit(20, 0) }.Validate()));
            Check("binding validation: word point as verdict bit rejected",
                Throws<ArgumentException>(() => new InspectionPlcBinding { PassBit = PlcPoint.Word(3, 0) }.Validate()));
            Check("binding validation: ready bit equal to a verdict bit rejected",
                Throws<ArgumentException>(() => new InspectionPlcBinding { ResultReadyBit = PlcPoint.Bit(20, 1) }.Validate()));
            Check("binding validation: high word without low word rejected",
                Throws<ArgumentException>(() => new InspectionPlcBinding { OrderIdHighWord = PlcPoint.Word(3, 1) }.Validate()));
            Check("binding validation: bit point as order word rejected",
                Throws<ArgumentException>(() => new InspectionPlcBinding { OrderIdLowWord = PlcPoint.Bit(21, 0) }.Validate()));
            Check("binding validation: SN range overlapping order words rejected",
                Throws<ArgumentException>(() => new InspectionPlcBinding
                {
                    OrderIdLowWord = PlcPoint.Word(3, 1),
                    SnWordStart = PlcPoint.Word(3, 1),
                    SnWordCount = 4
                }.Validate()));
            Check("binding validation: zero SN word count rejected",
                Throws<ArgumentOutOfRangeException>(() => new InspectionPlcBinding
                {
                    SnWordStart = PlcPoint.Word(3, 2),
                    SnWordCount = 0
                }.Validate()));

            var valid = new InspectionPlcBinding
            {
                PassBit = PlcPoint.Bit(22, 0),
                NgBit = PlcPoint.Bit(22, 1),
                RecheckBit = PlcPoint.Bit(22, 2),
                ResultReadyBit = null,
                OrderIdLowWord = PlcPoint.Word(3, 0),
                SnWordStart = PlcPoint.Word(3, 1),
                SnWordCount = 4
            };
            Check("binding validation: adjacent order/SN ranges accepted",
                ReferenceEquals(valid.Validate(), valid) && valid.PointFor(InspectionVerdict.Ng) == PlcPoint.Bit(22, 1));
            Check("binding validation: publisher rejects an invalid binding",
                Throws<ArgumentException>(() => new PlcResultPublisher(new InMemoryPlcClient(), new InspectionPlcBinding { RecheckBit = PlcPoint.Bit(20, 0) })));
        }

        private static void Publisher_ValidationAndNoReadyBit()
        {
            using var plc = new InMemoryPlcClient();
            var noReadyBinding = new InspectionPlcBinding { ResultReadyBit = null };
            var publisher = new PlcResultPublisher(plc, noReadyBinding);

            PlcPublishedResult pass = publisher.Publish(InspectionVerdict.Pass);
            Check("no-ready binding: no latch writes, readback Ready is true by definition",
                pass.WriteOperations == 3 && pass.Readback.Ready && plc.ReadBit(20, 0) && !plc.ReadBit(20, 3),
                $"writes={pass.WriteOperations}");

            Check("publisher: orderId without order word points rejected",
                Throws<InvalidOperationException>(() => publisher.Publish(InspectionVerdict.Pass, orderId: 5)));

            var lowOnly = new PlcResultPublisher(plc, new InspectionPlcBinding { OrderIdLowWord = PlcPoint.Word(3, 0) });
            plc.SeedBlock(3, new ushort[8]);
            Check("publisher: orderId above 16 bits without high word rejected",
                Throws<InvalidOperationException>(() => lowOnly.Publish(InspectionVerdict.Pass, orderId: 70000)));
            PlcPublishedResult lowOnlyResult = lowOnly.Publish(InspectionVerdict.Ng, orderId: 4242);
            Check("publisher: 16-bit order id works with a single low word",
                lowOnlyResult.Readback.OrderId == 4242 && plc.ReadBlock(3, 0, 1)[0] == 4242);
            Check("publisher: negative orderId rejected",
                Throws<ArgumentOutOfRangeException>(() => lowOnly.Publish(InspectionVerdict.Pass, orderId: -1)));
            Check("publisher: undefined verdict rejected",
                Throws<ArgumentOutOfRangeException>(() => publisher.Publish((InspectionVerdict)99)));

            using var disconnected = new InMemoryPlcClient();
            var disconnectedPublisher = new PlcResultPublisher(disconnected);
            Check("publisher: ReadResult while disconnected throws",
                Throws<InvalidOperationException>(() => disconnectedPublisher.ReadResult()));

            var failing = new FailingPlcClient();
            var failingPublisher = new PlcResultPublisher(failing);
            bool connectFailed = false;
            try { failingPublisher.PublishAsync(InspectionVerdict.Pass).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { connectFailed = true; }
            Check("publisher: failed connect surfaces InvalidOperationException", connectFailed && failingPublisher.LastResult == null);
        }

        private static void Concurrency_SerializesPublishes()
        {
            using var plc = new InMemoryPlcClient();
            var publisher = new PlcResultPublisher(plc);
            InspectionVerdict[] verdicts =
            {
                InspectionVerdict.Pass, InspectionVerdict.Ng, InspectionVerdict.Recheck, InspectionVerdict.Ng,
                InspectionVerdict.Pass, InspectionVerdict.Recheck, InspectionVerdict.Pass, InspectionVerdict.Ng,
                InspectionVerdict.Recheck, InspectionVerdict.Ng, InspectionVerdict.Pass, InspectionVerdict.Recheck
            };

            Task<PlcPublishedResult>[] tasks = verdicts
                .Select(v => Task.Run(() => publisher.PublishAsync(v)))
                .ToArray();
            Task.WaitAll(tasks, TimeSpan.FromSeconds(10));
            var results = tasks.Select(t => t.Result).ToList();

            Check("concurrency: every publish verified its own verdict in the readback",
                results.Count == verdicts.Length &&
                results.Zip(verdicts).All(p => p.First.Verdict == p.Second && p.First.Readback.Verdict == p.Second &&
                                               p.First.Readback.HasSingleVerdict && p.First.Readback.ActiveVerdictBits == 1 && p.First.Readback.Ready),
                $"completed={results.Count}");
            PlcResultReadback final = publisher.ReadResult();
            Check("concurrency: final PLC state has exactly one verdict bit matching LastResult",
                final.HasSingleVerdict && final.Verdict == publisher.LastResult?.Verdict && final.Ready,
                $"final={final.Verdict} last={publisher.LastResult?.Verdict}");
        }

        private static void Coexists_WithRecipeController()
        {
            using var plc = new InMemoryPlcClient();
            plc.SeedBlock(3, new ushort[16]);
            var binding = new InspectionPlcBinding
            {
                PassBit = PlcPoint.Bit(24, 1),
                NgBit = PlcPoint.Bit(24, 2),
                RecheckBit = PlcPoint.Bit(24, 3),
                ResultReadyBit = PlcPoint.Bit(24, 0),
                OrderIdLowWord = PlcPoint.Word(3, 0),
                SnWordStart = PlcPoint.Word(3, 2),
                SnWordCount = 4
            };
            var publisher = new PlcResultPublisher(plc, binding);
            publisher.Publish(InspectionVerdict.Ng, 42, "SN-1");

            var controller = new PlcRecipeController(plc, new PlcRecipeControllerOptions
            {
                HandshakeTimeout = TimeSpan.FromMilliseconds(250),
                PollInterval = TimeSpan.FromMilliseconds(5),
                IdleTimeout = TimeSpan.FromMilliseconds(40),
                MaxAttempts = 1
            });
            var recipe = new PlcRecipe("LineRecipe", 5, 2,
                Enumerable.Range(0, PlcMemoryMap.RecipeParameterCount).Select(i => (ushort)(10 + i)));

            PlcCycleResult cycle = controller.DownloadRecipeAsync(recipe).GetAwaiter().GetResult();
            Check("coexist: recipe download still succeeds while a result binding is active",
                cycle.Success && cycle.Outcome == PlcCycleOutcome.Ok &&
                controller.ReadRecipe().MatchesRegisters(cycle.ReadBackWords) &&
                plc.ReadBit(24, 0) && plc.ReadBit(24, 2) && !plc.ReadBit(24, 1) &&
                plc.ReadBlock(3, 0, 1)[0] == 42 && InspectionPlcBinding.DecodeSn(plc.ReadBlock(3, 2, 4)) == "SN-1",
                $"outcome={cycle.Outcome}");
        }

        private static void VerdictParsing()
        {
            static bool TryParse(string? text) => InspectionVerdictExtensions.TryParseInspectionVerdict(text, out _);
            Check("verdict: parses PASS/OK, NG/FAIL/REJECT, RECHECK/REVIEW",
                TryParse("PASS") && TryParse("passed") && TryParse("OK") && TryParse("ng") && TryParse("FAIL") &&
                TryParse("reject") && TryParse("RECHECK") && TryParse("review") && TryParse("quarantine"));
            Check("verdict: rejects unknown/empty input", !TryParse("maybe") && !TryParse("") && !TryParse(null));
            Check("verdict: parse maps to the right enum",
                InspectionVerdictExtensions.TryParseInspectionVerdict("fail", out InspectionVerdict failed) && failed == InspectionVerdict.Ng &&
                InspectionVerdictExtensions.TryParseInspectionVerdict("review", out InspectionVerdict review) && review == InspectionVerdict.Recheck);
            Check("verdict: wire values and FromPassed",
                InspectionVerdict.Pass.ToWireValue() == "PASS" && InspectionVerdict.Ng.ToWireValue() == "NG" &&
                InspectionVerdict.Recheck.ToWireValue() == "RECHECK" &&
                InspectionVerdictExtensions.FromPassed(true) == InspectionVerdict.Pass &&
                InspectionVerdictExtensions.FromPassed(false) == InspectionVerdict.Ng);
        }

        private sealed class FailingPlcClient : IPlcClient
        {
            public string Name => "failing PLC stub";
            public DeviceDriverState State => DeviceDriverState.Disconnected;
            public event Action<DeviceDriverState>? OnStateChanged { add { } remove { } }
            public event Action<string>? OnError { add { } remove { } }
            public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
            public void Disconnect() { }
            public ushort[] ReadBlock(int block, int start, int count) => throw new InvalidOperationException("disconnected");
            public void WriteBlock(int block, int start, IReadOnlyList<ushort> values) => throw new InvalidOperationException("disconnected");
            public bool ReadBit(int byteOffset, int bitOffset) => throw new InvalidOperationException("disconnected");
            public void WriteBit(int byteOffset, int bitOffset, bool value) => throw new InvalidOperationException("disconnected");
            public void Dispose() { }
        }
    }
}
