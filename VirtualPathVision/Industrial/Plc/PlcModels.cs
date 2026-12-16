using System;
using System.Collections.Generic;
using System.Linq;

namespace VirtualPathVision.Industrial.Plc
{
    /// <summary>
    /// Fixed S7-style memory map used by the recipe / alarm handshake.
    /// </summary>
    public static class PlcMemoryMap
    {
        public const int RecipeBlock = 1;
        public const int RecipeWordCount = 16;
        public const int AlarmBlock = 2;
        public const int AlarmWordCount = 8;

        public const int RecipeIdWord = 0;
        public const int RecipeVersionWord = 1;
        public const int RecipeParameterStartWord = 2;
        public const int RecipeParameterCount = RecipeWordCount - RecipeParameterStartWord;

        public const int HandshakeByte = 10;
        public const int RequestBit = 0;      // M10.0: vision -> PLC
        public const int AcknowledgeBit = 1;  // M10.1: PLC -> vision
        public const int CompleteBit = 2;     // M10.2: PLC -> vision
        public const int NgBit = 3;           // M10.3: PLC -> vision
        public const int HeartbeatBit = 4;    // M10.4: vision -> PLC

        public const int MaxAlarmCount = AlarmWordCount * 16;
    }

    public enum PlcCycleOutcome
    {
        Ok,
        Ng,
        Timeout,
        NotConnected,
        CommunicationError,
        InvalidRecipe,
        RecipeMismatch,
        Busy
    }

    public sealed record PlcCycleResult(
        bool Success,
        PlcCycleOutcome Outcome,
        string Message,
        int Attempts,
        IReadOnlyList<ushort> ReadBackWords)
    {
        public static PlcCycleResult Ok(IReadOnlyList<ushort> words, int attempts, string message = "Recipe downloaded and verified.")
            => new(true, PlcCycleOutcome.Ok, message, attempts, words);

        public static PlcCycleResult Fail(PlcCycleOutcome outcome, string message, int attempts = 0, IReadOnlyList<ushort>? words = null)
            => new(false, outcome, message, attempts, words ?? Array.Empty<ushort>());
    }

    /// <summary>
    /// 16-word recipe: word 0 = recipe id, word 1 = version, words 2..15 = parameters.
    /// </summary>
    public sealed class PlcRecipe
    {
        private readonly ushort[] _parameters;

        public string Name { get; }
        public ushort RecipeId { get; }
        public ushort Version { get; }
        public IReadOnlyList<ushort> Parameters => _parameters;

        public PlcRecipe(string name, ushort recipeId, ushort version, IEnumerable<ushort>? parameters = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Recipe name is required.", nameof(name));

            var values = (parameters ?? Array.Empty<ushort>()).ToArray();
            if (values.Length != PlcMemoryMap.RecipeParameterCount)
                throw new ArgumentException(
                    $"A recipe needs exactly {PlcMemoryMap.RecipeParameterCount} parameters, got {values.Length}.",
                    nameof(parameters));

            Name = name.Trim();
            RecipeId = recipeId;
            Version = version;
            _parameters = values;
        }

        public ushort[] ToRegisters()
        {
            var words = new ushort[PlcMemoryMap.RecipeWordCount];
            words[PlcMemoryMap.RecipeIdWord] = RecipeId;
            words[PlcMemoryMap.RecipeVersionWord] = Version;
            _parameters.CopyTo(words, PlcMemoryMap.RecipeParameterStartWord);
            return words;
        }

        public bool MatchesRegisters(IReadOnlyList<ushort> words)
        {
            if (words.Count != PlcMemoryMap.RecipeWordCount)
                return false;

            if (words[PlcMemoryMap.RecipeIdWord] != RecipeId ||
                words[PlcMemoryMap.RecipeVersionWord] != Version)
                return false;

            for (int i = 0; i < _parameters.Length; i++)
            {
                if (words[PlcMemoryMap.RecipeParameterStartWord + i] != _parameters[i])
                    return false;
            }
            return true;
        }

        public static PlcRecipe FromRegisters(IReadOnlyList<ushort> words, string name = "Readback")
        {
            if (words.Count != PlcMemoryMap.RecipeWordCount)
                throw new ArgumentException(
                    $"Expected {PlcMemoryMap.RecipeWordCount} recipe words, got {words.Count}.",
                    nameof(words));

            var parameters = new ushort[PlcMemoryMap.RecipeParameterCount];
            for (int i = 0; i < parameters.Length; i++)
                parameters[i] = words[PlcMemoryMap.RecipeParameterStartWord + i];

            return new PlcRecipe(
                name,
                words[PlcMemoryMap.RecipeIdWord],
                words[PlcMemoryMap.RecipeVersionWord],
                parameters);
        }
    }

    public sealed record PlcAlarm(int Code, int WordIndex, int BitIndex, ushort Mask);

    public sealed record PlcAlarmSnapshot(IReadOnlyList<PlcAlarm> Active, int WordCount)
    {
        public int ActiveCount => Active.Count;
        public bool HasAlarms => Active.Count > 0;

        public static PlcAlarmSnapshot FromWords(IReadOnlyList<ushort> words)
        {
            if (words is null)
                throw new ArgumentNullException(nameof(words));

            var alarms = new List<PlcAlarm>();
            for (int wordIndex = 0; wordIndex < words.Count; wordIndex++)
            {
                ushort word = words[wordIndex];
                for (int bitIndex = 0; bitIndex < 16; bitIndex++)
                {
                    ushort mask = (ushort)(1 << bitIndex);
                    if ((word & mask) == 0)
                        continue;

                    int code = wordIndex * 16 + bitIndex;
                    alarms.Add(new PlcAlarm(code, wordIndex, bitIndex, mask));
                }
            }

            return new PlcAlarmSnapshot(alarms, words.Count);
        }

        public static PlcAlarmSnapshot Empty => new(Array.Empty<PlcAlarm>(), 0);
    }

    public sealed class PlcRecipeControllerOptions
    {
        public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(3);
        public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(50);
        public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMilliseconds(500);
        public int MaxAttempts { get; set; } = 3;
        public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(1);
    }
}
