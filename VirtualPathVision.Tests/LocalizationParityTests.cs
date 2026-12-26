using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Localization parity regression checks for <c>Strings.resx</c> (zh-CN neutral)
    /// and <c>Strings.en.resx</c> (English). Parses both files as XML and compares only
    /// their <c>&lt;data name="..."&gt;</c> entries, so a key added to one file, a duplicate
    /// key or a blank translation fails the headless suite before it can ship.
    /// No WPF window, camera or hardware is required.
    /// </summary>
    internal static class LocalizationParityTests
    {
        private const string NeutralFileName = "Strings.resx";
        private const string EnglishFileName = "Strings.en.resx";

        private static int _failures;
        private static int _passed;

        public static int Run()
        {
            _failures = 0;
            _passed = 0;
            Console.WriteLine("=== localization parity tests ===");

            string neutralPath = ResolveResxPath(NeutralFileName);
            string englishPath = ResolveResxPath(EnglishFileName);

            List<KeyValuePair<string, string>>? neutral = LoadResx(NeutralFileName, neutralPath);
            List<KeyValuePair<string, string>>? english = LoadResx(EnglishFileName, englishPath);

            if (neutral != null && english != null)
            {
                Check($"{NeutralFileName} contains data entries", neutral.Count > 0, $"{neutral.Count} entries");
                Check($"{EnglishFileName} contains data entries", english.Count > 0, $"{english.Count} entries");

                Check($"{NeutralFileName} has no duplicate keys",
                    TryFindDuplicates(neutral, out List<string> neutralDuplicates),
                    neutralDuplicates.Count == 0 ? "no duplicates" : FormatKeys(neutralDuplicates));
                Check($"{EnglishFileName} has no duplicate keys",
                    TryFindDuplicates(english, out List<string> englishDuplicates),
                    englishDuplicates.Count == 0 ? "no duplicates" : FormatKeys(englishDuplicates));

                var neutralKeys = new HashSet<string>(neutral.Select(e => e.Key), StringComparer.Ordinal);
                var englishKeys = new HashSet<string>(english.Select(e => e.Key), StringComparer.Ordinal);
                List<string> onlyNeutral = neutralKeys.Except(englishKeys).OrderBy(k => k, StringComparer.Ordinal).ToList();
                List<string> onlyEnglish = englishKeys.Except(neutralKeys).OrderBy(k => k, StringComparer.Ordinal).ToList();
                bool keysMatch = onlyNeutral.Count == 0 && onlyEnglish.Count == 0;
                string parityDetail = keysMatch
                    ? $"{neutralKeys.Count} keys in both files"
                    : $"only in {NeutralFileName} ({onlyNeutral.Count}): {FormatKeys(onlyNeutral)}; " +
                      $"only in {EnglishFileName} ({onlyEnglish.Count}): {FormatKeys(onlyEnglish)}";
                Check("localization key sets are identical", keysMatch, parityDetail);

                List<string> neutralEmpty = FindEmptyValues(neutral);
                Check($"{NeutralFileName} has no empty or whitespace values",
                    neutralEmpty.Count == 0,
                    neutralEmpty.Count == 0 ? "all values present" : FormatKeys(neutralEmpty));
                List<string> englishEmpty = FindEmptyValues(english);
                Check($"{EnglishFileName} has no empty or whitespace values",
                    englishEmpty.Count == 0,
                    englishEmpty.Count == 0 ? "all values present" : FormatKeys(englishEmpty));
            }

            Console.WriteLine($"=== localization parity tests: {_passed} passed, {_failures} failed ===");
            return _failures == 0 ? 0 : 1;
        }

        /// <summary>
        /// Resolves a resx file from the repository root first (walking up from the test binary /
        /// current directory to <c>VirtualPathVision.sln</c>, like <c>ImageProcessingTests</c>),
        /// then from a copy next to the test binary (<c>Resources/&lt;file&gt;</c>, copied by the
        /// test csproj) so the check also works when launched outside the repository tree.
        /// </summary>
        private static string ResolveResxPath(string fileName)
        {
            foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                if (string.IsNullOrWhiteSpace(start)) continue;

                string? dir = start;
                while (!string.IsNullOrEmpty(dir))
                {
                    if (File.Exists(Path.Combine(dir, "VirtualPathVision.sln")))
                        return Path.Combine(dir, "VirtualPathVision", "Resources", fileName);
                    dir = Path.GetDirectoryName(dir);
                }
            }

            foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            {
                if (string.IsNullOrWhiteSpace(start)) continue;
                string local = Path.Combine(start, "Resources", fileName);
                if (File.Exists(local)) return local;
            }

            // Fall back to the copied location so the failure message names a concrete path.
            return Path.Combine(AppContext.BaseDirectory, "Resources", fileName);
        }

        private static List<KeyValuePair<string, string>>? LoadResx(string label, string path)
        {
            if (!File.Exists(path))
            {
                Check($"{label} file exists", false, path);
                return null;
            }
            Check($"{label} file exists", true, path);

            try
            {
                XDocument document = XDocument.Load(path);
                XElement? root = document.Root;
                if (root == null)
                {
                    Check($"{label} parses as XML", false, "missing <root> element");
                    return null;
                }

                var entries = new List<KeyValuePair<string, string>>();
                foreach (XElement data in root.Elements("data"))
                {
                    string name = (string?)data.Attribute("name") ?? string.Empty;
                    string value = (string?)data.Element("value") ?? string.Empty;
                    entries.Add(new KeyValuePair<string, string>(name, value));
                }

                Check($"{label} parses as XML", true, $"{entries.Count} data entries");
                return entries;
            }
            catch (Exception ex)
            {
                Check($"{label} parses as XML", false, ex.Message);
                return null;
            }
        }

        private static bool TryFindDuplicates(List<KeyValuePair<string, string>> entries, out List<string> duplicates)
        {
            duplicates = entries
                .GroupBy(e => e.Key, StringComparer.Ordinal)
                .Where(g => g.Count() > 1)
                .Select(g => $"{g.Key} x{g.Count()}")
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();
            return duplicates.Count == 0;
        }

        private static List<string> FindEmptyValues(List<KeyValuePair<string, string>> entries)
        {
            return entries
                .Where(e => string.IsNullOrWhiteSpace(e.Value))
                .Select(e => string.IsNullOrEmpty(e.Key) ? "<missing name>" : e.Key)
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();
        }

        private static string FormatKeys(List<string> keys)
        {
            return keys.Count == 0 ? "(none)" : string.Join(", ", keys);
        }

        private static void Check(string name, bool condition, string detail)
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine($"  PASS  {name}  ({detail})");
                return;
            }

            _failures++;
            Console.WriteLine($"  FAIL  {name}  ({detail})");
        }
    }
}
