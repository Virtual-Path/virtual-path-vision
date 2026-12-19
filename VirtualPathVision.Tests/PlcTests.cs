using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using VirtualPathVision.Industrial.Plc;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Recipe / alarm / handshake tests for the protocol-neutral PLC layer.
    /// Uses the in-memory PLC simulator; no hardware or Snap7 installation required.
    /// </summary>
    internal static class PlcTests
    {
        private static int _failures;

        public static int Run()
        {
            Console.WriteLine("=== PLC protocol tests ===");

            Recipe_RoundTripsAndRejectsMismatch();
            Download_SucceedsAndVerifiesReadback();
            Download_NgHandshakeDoesNotRetry();
            Download_TimeoutRetriesThenFails();
            Alarms_ParseWordsIntoActiveBits();
            Alarms_HandleBoundaryBitsAndEmptyBlocks();
            Heartbeat_TogglesAtConfiguredInterval();

            Console.WriteLine(_failures == 0
                ? "=== PLC protocol tests: all passed ==="
                : $"=== PLC protocol tests: {_failures} failure(s) ===");

            return _failures == 0 ? 0 : 1;
        }

        private static void Recipe_RoundTripsAndRejectsMismatch()
        {
            var recipe = MakeRecipe(7);
            ushort[] words = recipe.ToRegisters();

            Check("PLC recipe is 16 words", words.Length == PlcMemoryMap.RecipeWordCount, $"words={words.Length}");
            Check("PLC recipe stores id and version", words[0] == 7 && words[1] == 3, $"id={words[0]} version={words[1]}");
            Check("PLC recipe readback matches", recipe.MatchesRegisters(words), "round-trip");

            var readback = PlcRecipe.FromRegisters(words);
            Check("PLC recipe parameters survive readback",
                readback.Parameters.SequenceEqual(recipe.Parameters),
                $"params={readback.Parameters.Count}");

            words[5] ^= 1;
            Check("PLC recipe detects readback mismatch", !recipe.MatchesRegisters(words), "flipped parameter");

            bool rejected = false;
            try
            {
                _ = new PlcRecipe("bad", 1, 1, new ushort[3]);
            }
            catch (ArgumentException)
            {
                rejected = true;
            }
            Check("PLC recipe rejects wrong parameter count", rejected, "expected 14 parameters");
        }

        private static void Download_SucceedsAndVerifiesReadback()
        {
            var plc = new InMemoryPlcClient();
            var controller = new PlcRecipeController(plc, fastOptions());
            var recipe = MakeRecipe(11);

            PlcCycleResult result = controller.DownloadRecipeAsync(recipe).GetAwaiter().GetResult();

            Check("PLC recipe download reaches OK", result.Success && result.Outcome == PlcCycleOutcome.Ok,
                $"outcome={result.Outcome} message={result.Message}");
            Check("PLC recipe download finishes on first attempt", result.Attempts == 1, $"attempts={result.Attempts}");
            Check("PLC readback matches downloaded recipe",
                recipe.MatchesRegisters(result.ReadBackWords) && controller.ReadRecipe().MatchesRegisters(result.ReadBackWords),
                $"words={result.ReadBackWords.Count}");
            Check("PLC recipe download clears request bit",
                !plc.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.RequestBit),
                "M10.0");
        }

        private static void Download_NgHandshakeDoesNotRetry()
        {
            var plc = new InMemoryPlcClient { SimulatedNg = true };
            var controller = new PlcRecipeController(plc, fastOptions(maxAttempts: 3));

            PlcCycleResult result = controller.DownloadRecipeAsync(MakeRecipe(12)).GetAwaiter().GetResult();

            Check("PLC NG handshake reports failure", !result.Success && result.Outcome == PlcCycleOutcome.Ng,
                $"outcome={result.Outcome}");
            Check("PLC NG handshake is not retried", result.Attempts == 1, $"attempts={result.Attempts}");
            Check("PLC NG handshake clears request",
                !plc.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.RequestBit),
                "M10.0");
        }

        private static void Download_TimeoutRetriesThenFails()
        {
            var plc = new InMemoryPlcClient { AutoRespondToHandshake = false };
            var options = fastOptions(maxAttempts: 2);
            options.HandshakeTimeout = TimeSpan.FromMilliseconds(35);
            options.IdleTimeout = TimeSpan.FromMilliseconds(25);
            options.PollInterval = TimeSpan.FromMilliseconds(5);
            var controller = new PlcRecipeController(plc, options);

            PlcCycleResult result = controller.DownloadRecipeAsync(MakeRecipe(13)).GetAwaiter().GetResult();

            Check("PLC timeout reports timeout", !result.Success && result.Outcome == PlcCycleOutcome.Timeout,
                $"outcome={result.Outcome}");
            Check("PLC timeout uses all retry attempts", result.Attempts == 2, $"attempts={result.Attempts}");
            Check("PLC timeout leaves request bit clear",
                !plc.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.RequestBit),
                "M10.0");
        }

        private static void Alarms_ParseWordsIntoActiveBits()
        {
            var plc = new InMemoryPlcClient();
            plc.ConnectAsync().GetAwaiter().GetResult();
            plc.SeedBlock(PlcMemoryMap.AlarmBlock,
                0b0000_0000_0000_0010, // bit 1 -> code 1
                0,
                0b0000_0000_0000_1000, // word 2 bit 3 -> code 35
                0, 0, 0, 0, 0);
            var controller = new PlcRecipeController(plc, fastOptions());

            PlcAlarmSnapshot snapshot = controller.ReadAlarms();

            Check("PLC alarm word count is read", snapshot.WordCount == PlcMemoryMap.AlarmWordCount,
                $"words={snapshot.WordCount}");
            Check("PLC active alarms are parsed", snapshot.ActiveCount == 2, $"active={snapshot.ActiveCount}");
            Check("PLC alarm codes map to word/bit",
                snapshot.Active.Select(a => a.Code).SequenceEqual(new[] { 1, 35 }),
                string.Join(",", snapshot.Active.Select(a => a.Code)));
        }

        private static void Alarms_HandleBoundaryBitsAndEmptyBlocks()
        {
            var words = new ushort[8];
            var empty = PlcAlarmSnapshot.FromWords(words);
            Check("PLC empty alarm block retains all eight words",
                !empty.HasAlarms && empty.ActiveCount == 0 && empty.WordCount == 8,
                $"hasAlarms={empty.HasAlarms} active={empty.ActiveCount} words={empty.WordCount}");

            words[0] = 0x0001;
            var first = PlcAlarmSnapshot.FromWords(words);
            Check("PLC first alarm bit maps to code 0",
                first.Active.SequenceEqual(new[] { new PlcAlarm(0, 0, 0, 0x0001) }),
                string.Join(", ", first.Active));

            words[0] = 0x8001;
            var pair = PlcAlarmSnapshot.FromWords(words);
            Check("PLC alarms in one word are sorted by bit",
                pair.Active.Select(a => a.Code).SequenceEqual(new[] { 0, 15 }),
                string.Join(", ", pair.Active));

            words[0] = 0;
            words[7] = 0x8000;
            var last = PlcAlarmSnapshot.FromWords(words);
            Check("PLC last alarm bit maps to code 127",
                last.Active.SequenceEqual(new[] { new PlcAlarm(127, 7, 15, 0x8000) }),
                string.Join(", ", last.Active));

            bool rejected = false;
            try
            {
                _ = PlcAlarmSnapshot.FromWords(null!);
            }
            catch (ArgumentNullException)
            {
                rejected = true;
            }
            Check("PLC null alarm block is rejected", rejected, "expected ArgumentNullException");
        }

        private static void Heartbeat_TogglesAtConfiguredInterval()
        {
            var plc = new InMemoryPlcClient();
            plc.ConnectAsync().GetAwaiter().GetResult();
            var time = new FixedTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var controller = new PlcRecipeController(plc, fastOptions(), time);

            bool first = controller.HeartbeatTick();
            bool bitAfterFirst = plc.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.HeartbeatBit);
            bool early = controller.HeartbeatTick(time.GetUtcNow().AddMilliseconds(200));
            time.Advance(TimeSpan.FromSeconds(1));
            bool second = controller.HeartbeatTick();
            bool bitAfterSecond = plc.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.HeartbeatBit);

            Check("PLC heartbeat writes on first tick", first && bitAfterFirst, $"first={first} bit={bitAfterFirst}");
            Check("PLC heartbeat suppresses early tick", !early, $"early={early}");
            Check("PLC heartbeat toggles after interval", second && !bitAfterSecond,
                $"second={second} bit={bitAfterSecond}");
        }

        private static PlcRecipe MakeRecipe(ushort id)
        {
            var parameters = Enumerable.Range(0, PlcMemoryMap.RecipeParameterCount)
                .Select(i => (ushort)(100 + i))
                .ToArray();
            return new PlcRecipe($"Recipe-{id}", id, 3, parameters);
        }

        private static PlcRecipeControllerOptions fastOptions(int maxAttempts = 1)
        {
            return new PlcRecipeControllerOptions
            {
                HandshakeTimeout = TimeSpan.FromMilliseconds(250),
                PollInterval = TimeSpan.FromMilliseconds(5),
                IdleTimeout = TimeSpan.FromMilliseconds(40),
                MaxAttempts = maxAttempts,
                HeartbeatInterval = TimeSpan.FromSeconds(1)
            };
        }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition)
            {
                Console.WriteLine($"  PASS  {name}  ({detail})");
                return;
            }

            _failures++;
            Console.WriteLine($"  FAIL  {name}  ({detail})");
        }

        private sealed class FixedTimeProvider : TimeProvider
        {
            private DateTimeOffset _now;
            public FixedTimeProvider(DateTimeOffset now) => _now = now;
            public override DateTimeOffset GetUtcNow() => _now;
            public void Advance(TimeSpan delta) => _now += delta;
        }
    }
}
