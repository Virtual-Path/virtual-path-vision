using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using OpenCvSharp;
using VirtualPathVision.CameraBridge;
using VirtualPathVision.Feasibility;
using VirtualPathVision.Inspection;
using VirtualPathVision.Integration;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Headless tests for quality feasibility validation: contract v1 fixture validation,
    /// deterministic synthetic generation, real detector execution, fake-detector aggregation
    /// math, dataset mode (including the existing SyntheticDataset layout), live CameraBridge
    /// capture, empty/insufficient samples, validation errors, the run service/store and the
    /// loopback REST endpoints (POST/GET feasibility).
    /// </summary>
    internal static class FeasibilityTests
    {
        private static int _passed;
        private static int _failed;
        private static string _tempRoot = "";

        public static int Run()
        {
            Console.WriteLine("=== feasibility tests ===");
            _passed = 0;
            _failed = 0;
            _tempRoot = Path.Combine(Path.GetTempPath(), "vpv-tests", "feasibility-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_tempRoot);
            try
            {
                Case("contract example", Contract_Example_MatchesSchema_AndRoundTrips);
                Case("report serialization", Report_Serialization_OmitsNullOptionals);
                Case("synthetic deterministic", Synthetic_Generator_DeterministicAndSized);
                Case("synthetic real detector", Synthetic_RealDetector_Defaults_Feasible);
                Case("synthetic agentic default", Synthetic_AgenticProfile_IsDefault_AndFeasible);
                Case("fake detector aggregation", FakeDetector_AggregationAndThresholdMath);
                Case("dataset real detector", DatasetMode_RealDetector_WithSizes);
                Case("existing SyntheticDataset layout", DatasetMode_ExistingSyntheticDataset_WithFakeDetector);
                Case("dataset fake min size", DatasetMode_FakeDetector_MinSizeThreshold);
                Case("threshold inclusivity", Thresholds_AreInclusive);
                Case("empty/insufficient", EmptyAndInsufficientSamples);
                Case("validation errors", ValidationErrors_AreReported);
                Case("live camera bridge", LiveCameraBridge_Source_LabeledAndUnlabelled);
                Case("store/service", RunService_And_ReportStore);
                Case("rest api", RestApi_FeasibilityEndpoints);
                Case("hub wiring", IntegrationHub_ExposesFeasibility);
            }
            finally
            {
                try { Directory.Delete(_tempRoot, true); } catch { }
            }

            Console.WriteLine($"=== feasibility tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
        }

        // ───────────────────────────── harness ─────────────────────────────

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

        private static string NewTempDir(string name)
        {
            string dir = Path.Combine(_tempRoot, name + "-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static FeasibilityReport RunValidator(FeasibilityValidator validator, FeasibilityRequest request)
            => validator.ValidateAsync(request).ConfigureAwait(false).GetAwaiter().GetResult();

        private static T Await<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

        private static FeasibilityDetection DetectLabelOnly(Mat frame, FeasibilitySampleDescriptor sample)
            => new(sample.IsDefect, sample.IsDefect ? DefectClass.Scratch : DefectClass.None, sample.IsDefect ? 0.9 : 0.0);

        private static readonly Regex GeneratedAtPattern = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z$", RegexOptions.Compiled);

        // ───────────────────────────── contract fixtures ─────────────────────────────

        private static string FixturePath(params string[] parts)
            => Path.Combine(new[] { AppContext.BaseDirectory, "contracts" }.Concat(parts).ToArray());

        private static void Contract_Example_MatchesSchema_AndRoundTrips()
        {
            string schemaPath = FixturePath("feasibility-report.v1.schema.json");
            string examplePath = FixturePath("examples", "feasibility-report.json");
            Check("contract: schema and example fixtures are copied to the test output",
                File.Exists(schemaPath) && File.Exists(examplePath), examplePath);

            string schemaJson = File.ReadAllText(schemaPath);
            string exampleJson = File.ReadAllText(examplePath);
            using (JsonDocument schemaDoc = JsonDocument.Parse(schemaJson))
            {
                Check("contract: schema id/title identify feasibility-report v1",
                    schemaDoc.RootElement.GetProperty("$id").GetString()!.Contains("feasibility-report.v1.schema.json") &&
                    schemaDoc.RootElement.GetProperty("title").GetString() == "Virtual Path Quality Feasibility Report v1");
                Check("contract: schema pins schemaVersion const 1.0 and generatedAt pattern",
                    schemaDoc.RootElement.GetProperty("properties").GetProperty("schemaVersion").GetProperty("const").GetString() == "1.0" &&
                    schemaDoc.RootElement.GetProperty("properties").GetProperty("generatedAt").GetProperty("pattern").GetString()!.Contains("Z$"));
            }

            List<string> exampleErrors = SchemaErrors(exampleJson);
            Check("contract: copied example validates against copied schema", exampleErrors.Count == 0, string.Join("; ", exampleErrors));

            FeasibilityReport? parsed = FeasibilityJson.DeserializeReport(exampleJson);
            Check("contract: example deserializes into FeasibilityReport",
                parsed != null && parsed.SchemaVersion == "1.0" && parsed.Feasible && parsed.ScenarioId == "scn_inspection_line" &&
                parsed.ProductId == "p_A" && parsed.SampleCount == 120 && parsed.DetectionRate == 0.958 &&
                parsed.FalsePositiveRate == 0.017 && parsed.MinDefectSizeMm == 0.4 &&
                parsed.AlgorithmProfile == "surface-defect-v1+agentic-recheck" &&
                parsed.GeneratedAt == "2026-12-25T08:00:00Z",
                parsed?.GeneratedAt ?? "<null>");
            Check("contract: example breakdown/cameraSpec/evidenceRefs map exactly",
                parsed != null && parsed.DefectTypeBreakdown.Count == 3 &&
                parsed.DefectTypeBreakdown[0].DefectType == "scratch" && parsed.DefectTypeBreakdown[0].Total == 40 && parsed.DefectTypeBreakdown[0].Detected == 38 &&
                parsed.DefectTypeBreakdown[1].DefectType == "dent" && parsed.DefectTypeBreakdown[2].DefectType == "stain" &&
                parsed.CameraSpec != null && parsed.CameraSpec.Model == "virtual-cam-12mm-1/2.8in" && parsed.CameraSpec.FocalLengthMm == 12 &&
                parsed.CameraSpec.WorkingDistanceMm == 800 && parsed.CameraSpec.Resolution!.SequenceEqual(new[] { 1280, 720 }) &&
                parsed.EvidenceRefs != null && parsed.EvidenceRefs.Count == 1 && parsed.EvidenceRefs[0].EndsWith("sample-001.png") &&
                parsed.Notes != null && parsed.Notes!.Contains("CameraBridge"));

            string reserialized = FeasibilityJson.SerializeReport(parsed!);
            Check("contract: report serializes to camelCase field names",
                reserialized.Contains("\"schemaVersion\":\"1.0\"") && reserialized.Contains("\"defectTypeBreakdown\":[") &&
                reserialized.Contains("\"falsePositiveRate\":0.017") && reserialized.Contains("\"generatedAt\":\"2026-12-25T08:00:00Z\"") &&
                reserialized.Contains("\"cameraSpec\":{") && !reserialized.Contains("\"SchemaVersion\""));
            List<string> roundTripErrors = SchemaErrors(reserialized);
            Check("contract: reserialized example validates against schema", roundTripErrors.Count == 0, string.Join("; ", roundTripErrors));

            // Negative controls prove the schema checker used above actually catches violations.
            JsonObject missingRequired = JsonNode.Parse(exampleJson)!.AsObject();
            missingRequired.Remove("feasible");
            List<string> missingErrors = SchemaErrors(missingRequired.ToJsonString());
            Check("contract: schema check rejects missing required field", missingErrors.Any(e => e.Contains("missing required 'feasible'")), string.Join("; ", missingErrors));

            JsonObject extra = JsonNode.Parse(exampleJson)!.AsObject();
            extra["unexpected"] = 1;
            List<string> extraErrors = SchemaErrors(extra.ToJsonString());
            Check("contract: schema check rejects additional properties", extraErrors.Any(e => e.Contains("additional property 'unexpected'")), string.Join("; ", extraErrors));

            JsonObject badRate = JsonNode.Parse(exampleJson)!.AsObject();
            badRate["detectionRate"] = 1.5;
            List<string> rangeErrors = SchemaErrors(badRate.ToJsonString());
            Check("contract: schema check enforces detectionRate <= 1", rangeErrors.Any(e => e.Contains("maximum")), string.Join("; ", rangeErrors));

            JsonObject badProfile = JsonNode.Parse(exampleJson)!.AsObject();
            badProfile["algorithmProfile"] = "";
            List<string> lengthErrors = SchemaErrors(badProfile.ToJsonString());
            Check("contract: schema check enforces non-empty algorithmProfile", lengthErrors.Any(e => e.Contains("minLength")), string.Join("; ", lengthErrors));
        }

        private static void Report_Serialization_OmitsNullOptionals()
        {
            var minimal = new FeasibilityReport
            {
                SchemaVersion = "1.0",
                Feasible = false,
                SampleCount = 0,
                AlgorithmProfile = "surface-defect-v1",
                GeneratedAt = "2026-12-25T08:00:00Z"
            };
            string json = FeasibilityJson.SerializeReport(minimal);
            Check("serialization: required fields present",
                json.Contains("\"schemaVersion\":\"1.0\"") && json.Contains("\"feasible\":false") && json.Contains("\"sampleCount\":0") &&
                json.Contains("\"defectTypeBreakdown\":[]") && json.Contains("\"algorithmProfile\":\"surface-defect-v1\"") &&
                json.Contains("\"generatedAt\":\"2026-12-25T08:00:00Z\""), json);
            Check("serialization: null optional fields are omitted",
                !json.Contains("scenarioId") && !json.Contains("productId") && !json.Contains("detectionRate") &&
                !json.Contains("falsePositiveRate") && !json.Contains("minDefectSizeMm") && !json.Contains("cameraSpec") &&
                !json.Contains("evidenceRefs") && !json.Contains("notes"));
            List<string> errors = SchemaErrors(json);
            Check("serialization: minimal report validates against schema", errors.Count == 0, string.Join("; ", errors));

            string explicitNulls = JsonSerializer.Serialize(minimal, FeasibilityJson.Options).Replace("\"feasible\":false", "\"feasible\":false,\"detectionRate\":null");
            using (JsonDocument doc = JsonDocument.Parse(explicitNulls))
            {
                Check("serialization: schema accepts explicit null detectionRate", doc.RootElement.GetProperty("detectionRate").ValueKind == JsonValueKind.Null);
            }
            Check("serialization: explicit null detectionRate validates", SchemaErrors(explicitNulls).Count == 0, string.Join("; ", SchemaErrors(explicitNulls)));
        }

        // ───────────────────────────── synthetic generator ─────────────────────────────

        private static void Synthetic_Generator_DeterministicAndSized()
        {
            IReadOnlyList<SyntheticSamplePlan> a = SyntheticFeasibilityGenerator.Plan(25, null, 42, 0.5, 2.0);
            IReadOnlyList<SyntheticSamplePlan> b = SyntheticFeasibilityGenerator.Plan(25, null, 42, 0.5, 2.0);
            Check("synthetic: same parameters produce the same plan",
                a.Count == 25 && a.SequenceEqual(b) && a.Select(p => p.Index).SequenceEqual(Enumerable.Range(0, 25)));
            Check("synthetic: ~25% clean samples with remaining split across default defect types",
                a.Count(p => !p.IsDefect) == 6 &&
                a.Where(p => p.IsDefect).GroupBy(p => p.DefectType).ToDictionary(g => g.Key, g => g.Count()) is var counts &&
                counts["scratch"] == 7 && counts["spot"] == 6 && counts["stain"] == 6,
                string.Join(",", a.Where(p => p.IsDefect).GroupBy(p => p.DefectType).Select(g => $"{g.Key}={g.Count()}")));
            Check("synthetic: defect samples carry the three size classes, clean samples carry none",
                a.Where(p => p.IsDefect).All(p => p.SizeMm.HasValue) &&
                a.Where(p => p.IsDefect).Select(p => p.SizeMm!.Value).Distinct().OrderBy(s => s).SequenceEqual(new[] { 0.5, 1.25, 2.0 }) &&
                a.Where(p => !p.IsDefect).All(p => p.SizeMm == null && p.Label == "good"));

            SyntheticSamplePlan scratch = a.First(p => p.IsDefect && p.DefectType == "scratch");
            byte[] first, second;
            using (Mat m1 = SyntheticFeasibilityGenerator.Render(scratch, 20.0))
            {
                m1.GetArray(out first);
                using Mat m2 = SyntheticFeasibilityGenerator.Render(scratch, 20.0);
                m2.GetArray(out second);
            }
            Check("synthetic: rendering the same plan twice is pixel-identical", first.Length == 640 * 480 && first.SequenceEqual(second));
            using (Mat m3 = SyntheticFeasibilityGenerator.Render(scratch with { Seed = scratch.Seed + 1 }, 20.0))
            {
                m3.GetArray(out byte[] third);
                Check("synthetic: a different seed renders a different image", !first.SequenceEqual(third));
            }

            Check("synthetic: edge plans handle 0/1/2 samples",
                SyntheticFeasibilityGenerator.Plan(0, null, 1, 0.5, 2.0).Count == 0 &&
                SyntheticFeasibilityGenerator.Plan(1, null, 1, 0.5, 2.0).Single() is { IsDefect: false } &&
                SyntheticFeasibilityGenerator.Plan(2, null, 1, 0.5, 2.0).Count(p => p.IsDefect) == 1);
            IReadOnlyList<SyntheticSamplePlan> singleSize = SyntheticFeasibilityGenerator.Plan(8, new[] { "dent" }, 3, 1.0, 1.0);
            Check("synthetic: equal min/max size collapses to one size class and honours custom types",
                singleSize.Where(p => p.IsDefect).All(p => p.DefectType == "dent" && p.SizeMm == 1.0) &&
                singleSize.Count(p => p.IsDefect) == 6);

            bool rejected = false;
            try { SyntheticFeasibilityGenerator.Plan(4, null, 1, 2.0, 1.0); } catch (ArgumentOutOfRangeException) { rejected = true; }
            Check("synthetic: maxSize < minSize rejected", rejected);
        }

        // ───────────────────────────── real detector runs ─────────────────────────────

        private static void Synthetic_RealDetector_Defaults_Feasible()
        {
            string artifacts = NewTempDir("synth-real");
            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = artifacts });
            var request = new FeasibilityRequest
            {
                ScenarioId = "scn_inspection_line",
                ProductId = "p_A",
                DefectSpec = new FeasibilityDefectSpec { DefectTypes = new List<string> { "scratch", "spot", "stain" }, MinSizeMm = 0.5, MaxSizeMm = 2.0 },
                AlgorithmProfile = "surface-defect-v1",
                SampleCount = 40,
                Seed = 123
            };

            FeasibilityReport report = RunValidator(validator, request);
            string json = FeasibilityJson.SerializeReport(report);
            List<string> schemaErrors = SchemaErrors(json);

            Check("synthetic real: report validates against contract schema", schemaErrors.Count == 0, string.Join("; ", schemaErrors));
            Check("synthetic real: identity/counts/profile",
                report.SchemaVersion == "1.0" && report.ScenarioId == "scn_inspection_line" && report.ProductId == "p_A" &&
                report.SampleCount == 40 && report.AlgorithmProfile == "surface-defect-v1", $"{report.SampleCount} {report.AlgorithmProfile}");
            Check("synthetic real: detector finds every defect and raises no false positives",
                report.DetectionRate == 1.0 && report.FalsePositiveRate == 0.0 && report.Feasible,
                $"det={report.DetectionRate} fp={report.FalsePositiveRate} feasible={report.Feasible}");
            Check("synthetic real: minDefectSizeMm is the smallest detected size class (0.5 mm)",
                report.MinDefectSizeMm == 0.5, report.MinDefectSizeMm?.ToString() ?? "<null>");
            Check("synthetic real: per-type breakdown covers scratch/spot/stain 10/10 each",
                report.DefectTypeBreakdown.Count == 3 &&
                report.DefectTypeBreakdown.All(b => b.Total == 10 && b.Detected == 10) &&
                report.DefectTypeBreakdown.Select(b => b.DefectType).SequenceEqual(new[] { "scratch", "spot", "stain" }),
                string.Join(", ", report.DefectTypeBreakdown.Select(b => $"{b.DefectType}:{b.Detected}/{b.Total}")));
            Check("synthetic real: cameraSpec reports synthetic resolution",
                report.CameraSpec != null && report.CameraSpec.Resolution!.SequenceEqual(new[] { 640, 480 }), report.CameraSpec?.Resolution?.Length.ToString() ?? "<null>");
            Check("synthetic real: generatedAt is UTC ISO-8601 ending in Z",
                GeneratedAtPattern.IsMatch(report.GeneratedAt) && report.GeneratedAt.EndsWith("Z"), report.GeneratedAt);
            Check("synthetic real: notes record source and evaluation counts",
                report.Notes != null && report.Notes!.Contains("Synthetic") && report.Notes.Contains("Evaluated 40 sample(s)") &&
                report.Notes.Contains("minDetectionRate=0.9"), report.Notes ?? "");
            Check("synthetic real: one evidence image per sample, all existing",
                report.EvidenceRefs != null && report.EvidenceRefs!.Count == 40 &&
                report.EvidenceRefs.All(r => r.EndsWith(".png") && File.Exists(ResolveRef(r))),
                $"refs={report.EvidenceRefs?.Count}");

            string runDir = Path.GetDirectoryName(ResolveRef(report.EvidenceRefs![0]))!;
            string runDirParent = Path.GetDirectoryName(runDir)!;
            string reportPath = Path.Combine(runDirParent, "feasibility-report.json");
            Check("synthetic real: run folder stores feasibility-report.json",
                Directory.GetFiles(runDir, "*.png").Length == 40 && File.Exists(reportPath), reportPath);
            if (File.Exists(reportPath))
            {
                FeasibilityReport? onDisk = FeasibilityJson.DeserializeReport(File.ReadAllText(reportPath));
                Check("synthetic real: stored report matches returned report",
                    onDisk != null && onDisk.GeneratedAt == report.GeneratedAt && onDisk.DetectionRate == report.DetectionRate &&
                    onDisk.SampleCount == report.SampleCount && SchemaErrors(File.ReadAllText(reportPath)).Count == 0);
            }
        }

        private static void Synthetic_AgenticProfile_IsDefault_AndFeasible()
        {
            string artifacts = NewTempDir("synth-agentic");
            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = artifacts });
            var request = new FeasibilityRequest
            {
                ScenarioId = "scn_agentic",
                DefectSpec = new FeasibilityDefectSpec { DefectTypes = new List<string> { "scratch", "spot" }, MinSizeMm = 0.5, MaxSizeMm = 2.0 },
                SampleCount = 20,
                Seed = 7
            };

            FeasibilityReport report = RunValidator(validator, request);
            Check("agentic default: omitted algorithmProfile defaults to surface-defect-v1+agentic-recheck",
                report.AlgorithmProfile == "surface-defect-v1+agentic-recheck", report.AlgorithmProfile);
            Check("agentic default: agentic recheck detects all defects with zero false positives",
                report.SampleCount == 20 && report.DetectionRate == 1.0 && report.FalsePositiveRate == 0.0 && report.Feasible,
                $"n={report.SampleCount} det={report.DetectionRate} fp={report.FalsePositiveRate} feasible={report.Feasible}");
            Check("agentic default: breakdown covers the two requested defect types",
                report.DefectTypeBreakdown.Count == 2 &&
                report.DefectTypeBreakdown.Select(b => b.DefectType).SequenceEqual(new[] { "scratch", "spot" }) &&
                report.DefectTypeBreakdown.Sum(b => b.Total) == 15 &&
                report.DefectTypeBreakdown.All(b => b.Total == b.Detected));
            Check("agentic default: report validates against schema and has 20 evidence refs",
                SchemaErrors(FeasibilityJson.SerializeReport(report)).Count == 0 && report.EvidenceRefs?.Count == 20);
        }

        // ───────────────────────────── fake-detector aggregation math ─────────────────────────────

        private static void FakeDetector_AggregationAndThresholdMath()
        {
            // Plan(40, [scratch, dent], seed 5, 1.0..3.0): 10 clean, 15 scratch (5 per size), 15 dent (5 per size).
            // Fake rule: scratch detected at size >= 2.0, dent detected at size >= 3.0, one clean sample flagged.
            IReadOnlyList<SyntheticSamplePlan> plans = SyntheticFeasibilityGenerator.Plan(40, new[] { "scratch", "dent" }, 5, 1.0, 3.0);
            int firstCleanIndex = plans.First(p => !p.IsDefect).Index;
            FeasibilityDetection Fake(Mat frame, FeasibilitySampleDescriptor s)
            {
                if (!s.IsDefect)
                    return new FeasibilityDetection(s.Index == firstCleanIndex, s.Index == firstCleanIndex ? DefectClass.Spot : DefectClass.None, 0);
                bool detected = (s.DefectType == "scratch" && s.SizeMm >= 2.0 - 1e-9) || (s.DefectType == "dent" && s.SizeMm >= 3.0 - 1e-9);
                return new FeasibilityDetection(detected, detected ? DefectClass.Scratch : DefectClass.None, detected ? 0.9 : 0);
            }

            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = "" }, Fake);
            FeasibilityRequest MakeRequest(double minDetection, double maxFp) => new()
            {
                ScenarioId = "scn_math",
                DefectSpec = new FeasibilityDefectSpec { DefectTypes = new List<string> { "scratch", "dent" }, MinSizeMm = 1.0, MaxSizeMm = 3.0 },
                AlgorithmProfile = "fake-detector",
                SampleCount = 40,
                Seed = 5,
                MinDetectionRate = minDetection,
                MaxFalsePositiveRate = maxFp
            };

            FeasibilityReport strict = RunValidator(validator, MakeRequest(0.9, 0.05));
            Check("aggregation: detectionRate = 15/30 = 0.5 and falsePositiveRate = 1/10 = 0.1",
                strict.SampleCount == 40 && strict.DetectionRate == 0.5 && strict.FalsePositiveRate == 0.1,
                $"n={strict.SampleCount} det={strict.DetectionRate} fp={strict.FalsePositiveRate}");
            Check("aggregation: per-type breakdown scratch 10/15, dent 5/15",
                strict.DefectTypeBreakdown.Count == 2 &&
                strict.DefectTypeBreakdown[0].DefectType == "scratch" && strict.DefectTypeBreakdown[0].Total == 15 && strict.DefectTypeBreakdown[0].Detected == 10 &&
                strict.DefectTypeBreakdown[1].DefectType == "dent" && strict.DefectTypeBreakdown[1].Total == 15 && strict.DefectTypeBreakdown[1].Detected == 5,
                string.Join(", ", strict.DefectTypeBreakdown.Select(b => $"{b.DefectType}:{b.Detected}/{b.Total}")));
            Check("aggregation: minDefectSizeMm = 3.0 mm for threshold 0.9 (size 2.0 rate 0.5, size 3.0 rate 1.0)",
                strict.MinDefectSizeMm == 3.0, strict.MinDefectSizeMm?.ToString() ?? "<null>");
            Check("aggregation: detection below threshold makes feasible false even though FP exceeds max too",
                !strict.Feasible && strict.AlgorithmProfile == "fake-detector");
            Check("aggregation: artifacts disabled leaves evidenceRefs empty", strict.EvidenceRefs != null && strict.EvidenceRefs!.Count == 0);
            Check("aggregation: strict report validates against schema", SchemaErrors(FeasibilityJson.SerializeReport(strict)).Count == 0);

            FeasibilityReport lenient = RunValidator(validator, MakeRequest(0.45, 0.1));
            Check("aggregation: inclusive thresholds at FP 0.1 and detection 0.5 make feasible true",
                lenient.Feasible && lenient.MinDefectSizeMm == 2.0,
                $"feasible={lenient.Feasible} minSize={lenient.MinDefectSizeMm}");

            FeasibilityReport detectionBoundary = RunValidator(validator, MakeRequest(0.51, 0.1));
            Check("thresholds: detectionRate 0.5 < 0.51 makes feasible false (min size jumps to 3.0)",
                !detectionBoundary.Feasible && detectionBoundary.MinDefectSizeMm == 3.0);

            FeasibilityReport fpBoundary = RunValidator(validator, MakeRequest(0.45, 0.099));
            Check("thresholds: falsePositiveRate 0.1 > 0.099 makes feasible false",
                !fpBoundary.Feasible && fpBoundary.DetectionRate == 0.5 && fpBoundary.FalsePositiveRate == 0.1);
        }

        // ───────────────────────────── dataset mode ─────────────────────────────

        private sealed record DatasetSampleSpec(string File, string Label, double? SizeMm, string? DefectType = null, string? RawLabel = null);

        private static string WriteDataset(string name, IEnumerable<DatasetSampleSpec> specs, int width = 64, int height = 48)
        {
            string dir = NewTempDir(name);
            Directory.CreateDirectory(Path.Combine(dir, "images"));
            var lines = new List<string>();
            foreach (DatasetSampleSpec spec in specs)
            {
                File.WriteAllBytes(Path.Combine(dir, "images", spec.File), TestImages.GrayPng(120, width, height));
                var parts = new List<string>
                {
                    $"\"file\":\"images/{spec.File}\"",
                    $"\"label\":\"{spec.RawLabel ?? spec.Label}\"",
                    "\"seed\":1"
                };
                if (spec.DefectType != null) parts.Add($"\"defectType\":\"{spec.DefectType}\"");
                if (spec.SizeMm.HasValue) parts.Add($"\"sizeMm\":{spec.SizeMm.Value.ToString("R", CultureInfo.InvariantCulture)}");
                lines.Add("{" + string.Join(",", parts) + "}");
            }
            File.WriteAllLines(Path.Combine(dir, "labels.jsonl"), lines, new UTF8Encoding(false));
            return dir;
        }

        private static void DatasetMode_RealDetector_WithSizes()
        {
            string dir = NewTempDir("dataset-real");
            string images = Path.Combine(dir, "images");
            Directory.CreateDirectory(images);
            var lines = new List<string>();
            IReadOnlyList<SyntheticSamplePlan> plans = SyntheticFeasibilityGenerator.Plan(16, new[] { "scratch", "spot", "stain" }, 77, 0.5, 2.0);
            foreach (SyntheticSamplePlan plan in plans)
            {
                string file = $"{plan.Index:D3}.png";
                using (Mat image = SyntheticFeasibilityGenerator.Render(plan, 20.0))
                    Cv2.ImWrite(Path.Combine(images, file), image);
                string sizePart = plan.SizeMm.HasValue ? $",\"sizeMm\":{plan.SizeMm.Value.ToString("R", CultureInfo.InvariantCulture)}" : "";
                lines.Add($"{{\"file\":\"images/{file}\",\"label\":\"{plan.Label}\",\"bbox\":[10,10,20,20],\"seed\":{plan.Seed}{sizePart}}}");
            }
            File.WriteAllLines(Path.Combine(dir, "labels.jsonl"), lines, new UTF8Encoding(false));

            string artifacts = NewTempDir("dataset-real-artifacts");
            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = artifacts });
            var request = new FeasibilityRequest
            {
                ScenarioId = "scn_dataset",
                DefectSpec = new FeasibilityDefectSpec { DefectTypes = new List<string> { "scratch", "spot", "stain" }, MinSizeMm = 0.5, MaxSizeMm = 2.0 },
                AlgorithmProfile = "surface-defect-v1",
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = dir }
            };

            FeasibilityReport report = RunValidator(validator, request);
            Check("dataset real: all 16 labelled samples evaluated", report.SampleCount == 16 && report.DetectionRate == 1.0 && report.FalsePositiveRate == 0.0,
                $"n={report.SampleCount} det={report.DetectionRate} fp={report.FalsePositiveRate}");
            Check("dataset real: feasible with breakdown per type 4/4 and min size 0.5",
                report.Feasible && report.DefectTypeBreakdown.Count == 3 &&
                report.DefectTypeBreakdown.All(b => b.Total == 4 && b.Detected == 4) && report.MinDefectSizeMm == 0.5,
                $"min={report.MinDefectSizeMm}");
            Check("dataset real: resolution read from images and evidence saved",
                report.CameraSpec != null && report.CameraSpec.Resolution!.SequenceEqual(new[] { 640, 480 }) &&
                report.EvidenceRefs != null && report.EvidenceRefs!.Count == 16 && report.EvidenceRefs.All(r => File.Exists(ResolveRef(r))));
            Check("dataset real: notes identify dataset source",
                report.Notes != null && report.Notes!.Contains($"Dataset '{Path.GetFileName(dir)}'"), report.Notes ?? "");
            Check("dataset real: report validates against schema", SchemaErrors(FeasibilityJson.SerializeReport(report)).Count == 0);
        }

        private static void DatasetMode_ExistingSyntheticDataset_WithFakeDetector()
        {
            string dir = NewTempDir("dataset-existing");
            DatasetManifest manifest = new SyntheticDataset().Generate(dir, total: 10, seed: 7);
            Check("dataset existing: SyntheticDataset generated 10 samples (5 good, 5 defects)",
                manifest.Total == 10 && manifest.Good == 5 && File.Exists(Path.Combine(dir, "labels.jsonl")));

            var validator = new FeasibilityValidator(
                new FeasibilityOptions { ArtifactsRoot = "" },
                (frame, sample) => new FeasibilityDetection(false, DefectClass.None, 0.0));
            var request = new FeasibilityRequest
            {
                ScenarioId = "scn_existing",
                AlgorithmProfile = "never-detects",
                SyntheticDatasetDir = dir
            };

            FeasibilityReport report = RunValidator(validator, request);
            Check("dataset existing: reuses labels.jsonl layout and evaluates all 10 samples",
                report.SampleCount == 10 && report.DetectionRate == 0.0 && report.FalsePositiveRate == 0.0 && !report.Feasible,
                $"n={report.SampleCount} det={report.DetectionRate} fp={report.FalsePositiveRate}");
            Check("dataset existing: breakdown lists encountered defect types summing to the 5 defects",
                report.DefectTypeBreakdown.Count == 3 &&
                report.DefectTypeBreakdown.Select(b => b.DefectType).OrderBy(t => t).SequenceEqual(new[] { "scratch", "spot", "stain" }) &&
                report.DefectTypeBreakdown.Sum(b => b.Total) == 5 && report.DefectTypeBreakdown.All(b => b.Detected == 0),
                string.Join(", ", report.DefectTypeBreakdown.Select(b => $"{b.DefectType}:{b.Total}")));
            Check("dataset existing: no sizeMm in labels leaves minDefectSizeMm null",
                report.MinDefectSizeMm == null && report.CameraSpec?.Resolution?.SequenceEqual(new[] { 640, 480 }) == true);
            Check("dataset existing: top-level syntheticDatasetDir alias selects dataset mode",
                report.Notes != null && report.Notes!.Contains($"Dataset '{Path.GetFileName(dir)}'"));
        }

        private static void DatasetMode_FakeDetector_MinSizeThreshold()
        {
            string dir = WriteDataset("dataset-sizing", new[]
            {
                new DatasetSampleSpec("g1.png", "good", null),
                new DatasetSampleSpec("g2.png", "good", null),
                new DatasetSampleSpec("a.png", "scratch", 1.0),
                new DatasetSampleSpec("b.png", "scratch", 1.0),
                new DatasetSampleSpec("c.png", "scratch", 2.0),
                new DatasetSampleSpec("d.png", "scratch", 2.0),
                new DatasetSampleSpec("e.png", "scratch", 3.0),
                new DatasetSampleSpec("f.png", "scratch", 3.0),
                new DatasetSampleSpec("g.png", "dent", 2.0),
                new DatasetSampleSpec("h.png", "defect", 3.0, DefectType: "dent")
            });

            var validator = new FeasibilityValidator(
                new FeasibilityOptions { ArtifactsRoot = "" },
                (frame, sample) => new FeasibilityDetection(sample.IsDefect && sample.SizeMm >= 2.0 - 1e-9, DefectClass.Scratch, 0.8));

            FeasibilityRequest MakeRequest(double minDetection, int? sampleCount = null) => new()
            {
                DefectSpec = new FeasibilityDefectSpec { DefectTypes = new List<string> { "dent", "scratch" } },
                AlgorithmProfile = "size-threshold-fake",
                SampleCount = sampleCount,
                MinDetectionRate = minDetection,
                MaxFalsePositiveRate = 0.05,
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = dir }
            };

            FeasibilityReport relaxed = RunValidator(validator, MakeRequest(0.7));
            Check("dataset sizing: overall detectionRate 6/8 = 0.75, FP 0/2 = 0.0, feasible true",
                relaxed.SampleCount == 10 && relaxed.DetectionRate == 0.75 && relaxed.FalsePositiveRate == 0.0 && relaxed.Feasible,
                $"n={relaxed.SampleCount} det={relaxed.DetectionRate} fp={relaxed.FalsePositiveRate} feasible={relaxed.Feasible}");
            Check("dataset sizing: explicit defectTypes order is preserved (dent before scratch)",
                relaxed.DefectTypeBreakdown.Count == 2 &&
                relaxed.DefectTypeBreakdown[0].DefectType == "dent" && relaxed.DefectTypeBreakdown[0].Total == 2 && relaxed.DefectTypeBreakdown[0].Detected == 2 &&
                relaxed.DefectTypeBreakdown[1].DefectType == "scratch" && relaxed.DefectTypeBreakdown[1].Total == 6 && relaxed.DefectTypeBreakdown[1].Detected == 4,
                string.Join(", ", relaxed.DefectTypeBreakdown.Select(b => $"{b.DefectType}:{b.Detected}/{b.Total}")));
            Check("dataset sizing: minDefectSizeMm = 2.0 mm (size 1.0 rate 0.0, size 2.0 rate 1.0)",
                relaxed.MinDefectSizeMm == 2.0, relaxed.MinDefectSizeMm?.ToString() ?? "<null>");
            Check("dataset sizing: custom label 'defect' + defectType 'dent' counted as dent",
                relaxed.DefectTypeBreakdown[0].Total == 2 && relaxed.DefectTypeBreakdown[0].Detected == 2);
            Check("dataset sizing: report validates against schema", SchemaErrors(FeasibilityJson.SerializeReport(relaxed)).Count == 0);

            FeasibilityReport strict = RunValidator(validator, MakeRequest(0.8));
            Check("dataset sizing: detectionRate 0.75 < 0.8 makes feasible false, min size still 2.0 (rate 1.0 >= 0.8)",
                !strict.Feasible && strict.MinDefectSizeMm == 2.0);

            FeasibilityReport limited = RunValidator(validator, MakeRequest(0.7, sampleCount: 4));
            Check("dataset sizing: sampleCount limits evaluation to the first N labels",
                limited.SampleCount == 4 && limited.DetectionRate == 0.0 && limited.FalsePositiveRate == 0.0 && !limited.Feasible &&
                limited.DefectTypeBreakdown.Count == 2 &&
                limited.DefectTypeBreakdown[0].DefectType == "dent" && limited.DefectTypeBreakdown[0].Total == 0 &&
                limited.DefectTypeBreakdown[1].DefectType == "scratch" && limited.DefectTypeBreakdown[1].Total == 2 &&
                limited.DefectTypeBreakdown[1].Detected == 0,
                $"n={limited.SampleCount} breakdown={string.Join(",", limited.DefectTypeBreakdown.Select(b => $"{b.DefectType}:{b.Total}"))}");
        }

        private static void Thresholds_AreInclusive()
        {
            var specs = new List<DatasetSampleSpec>();
            for (int i = 0; i < 10; i++) specs.Add(new DatasetSampleSpec($"d{i:D2}.png", "scratch", 1.0));
            for (int i = 0; i < 20; i++) specs.Add(new DatasetSampleSpec($"g{i:D2}.png", "good", null));
            string dir = WriteDataset("dataset-boundary", specs);

            string? skipDefectId = null;
            int flagGoodCount = 0;
            int goodSeen = 0;
            FeasibilityDetector detector = (frame, s) =>
            {
                if (!s.IsDefect)
                {
                    bool fp = goodSeen++ < flagGoodCount;
                    return new FeasibilityDetection(fp, fp ? DefectClass.Spot : DefectClass.None, 0);
                }
                bool detected = skipDefectId == null || !string.Equals(s.Id, skipDefectId, StringComparison.OrdinalIgnoreCase);
                return new FeasibilityDetection(detected, detected ? DefectClass.Scratch : DefectClass.None, 0.9);
            };

            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = "" }, detector);
            FeasibilityRequest MakeRequest(double minDetection, double maxFp) => new()
            {
                DefectSpec = new FeasibilityDefectSpec { DefectTypes = new List<string> { "scratch" }, MinSizeMm = 1.0, MaxSizeMm = 1.0 },
                AlgorithmProfile = "boundary-fake",
                MinDetectionRate = minDetection,
                MaxFalsePositiveRate = maxFp,
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = dir }
            };

            flagGoodCount = 1;
            skipDefectId = null;
            FeasibilityReport fpExact = RunValidator(validator, MakeRequest(1.0, 0.05));
            Check("boundary: detectionRate 1.0 >= 1.0 and falsePositiveRate 0.05 <= 0.05 is feasible",
                fpExact.DetectionRate == 1.0 && fpExact.FalsePositiveRate == 0.05 && fpExact.Feasible,
                $"det={fpExact.DetectionRate} fp={fpExact.FalsePositiveRate} feasible={fpExact.Feasible}");

            goodSeen = 0;
            FeasibilityReport fpOver = RunValidator(validator, MakeRequest(1.0, 0.049));
            Check("boundary: falsePositiveRate 0.05 > 0.049 makes feasible false",
                fpOver.DetectionRate == 1.0 && fpOver.FalsePositiveRate == 0.05 && !fpOver.Feasible);

            flagGoodCount = 0;
            skipDefectId = "images/d00.png";
            goodSeen = 0;
            FeasibilityReport detExact = RunValidator(validator, MakeRequest(0.9, 0.05));
            Check("boundary: detectionRate 0.9 >= 0.9 and minDefectSizeMm 1.0 is feasible",
                detExact.DetectionRate == 0.9 && detExact.FalsePositiveRate == 0.0 && detExact.MinDefectSizeMm == 1.0 && detExact.Feasible,
                $"det={detExact.DetectionRate} min={detExact.MinDefectSizeMm} feasible={detExact.Feasible}");

            goodSeen = 0;
            FeasibilityReport detBelow = RunValidator(validator, MakeRequest(0.9001, 0.05));
            Check("boundary: detectionRate 0.9 < 0.9001 makes feasible false and minDefectSizeMm null",
                detBelow.DetectionRate == 0.9 && detBelow.MinDefectSizeMm == null && !detBelow.Feasible,
                $"det={detBelow.DetectionRate} min={detBelow.MinDefectSizeMm?.ToString() ?? "<null>"}");
        }

        // ───────────────────────────── empty / insufficient ─────────────────────────────

        private static void EmptyAndInsufficientSamples()
        {
            string artifacts = NewTempDir("insufficient");
            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = artifacts }, DetectLabelOnly);

            FeasibilityReport zero = RunValidator(validator, new FeasibilityRequest { ScenarioId = "scn_zero", SampleCount = 0, Seed = 1 });
            string zeroJson = FeasibilityJson.SerializeReport(zero);
            Check("insufficient: zero synthetic samples yield a schema-valid infeasible report",
                zero.SampleCount == 0 && !zero.Feasible && zero.DetectionRate == null && zero.FalsePositiveRate == null &&
                zero.MinDefectSizeMm == null && zero.DefectTypeBreakdown.Count == 0 && zero.EvidenceRefs != null && zero.EvidenceRefs!.Count == 0 &&
                SchemaErrors(zeroJson).Count == 0, $"n={zero.SampleCount} feasible={zero.Feasible}");
            Check("insufficient: zero-sample report explains the requirement and omits null rates",
                zero.Notes != null && zero.Notes!.Contains("No samples were evaluated") &&
                !zeroJson.Contains("detectionRate") && !zeroJson.Contains("falsePositiveRate"));
            Check("insufficient: empty run still writes a report file",
                Directory.GetFiles(artifacts, "feasibility-report.json", SearchOption.AllDirectories).Length == 1);

            FeasibilityReport single = RunValidator(validator, new FeasibilityRequest { ScenarioId = "scn_one", SampleCount = 1, Seed = 1 });
            Check("insufficient: single clean sample gives FP 0.0, null detectionRate, feasible false",
                single.SampleCount == 1 && single.DetectionRate == null && single.FalsePositiveRate == 0.0 &&
                single.DefectTypeBreakdown.Count == 0 && !single.Feasible &&
                single.Notes != null && single.Notes!.Contains("requires both defect and clean samples"),
                $"det={single.DetectionRate?.ToString() ?? "null"} fp={single.FalsePositiveRate} feasible={single.Feasible}");

            string defectsOnlyDir = WriteDataset("only-defects", new[]
            {
                new DatasetSampleSpec("a.png", "scratch", 1.0),
                new DatasetSampleSpec("b.png", "scratch", 1.0),
                new DatasetSampleSpec("c.png", "scratch", 1.0)
            });
            FeasibilityReport defectsOnly = RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = defectsOnlyDir }
            });
            string defectsJson = FeasibilityJson.SerializeReport(defectsOnly);
            Check("insufficient: defect-only dataset measures detectionRate 1.0 but feasible false with null FP",
                defectsOnly.SampleCount == 3 && defectsOnly.DetectionRate == 1.0 && defectsOnly.FalsePositiveRate == null &&
                !defectsOnly.Feasible && !defectsJson.Contains("falsePositiveRate") &&
                defectsOnly.DefectTypeBreakdown.Single().Detected == 3 && SchemaErrors(defectsJson).Count == 0,
                $"det={defectsOnly.DetectionRate} fp={defectsOnly.FalsePositiveRate?.ToString() ?? "null"} feasible={defectsOnly.Feasible}");

            string cleanOnlyDir = WriteDataset("only-clean", new[]
            {
                new DatasetSampleSpec("a.png", "good", null),
                new DatasetSampleSpec("b.png", "good", null),
                new DatasetSampleSpec("c.png", "good", null)
            });
            FeasibilityReport cleanOnly = RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = cleanOnlyDir }
            });
            Check("insufficient: clean-only dataset measures FP 0.0 but detectionRate null and feasible false",
                cleanOnly.SampleCount == 3 && cleanOnly.DetectionRate == null && cleanOnly.FalsePositiveRate == 0.0 &&
                cleanOnly.DefectTypeBreakdown.Count == 0 && !cleanOnly.Feasible && SchemaErrors(FeasibilityJson.SerializeReport(cleanOnly)).Count == 0);

            string emptyLabelsDir = NewTempDir("empty-labels");
            File.WriteAllText(Path.Combine(emptyLabelsDir, "labels.jsonl"), "", new UTF8Encoding(false));
            FeasibilityReport emptyLabels = RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = emptyLabelsDir }
            });
            Check("insufficient: empty labels.jsonl yields sampleCount 0 and feasible false",
                emptyLabels.SampleCount == 0 && !emptyLabels.Feasible && emptyLabels.DetectionRate == null &&
                emptyLabels.Notes != null && emptyLabels.Notes!.Contains("No samples were evaluated"));

            string missingDir = NewTempDir("missing-image");
            Directory.CreateDirectory(Path.Combine(missingDir, "images"));
            File.WriteAllBytes(Path.Combine(missingDir, "images", "ok.png"), TestImages.GrayPng(120, 16, 16));
            File.WriteAllLines(Path.Combine(missingDir, "labels.jsonl"), new[]
            {
                "{\"file\":\"images/missing.png\",\"label\":\"scratch\",\"seed\":1,\"sizeMm\":1.0}",
                "{\"file\":\"images/ok.png\",\"label\":\"good\",\"seed\":2}"
            }, new UTF8Encoding(false));
            FeasibilityReport missingImage = RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = missingDir }
            });
            Check("insufficient: missing sample file is skipped and reported in notes",
                missingImage.SampleCount == 1 && missingImage.DetectionRate == null && missingImage.FalsePositiveRate == 0.0 &&
                !missingImage.Feasible && missingImage.Notes != null && missingImage.Notes!.Contains("1 missing/unreadable sample file(s) were skipped"),
                missingImage.Notes ?? "");

            string limitDir = WriteDataset("limit", new[]
            {
                new DatasetSampleSpec("g0.png", "good", null),
                new DatasetSampleSpec("d1.png", "scratch", 1.0),
                new DatasetSampleSpec("d2.png", "scratch", 1.0),
                new DatasetSampleSpec("g3.png", "good", null),
                new DatasetSampleSpec("g4.png", "good", null)
            });
            FeasibilityReport limited = RunValidator(validator, new FeasibilityRequest
            {
                SampleCount = 3,
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = limitDir }
            });
            Check("insufficient: dataset sampleCount 3 evaluates good + 2 scratch samples",
                limited.SampleCount == 3 && limited.DetectionRate == 1.0 && limited.FalsePositiveRate == 0.0 && limited.Feasible &&
                limited.DefectTypeBreakdown.Single(b => b.DefectType == "scratch") is { Total: 2, Detected: 2 });

            FeasibilityReport zeroLimit = RunValidator(validator, new FeasibilityRequest
            {
                SampleCount = 0,
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = limitDir }
            });
            Check("insufficient: dataset sampleCount 0 evaluates nothing", zeroLimit.SampleCount == 0 && !zeroLimit.Feasible);

            var noArtifactsValidator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = "" }, DetectLabelOnly);
            FeasibilityReport noArtifacts = RunValidator(noArtifactsValidator, new FeasibilityRequest { SampleCount = 8, Seed = 2 });
            Check("insufficient: artifacts disabled produces no evidence refs",
                noArtifacts.EvidenceRefs != null && noArtifacts.EvidenceRefs!.Count == 0 && noArtifacts.SampleCount == 8 && noArtifacts.Feasible);
        }

        // ───────────────────────────── validation errors ─────────────────────────────

        private static string ExpectValidationError(Func<FeasibilityReport> action, string expectedCode)
        {
            try
            {
                action();
                return "<no exception>";
            }
            catch (FeasibilityValidationException ex)
            {
                return ex.Code == expectedCode ? expectedCode : $"{ex.Code} (expected {expectedCode}): {ex.Message}";
            }
            catch (Exception ex)
            {
                return $"{ex.GetType().Name}: {ex.Message}";
            }
        }

        private static void ValidationErrors_AreReported()
        {
            var validator = new FeasibilityValidator(new FeasibilityOptions
            {
                ArtifactsRoot = "",
                CameraMaxRetries = 0,
                CameraRequestTimeout = TimeSpan.FromMilliseconds(500)
            }, DetectLabelOnly);

            string Code(FeasibilityRequest request) => ExpectValidationError(() => RunValidator(validator, request), "invalid_request");

            string e1 = Code(new FeasibilityRequest { SampleCount = -1 });
            Check("validation: negative sampleCount rejected", e1 == "invalid_request", e1);
            string e2 = Code(new FeasibilityRequest { SampleCount = 4, MinDetectionRate = 1.2 });
            Check("validation: minDetectionRate > 1 rejected", e2 == "invalid_request", e2);
            string e3 = Code(new FeasibilityRequest { SampleCount = 4, MaxFalsePositiveRate = -0.01 });
            Check("validation: maxFalsePositiveRate < 0 rejected", e3 == "invalid_request", e3);
            string e4 = Code(new FeasibilityRequest { SampleCount = 4, DefectSpec = new FeasibilityDefectSpec { MinSizeMm = 2.0, MaxSizeMm = 1.0 } });
            Check("validation: defectSpec minSizeMm > maxSizeMm rejected", e4 == "invalid_request", e4);
            string e5 = Code(new FeasibilityRequest { SampleCount = 4, DefectSpec = new FeasibilityDefectSpec { MinSizeMm = 0, MaxSizeMm = 1.0 } });
            Check("validation: defectSpec minSizeMm <= 0 rejected", e5 == "invalid_request", e5);
            string e6 = Code(new FeasibilityRequest { SampleCount = 4, ScenarioId = new string('s', 129) });
            Check("validation: scenarioId longer than 128 rejected", e6 == "invalid_request", e6);
            string e7 = Code(new FeasibilityRequest { SampleCount = 4, AlgorithmProfile = new string('p', 129) });
            Check("validation: algorithmProfile longer than 128 rejected", e7 == "invalid_request", e7);
            string e8 = Code(new FeasibilityRequest { SampleCount = 4, CameraSource = new FeasibilityCameraSource { Type = "webcam" } });
            Check("validation: unknown cameraSource.type rejected", e8 == "invalid_request", e8);
            string e9 = Code(new FeasibilityRequest { CameraSource = new FeasibilityCameraSource { Type = "cameraBridge", BaseUrl = "not a url" } });
            Check("validation: cameraBridge without absolute http(s) baseUrl rejected", e9 == "invalid_request", e9);
            string e10 = Code(new FeasibilityRequest { SampleCount = 4, CameraSpec = new FeasibilityCameraSpec { Resolution = new[] { 0, 720 } } });
            Check("validation: cameraSpec resolution zero rejected", e10 == "invalid_request", e10);
            string e11 = Code(new FeasibilityRequest { SampleCount = 4, CameraSpec = new FeasibilityCameraSpec { FocalLengthMm = -1 } });
            Check("validation: cameraSpec focalLengthMm negative rejected", e11 == "invalid_request", e11);
            string e12 = Code(new FeasibilityRequest { SampleCount = 4, DefectSpec = new FeasibilityDefectSpec { DefectTypes = new List<string> { " ", "" } } });
            Check("validation: defectTypes with only blanks rejected", e12 == "invalid_request", e12);

            string missingDir = Path.Combine(_tempRoot, "does-not-exist-" + Guid.NewGuid().ToString("N")[..6]);
            string e13 = ExpectValidationError(() => RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = missingDir }
            }), "dataset_not_found");
            Check("validation: missing dataset directory reports dataset_not_found", e13 == "dataset_not_found", e13);

            string noLabelsDir = NewTempDir("no-labels");
            string e14 = ExpectValidationError(() => RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = noLabelsDir }
            }), "dataset_labels_missing");
            Check("validation: dataset without labels.jsonl reports dataset_labels_missing", e14 == "dataset_labels_missing", e14);

            string badJsonDir = NewTempDir("bad-labels");
            File.WriteAllText(Path.Combine(badJsonDir, "labels.jsonl"), "{not json}\n", new UTF8Encoding(false));
            string e15 = ExpectValidationError(() => RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = badJsonDir }
            }), "dataset_labels_invalid");
            Check("validation: malformed labels line reports dataset_labels_invalid", e15 == "dataset_labels_invalid", e15);

            string noFileDir = NewTempDir("labels-no-file");
            File.WriteAllText(Path.Combine(noFileDir, "labels.jsonl"), "{\"label\":\"good\"}\n", new UTF8Encoding(false));
            string e16 = ExpectValidationError(() => RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource { Type = "dataset", DatasetDir = noFileDir }
            }), "dataset_labels_invalid");
            Check("validation: label without file reports dataset_labels_invalid", e16 == "dataset_labels_invalid", e16);

            int closedPort;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }
            string e17 = ExpectValidationError(() => RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource { Type = "cameraBridge", BaseUrl = $"http://127.0.0.1:{closedPort}", FrameCount = 1 }
            }), "camera_bridge_error");
            Check("validation: unreachable CameraBridge reports camera_bridge_error", e17 == "camera_bridge_error", e17);
        }

        // ───────────────────────────── live CameraBridge mode ─────────────────────────────

        private static void LiveCameraBridge_Source_LabeledAndUnlabelled()
        {
            using var server = new FakeCameraBridgeServer();
            server.IntrinsicsJson = Encoding.UTF8.GetBytes(TestImages.IntrinsicsJson(1280, 720, 900, 900, 640, 360, includeOptionalFields: true));
            server.Start();

            string artifacts = NewTempDir("live-fake");
            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = artifacts, CameraMaxRetries = 0 }, DetectLabelOnly);

            FeasibilityReport labelled = RunValidator(validator, new FeasibilityRequest
            {
                ScenarioId = "scn_live",
                ProductId = "p_live",
                CameraSource = new FeasibilityCameraSource
                {
                    Type = "cameraBridge",
                    BaseUrl = server.BaseUrl,
                    FrameCount = 4,
                    Labels = new List<string> { "scratch", "good", "scratch", "good" }
                }
            });
            Check("live: labelled frames are evaluated through the paired capture",
                labelled.SampleCount == 4 && labelled.DetectionRate == 1.0 && labelled.FalsePositiveRate == 0.0 && labelled.Feasible &&
                labelled.DefectTypeBreakdown.Single() is { DefectType: "scratch", Total: 2, Detected: 2 },
                $"n={labelled.SampleCount} det={labelled.DetectionRate} fp={labelled.FalsePositiveRate}");
            Check("live: cameraSpec filled from intrinsics (model/focal/working/resolution)",
                labelled.CameraSpec != null && labelled.CameraSpec.Model == "virtual-cam-12mm-1/2.8in" &&
                labelled.CameraSpec.FocalLengthMm == 12 && labelled.CameraSpec.WorkingDistanceMm == 800 &&
                labelled.CameraSpec.Resolution!.SequenceEqual(new[] { 1280, 720 }),
                labelled.CameraSpec?.Model ?? "<null>");
            Check("live: JPEG evidence saved per frame and notes describe the live source",
                labelled.EvidenceRefs != null && labelled.EvidenceRefs!.Count == 4 &&
                labelled.EvidenceRefs.All(r => r.EndsWith(".jpg") && File.Exists(ResolveRef(r))) &&
                labelled.Notes != null && labelled.Notes!.Contains("Live CameraBridge source") && labelled.Notes.Contains("4 frame(s)"),
                labelled.Notes ?? "");
            Check("live: one intrinsics + 4 depth + 4 rgb requests issued",
                server.RequestsToIntrinsics == 1 && server.RequestsToDepth == 4 && server.RequestsToRgb == 4,
                $"intr={server.RequestsToIntrinsics} depth={server.RequestsToDepth} rgb={server.RequestsToRgb}");
            Check("live: report validates against schema", SchemaErrors(FeasibilityJson.SerializeReport(labelled)).Count == 0);

            server.ResetRequestCounters();
            FeasibilityReport unlabelled = RunValidator(validator, new FeasibilityRequest
            {
                SampleCount = 2,
                CameraBaseUrl = server.BaseUrl,
                CameraSource = new FeasibilityCameraSource { Type = "cameraBridge", FrameCount = 2 }
            });
            Check("live: unlabelled frames are captured as evidence but excluded from metrics",
                unlabelled.SampleCount == 0 && unlabelled.DetectionRate == null && unlabelled.FalsePositiveRate == null &&
                !unlabelled.Feasible && unlabelled.EvidenceRefs != null && unlabelled.EvidenceRefs!.Count == 2 &&
                unlabelled.EvidenceRefs.All(r => File.Exists(ResolveRef(r))),
                $"n={unlabelled.SampleCount} refs={unlabelled.EvidenceRefs?.Count}");
            Check("live: notes explain that ground-truth labels are required",
                unlabelled.Notes != null && unlabelled.Notes!.Contains("No cameraSource.labels were supplied") &&
                unlabelled.Notes.Contains("2 without ground-truth label"), unlabelled.Notes ?? "");
            Check("live: schema-valid infeasible report for unlabelled frames", SchemaErrors(FeasibilityJson.SerializeReport(unlabelled)).Count == 0);

            server.ResetRequestCounters();
            FeasibilityReport partial = RunValidator(validator, new FeasibilityRequest
            {
                CameraSource = new FeasibilityCameraSource
                {
                    BaseUrl = server.BaseUrl,
                    FrameCount = 3,
                    Labels = new List<string> { "scratch", "", "good" }
                }
            });
            Check("live: partially labelled frames evaluate only labelled ones",
                partial.SampleCount == 2 && partial.DetectionRate == 1.0 && partial.FalsePositiveRate == 0.0 && partial.Feasible &&
                partial.Notes != null && partial.Notes!.Contains("1 without ground-truth label") && partial.Notes.Contains("excluded from the metrics"),
                partial.Notes ?? "");

            // Real detector against distinct live JPEG frames (scratch, clean, spot, clean).
            IReadOnlyList<SyntheticSamplePlan> plans = SyntheticFeasibilityGenerator.Plan(10, new[] { "scratch", "spot" }, 31, 0.5, 2.0);
            SyntheticSamplePlan scratchPlan = plans.First(p => p.IsDefect && p.DefectType == "scratch");
            SyntheticSamplePlan spotPlan = plans.First(p => p.IsDefect && p.DefectType == "spot");
            SyntheticSamplePlan cleanPlan = plans.First(p => !p.IsDefect);
            byte[] JpegOf(SyntheticSamplePlan plan)
            {
                using Mat image = SyntheticFeasibilityGenerator.Render(plan, 20.0);
                return TestImages.JpegFromGrayMat(image);
            }

            using var realServer = new FakeCameraBridgeServer();
            realServer.IntrinsicsJson = Encoding.UTF8.GetBytes(TestImages.IntrinsicsJson(640, 480, 500, 500, 320, 240, includeOptionalFields: true));
            realServer.DepthPng = TestImages.DepthPng(new ushort[] { 500, 600, 700, 800 }, 2, 2);
            realServer.RgbSequence = new List<byte[]> { JpegOf(scratchPlan), JpegOf(cleanPlan), JpegOf(spotPlan), JpegOf(cleanPlan) };
            realServer.Start();

            var realValidator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = NewTempDir("live-real"), CameraMaxRetries = 0 });
            FeasibilityReport realLive = RunValidator(realValidator, new FeasibilityRequest
            {
                ScenarioId = "scn_live_real",
                AlgorithmProfile = "surface-defect-v1",
                CameraSource = new FeasibilityCameraSource
                {
                    Type = "cameraBridge",
                    BaseUrl = realServer.BaseUrl,
                    FrameCount = 4,
                    Labels = new List<string> { "scratch", "good", "spot", "good" }
                }
            });
            Check("live real: real detector classifies live JPEG frames as feasible",
                realLive.SampleCount == 4 && realLive.DetectionRate == 1.0 && realLive.FalsePositiveRate == 0.0 && realLive.Feasible &&
                realLive.DefectTypeBreakdown.Count == 2 &&
                realLive.DefectTypeBreakdown.All(b => b.Total == 1 && b.Detected == 1) &&
                realLive.CameraSpec?.Resolution?.SequenceEqual(new[] { 640, 480 }) == true,
                $"n={realLive.SampleCount} det={realLive.DetectionRate} fp={realLive.FalsePositiveRate} feasible={realLive.Feasible}");
            Check("live real: distinct RGB frames requested per capture",
                realServer.RequestsToRgb == 4 && realServer.RequestsToDepth == 4);
            Check("live real: report validates against schema", SchemaErrors(FeasibilityJson.SerializeReport(realLive)).Count == 0);
        }

        // ───────────────────────────── run service / store ─────────────────────────────

        private static void RunService_And_ReportStore()
        {
            var store = new FeasibilityReportStore(capacity: 2);
            var r1 = new FeasibilityRecord("r1", new FeasibilityReport { AlgorithmProfile = "p", GeneratedAt = "2026-01-01T00:00:00Z" }, DateTimeOffset.UtcNow);
            var r2 = new FeasibilityRecord("r2", new FeasibilityReport { AlgorithmProfile = "p", GeneratedAt = "2026-01-01T00:00:01Z" }, DateTimeOffset.UtcNow);
            var r3 = new FeasibilityRecord("r3", new FeasibilityReport { AlgorithmProfile = "p", GeneratedAt = "2026-01-01T00:00:02Z" }, DateTimeOffset.UtcNow);
            store.Add(r1);
            store.Add(r2);
            store.Add(r3);
            Check("store: capacity evicts the oldest record", store.Count == 2 && store.Get("r1") == null && store.Get("r2") != null && store.Get("r3") != null);
            Check("store: latest and recent are newest first",
                store.Latest?.Id == "r3" && store.GetRecent(10).Select(r => r.Id).SequenceEqual(new[] { "r3", "r2" }) &&
                store.GetRecent(1).Single().Id == "r3");

            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = "" }, DetectLabelOnly);
            var service = new FeasibilityRunService(validator);
            FeasibilityRecord a = Await(service.RunAsync(new FeasibilityRequest { ScenarioId = "scn_svc", SampleCount = 12, Seed = 1 }));
            FeasibilityRecord b = Await(service.RunAsync(new FeasibilityRequest { ScenarioId = "scn_svc", SampleCount = 12, Seed = 1 }));
            Check("service: runs produce unique ids and store reports",
                a.Id != b.Id && a.Id.Length == 32 && service.Store.Count == 2 && service.Store.Latest?.Id == b.Id &&
                a.Report.SampleCount == 12 && a.StoredAtUtc.Offset == TimeSpan.Zero);
            Check("service: deterministic reports match except generatedAt/ids",
                a.Report.DetectionRate == b.Report.DetectionRate && a.Report.FalsePositiveRate == b.Report.FalsePositiveRate &&
                a.Report.DefectTypeBreakdown.Count == b.Report.DefectTypeBreakdown.Count &&
                a.Report.DefectTypeBreakdown.Zip(b.Report.DefectTypeBreakdown).All(p => p.First.Total == p.Second.Total && p.First.Detected == p.Second.Detected));
        }

        // ───────────────────────────── REST API ─────────────────────────────

        private static HttpResponseMessage SendJson(HttpClient http, HttpMethod method, string url, string? json = null, string? token = null)
        {
            using var request = new HttpRequestMessage(method, url);
            if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return http.SendAsync(request).ConfigureAwait(false).GetAwaiter().GetResult();
        }

        private static string ReadBody(HttpResponseMessage response) => response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();

        private static void RestApi_FeasibilityEndpoints()
        {
            string artifacts = NewTempDir("rest-feasibility");
            var validator = new FeasibilityValidator(new FeasibilityOptions { ArtifactsRoot = artifacts }, DetectLabelOnly);
            var service = new FeasibilityRunService(validator);
            var store = new InspectionResultStore();
            using var server = new LocalApiServer(store, port: 0, token: "feas-token", feasibility: service);
            using var http = new HttpClient { BaseAddress = new Uri(server.BaseUrl), Timeout = TimeSpan.FromSeconds(20) };

            const string token = "feas-token";
            string requestJson =
                "{\"scenarioId\":\"scn_api\",\"productId\":\"p_api\"," +
                "\"defectSpec\":{\"defectTypes\":[\"scratch\",\"spot\"],\"minSizeMm\":0.5,\"maxSizeMm\":2.0}," +
                "\"algorithmProfile\":\"surface-defect-v1\",\"sampleCount\":16,\"seed\":7," +
                "\"cameraSource\":{\"type\":\"synthetic\"},\"minDetectionRate\":0.9,\"maxFalsePositiveRate\":0.05}";

            HttpResponseMessage unauthPost = SendJson(http, HttpMethod.Post, "/api/v1/feasibility", requestJson);
            Check("rest: POST feasibility requires bearer token when configured", unauthPost.StatusCode == HttpStatusCode.Unauthorized, unauthPost.StatusCode.ToString());

            HttpResponseMessage post = SendJson(http, HttpMethod.Post, "/api/v1/feasibility", requestJson, token);
            string postBody = ReadBody(post);
            string? id1 = post.Headers.TryGetValues("X-Feasibility-Id", out IEnumerable<string>? idValues) ? idValues.FirstOrDefault() : null;
            Uri? location = post.Headers.Location;
            Check("rest: POST returns 200 with report JSON and run id headers",
                post.StatusCode == HttpStatusCode.OK && !string.IsNullOrEmpty(id1) &&
                location != null && location.OriginalString == $"/api/v1/feasibility/{id1}" &&
                post.Content.Headers.ContentType?.MediaType == "application/json",
                $"{post.StatusCode} id={id1} location={location}");

            List<string> postSchemaErrors = SchemaErrors(postBody);
            FeasibilityReport? report = FeasibilityJson.DeserializeReport(postBody);
            Check("rest: POST response body is a schema-valid contract v1 report", postSchemaErrors.Count == 0, string.Join("; ", postSchemaErrors));
            Check("rest: report reflects request (scenario/product/sampleCount/profile/rates/breakdown)",
                report != null && report.ScenarioId == "scn_api" && report.ProductId == "p_api" &&
                report.SampleCount == 16 && report.AlgorithmProfile == "surface-defect-v1" &&
                report.DetectionRate == 1.0 && report.FalsePositiveRate == 0.0 && report.Feasible &&
                report.DefectTypeBreakdown.Count == 2 &&
                report.DefectTypeBreakdown[0] is { DefectType: "scratch", Total: 6, Detected: 6 } &&
                report.DefectTypeBreakdown[1] is { DefectType: "spot", Total: 6, Detected: 6 } &&
                report.MinDefectSizeMm == 0.5 && GeneratedAtPattern.IsMatch(report.GeneratedAt),
                postBody.Length > 200 ? postBody[..200] : postBody);
            Check("rest: evidence files referenced by the report exist",
                report?.EvidenceRefs != null && report!.EvidenceRefs!.Count == 16 && report.EvidenceRefs.All(r => File.Exists(ResolveRef(r))));

            HttpResponseMessage getByIdUnauth = SendJson(http, HttpMethod.Get, $"/api/v1/feasibility/{id1}");
            Check("rest: GET feasibility/{id} requires auth", getByIdUnauth.StatusCode == HttpStatusCode.Unauthorized);
            HttpResponseMessage getById = SendJson(http, HttpMethod.Get, $"/api/v1/feasibility/{id1}", token: token);
            string getByIdBody = ReadBody(getById);
            Check("rest: GET feasibility/{id} returns the stored report unchanged",
                getById.StatusCode == HttpStatusCode.OK && getByIdBody == postBody, $"{getById.StatusCode} len={getByIdBody.Length}");

            HttpResponseMessage getMissing = SendJson(http, HttpMethod.Get, "/api/v1/feasibility/deadbeef", token: token);
            Check("rest: GET unknown feasibility id returns 404 not_found",
                getMissing.StatusCode == HttpStatusCode.NotFound && ReadBody(getMissing).Contains("\"error\":\"not_found\""), getMissing.StatusCode.ToString());

            string secondRequest = requestJson.Replace("\"scn_api\"", "\"scn_api_2\"").Replace("\"seed\":7", "\"seed\":9").Replace("\"sampleCount\":16", "\"sampleCount\":12");
            HttpResponseMessage post2 = SendJson(http, HttpMethod.Post, "/api/v1/feasibility", secondRequest, token);
            string? id2 = post2.Headers.TryGetValues("X-Feasibility-Id", out IEnumerable<string>? ids2) ? ids2.FirstOrDefault() : null;
            Check("rest: second POST creates a distinct run", post2.StatusCode == HttpStatusCode.OK && !string.IsNullOrEmpty(id2) && id2 != id1,
                $"id2={id2}");

            HttpResponseMessage listLimited = SendJson(http, HttpMethod.Get, "/api/v1/feasibility?limit=1", token: token);
            string listLimitedBody = ReadBody(listLimited);
            using (JsonDocument doc = JsonDocument.Parse(listLimitedBody))
            {
                JsonElement root = doc.RootElement;
                Check("rest: GET feasibility?limit=1 returns newest-first wrapper with pure report",
                    listLimited.StatusCode == HttpStatusCode.OK && root.GetProperty("count").GetInt32() == 1 &&
                    root.GetProperty("items")[0].GetProperty("id").GetString() == id2 &&
                    root.GetProperty("items")[0].GetProperty("report").GetProperty("scenarioId").GetString() == "scn_api_2" &&
                    root.GetProperty("items")[0].TryGetProperty("storedAtUtc", out _),
                    listLimitedBody.Length > 200 ? listLimitedBody[..200] : listLimitedBody);
            }

            HttpResponseMessage listAll = SendJson(http, HttpMethod.Get, "/api/v1/feasibility", token: token);
            string listAllBody = ReadBody(listAll);
            using (JsonDocument doc = JsonDocument.Parse(listAllBody))
            {
                JsonElement items = doc.RootElement.GetProperty("items");
                Check("rest: GET feasibility lists all runs newest first",
                    listAll.StatusCode == HttpStatusCode.OK && doc.RootElement.GetProperty("count").GetInt32() == 2 &&
                    items[0].GetProperty("id").GetString() == id2 && items[1].GetProperty("id").GetString() == id1 &&
                    items[1].GetProperty("report").GetProperty("sampleCount").GetInt32() == 16);
                bool itemsValid = true;
                foreach (JsonElement item in items.EnumerateArray())
                    itemsValid &= SchemaErrors(item.GetProperty("report").GetRawText()).Count == 0;
                Check("rest: every listed report validates against schema", itemsValid);
            }

            HttpResponseMessage listUnauth = SendJson(http, HttpMethod.Get, "/api/v1/feasibility");
            Check("rest: GET feasibility list requires auth", listUnauth.StatusCode == HttpStatusCode.Unauthorized);

            HttpResponseMessage badJson = SendJson(http, HttpMethod.Post, "/api/v1/feasibility", "{not json", token);
            string badJsonBody = ReadBody(badJson);
            Check("rest: malformed JSON body returns 400 invalid_json",
                badJson.StatusCode == HttpStatusCode.BadRequest && badJsonBody.Contains("\"error\":\"invalid_json\""), badJsonBody);

            HttpResponseMessage badRequest = SendJson(http, HttpMethod.Post, "/api/v1/feasibility", "{\"sampleCount\":-3}", token);
            string badRequestBody = ReadBody(badRequest);
            Check("rest: invalid request returns 400 invalid_request with message",
                badRequest.StatusCode == HttpStatusCode.BadRequest && badRequestBody.Contains("\"error\":\"invalid_request\"") &&
                badRequestBody.Contains("\"message\":"), badRequestBody);

            HttpResponseMessage missingDataset = SendJson(http, HttpMethod.Post, "/api/v1/feasibility",
                "{\"cameraSource\":{\"type\":\"dataset\",\"datasetDir\":\"" + Path.Combine(_tempRoot, "nope-xyz").Replace("\\", "\\\\") + "\"}}", token);
            string missingBody = ReadBody(missingDataset);
            Check("rest: missing dataset returns 400 dataset_not_found",
                missingDataset.StatusCode == HttpStatusCode.BadRequest && missingBody.Contains("\"error\":\"dataset_not_found\""), missingBody);

            HttpResponseMessage wrongMethod = SendJson(http, HttpMethod.Post, "/api/v1/results", "{}", token);
            Check("rest: POST to a GET-only route returns 405", wrongMethod.StatusCode == HttpStatusCode.MethodNotAllowed, wrongMethod.StatusCode.ToString());

            HttpResponseMessage openapi = SendJson(http, HttpMethod.Get, "/openapi.json");
            string openapiBody = ReadBody(openapi);
            Check("rest: OpenAPI document lists feasibility paths and schemas",
                openapi.StatusCode == HttpStatusCode.OK && openapiBody.Contains("/api/v1/feasibility") &&
                openapiBody.Contains("/api/v1/feasibility/{id}") && openapiBody.Contains("FeasibilityReport") &&
                openapiBody.Contains("FeasibilityRequest"),
                $"len={openapiBody.Length}");

            HttpResponseMessage options = SendJson(http, HttpMethod.Options, "/api/v1/feasibility");
            bool allowPost = options.Headers.TryGetValues("Access-Control-Allow-Methods", out IEnumerable<string>? methods) &&
                             methods.Any(m => m.Contains("POST"));
            Check("rest: OPTIONS preflight still returns 204 and allows POST", options.StatusCode == HttpStatusCode.NoContent && allowPost,
                $"{options.StatusCode} allowPost={allowPost}");

            // Concurrent runs must not collide (unique ids, both stored, schema-valid).
            Task<HttpResponseMessage> c1 = SendJsonAsync(http, "/api/v1/feasibility", requestJson, token);
            Task<HttpResponseMessage> c2 = SendJsonAsync(http, "/api/v1/feasibility", secondRequest, token);
            Task.WaitAll(c1, c2);
            string? cid1 = c1.Result.Headers.TryGetValues("X-Feasibility-Id", out IEnumerable<string>? cv1) ? cv1.FirstOrDefault() : null;
            string? cid2 = c2.Result.Headers.TryGetValues("X-Feasibility-Id", out IEnumerable<string>? cv2) ? cv2.FirstOrDefault() : null;
            Check("rest: concurrent POSTs both succeed with distinct ids",
                c1.Result.StatusCode == HttpStatusCode.OK && c2.Result.StatusCode == HttpStatusCode.OK &&
                !string.IsNullOrEmpty(cid1) && !string.IsNullOrEmpty(cid2) && cid1 != cid2 && service.Store.Count == 4,
                $"count={service.Store.Count}");
            Check("rest: concurrent reports validate against schema",
                SchemaErrors(ReadBody(c1.Result)).Count == 0 && SchemaErrors(ReadBody(c2.Result)).Count == 0);

            HttpResponseMessage oversized = SendJson(http, HttpMethod.Post, "/api/v1/feasibility",
                "{\"pad\":\"" + new string('x', 1024 * 1024 + 16) + "\"}", token);
            Check("rest: body over 1 MB returns 413", (int)oversized.StatusCode == 413, oversized.StatusCode.ToString());
        }

        private static Task<HttpResponseMessage> SendJsonAsync(HttpClient http, string url, string json, string token)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return http.SendAsync(request);
        }

        private static void IntegrationHub_ExposesFeasibility()
        {
            string artifacts = NewTempDir("hub-feasibility");
            var config = new IntegrationConfig
            {
                DeviceId = "feas-hub",
                Api = new ApiConfig { Enabled = true, Port = 0, Token = "" },
                Webhook = new WebhookConfig(),
                Mqtt = new MqttConfig { Enabled = false },
                Audit = new AuditConfig { Enabled = false },
                Feasibility = new FeasibilityConfig { ArtifactsRoot = artifacts, DefaultSampleCount = 6 }
            };
            using var hub = new IntegrationHub(config);
            Check("hub: creates feasibility service and loopback API",
                hub.Feasibility != null && hub.ApiBaseUrl != null && hub.Feasibility!.Validator != null, hub.ApiBaseUrl ?? "<null>");
            if (hub.ApiBaseUrl == null) return;

            using var http = new HttpClient { BaseAddress = new Uri(hub.ApiBaseUrl), Timeout = TimeSpan.FromSeconds(20) };
            HttpResponseMessage post = SendJson(http, HttpMethod.Post, "/api/v1/feasibility",
                "{\"scenarioId\":\"scn_hub\",\"sampleCount\":6,\"seed\":3,\"defectSpec\":{\"defectTypes\":[\"scratch\"],\"minSizeMm\":0.5,\"maxSizeMm\":2.0},\"algorithmProfile\":\"surface-defect-v1\"}");
            string body = ReadBody(post);
            FeasibilityReport? report = FeasibilityJson.DeserializeReport(body);
            Check("hub: POST feasibility runs the real validator through IntegrationHub",
                post.StatusCode == HttpStatusCode.OK && report != null && report.SampleCount == 6 &&
                report.DefectTypeBreakdown.Count == 1 && report.DefectTypeBreakdown[0].DefectType == "scratch" &&
                SchemaErrors(body).Count == 0,
                $"status={post.StatusCode} sampleCount={report?.SampleCount}");
            Check("hub: report stored in the hub feasibility store",
                hub.Feasibility!.Store.Count == 1 && hub.Feasibility.Store.Latest?.Report.ScenarioId == "scn_hub");
        }

        // ───────────────────────────── helpers ─────────────────────────────

        private static string ResolveRef(string reference)
            => Path.IsPathRooted(reference) ? reference.Replace('/', Path.DirectorySeparatorChar) : Path.Combine(Environment.CurrentDirectory, reference.Replace('/', Path.DirectorySeparatorChar));

        /// <summary>Validates a report JSON string against the copied contract schema using the Draft 2020-12 subset the schema uses.</summary>
        private static List<string> SchemaErrors(string instanceJson)
        {
            string schemaPath = FixturePath("feasibility-report.v1.schema.json");
            using JsonDocument schemaDoc = JsonDocument.Parse(File.ReadAllText(schemaPath));
            using JsonDocument instanceDoc = JsonDocument.Parse(instanceJson);
            var errors = new List<string>();
            ValidateNode(schemaDoc.RootElement, instanceDoc.RootElement, "$", errors);
            return errors;
        }

        private static void ValidateNode(JsonElement schema, JsonElement instance, string path, List<string> errors)
        {
            if (schema.TryGetProperty("const", out JsonElement constValue))
            {
                bool equal = constValue.ValueKind == JsonValueKind.String
                    ? instance.ValueKind == JsonValueKind.String && instance.GetString() == constValue.GetString()
                    : instance.GetRawText() == constValue.GetRawText();
                if (!equal) errors.Add($"{path}: expected const {constValue.GetRawText()}");
            }

            if (schema.TryGetProperty("type", out JsonElement typeElement))
            {
                var allowed = new HashSet<string>();
                if (typeElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement t in typeElement.EnumerateArray()) allowed.Add(t.GetString()!);
                }
                else
                {
                    allowed.Add(typeElement.GetString()!);
                }
                string actual = KindOf(instance);
                bool ok = allowed.Contains(actual) || (actual == "integer" && allowed.Contains("number"));
                if (!ok)
                {
                    errors.Add($"{path}: type '{actual}' not in [{string.Join(",", allowed)}]");
                    return;
                }
            }

            if (schema.TryGetProperty("enum", out JsonElement enumElement))
            {
                bool matched = false;
                foreach (JsonElement option in enumElement.EnumerateArray())
                {
                    if (option.ValueKind == JsonValueKind.String && instance.ValueKind == JsonValueKind.String &&
                        option.GetString() == instance.GetString()) matched = true;
                }
                if (!matched) errors.Add($"{path}: value not in enum");
            }

            switch (instance.ValueKind)
            {
                case JsonValueKind.Object:
                {
                    if (schema.TryGetProperty("required", out JsonElement required))
                    {
                        foreach (JsonElement name in required.EnumerateArray())
                        {
                            if (!instance.TryGetProperty(name.GetString()!, out _))
                                errors.Add($"{path}: missing required '{name.GetString()}'");
                        }
                    }
                    bool hasProps = schema.TryGetProperty("properties", out JsonElement props);
                    if (schema.TryGetProperty("additionalProperties", out JsonElement additional) &&
                        additional.ValueKind == JsonValueKind.False && hasProps)
                    {
                        foreach (JsonProperty prop in instance.EnumerateObject())
                        {
                            if (!props.TryGetProperty(prop.Name, out _))
                                errors.Add($"{path}: additional property '{prop.Name}'");
                        }
                    }
                    if (hasProps)
                    {
                        foreach (JsonProperty prop in instance.EnumerateObject())
                        {
                            if (props.TryGetProperty(prop.Name, out JsonElement subSchema))
                                ValidateNode(subSchema, prop.Value, path + "." + prop.Name, errors);
                        }
                    }
                    break;
                }
                case JsonValueKind.Array:
                {
                    int count = instance.GetArrayLength();
                    if (schema.TryGetProperty("minItems", out JsonElement minItems) && count < minItems.GetInt32())
                        errors.Add($"{path}: array has {count} items, minItems {minItems.GetInt32()}");
                    if (schema.TryGetProperty("maxItems", out JsonElement maxItems) && count > maxItems.GetInt32())
                        errors.Add($"{path}: array has {count} items, maxItems {maxItems.GetInt32()}");
                    if (schema.TryGetProperty("items", out JsonElement items))
                    {
                        int index = 0;
                        foreach (JsonElement element in instance.EnumerateArray())
                        {
                            ValidateNode(items, element, $"{path}[{index}]", errors);
                            index++;
                        }
                    }
                    break;
                }
                case JsonValueKind.String:
                {
                    string value = instance.GetString()!;
                    if (schema.TryGetProperty("minLength", out JsonElement minLength) && value.Length < minLength.GetInt32())
                        errors.Add($"{path}: string length {value.Length} < minLength {minLength.GetInt32()}");
                    if (schema.TryGetProperty("maxLength", out JsonElement maxLength) && value.Length > maxLength.GetInt32())
                        errors.Add($"{path}: string length {value.Length} > maxLength {maxLength.GetInt32()}");
                    if (schema.TryGetProperty("pattern", out JsonElement pattern) && !Regex.IsMatch(value, pattern.GetString()!))
                        errors.Add($"{path}: '{value}' does not match pattern {pattern.GetString()}");
                    if (schema.TryGetProperty("format", out JsonElement format) && format.GetString() == "date-time" &&
                        !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
                        errors.Add($"{path}: '{value}' is not a date-time");
                    break;
                }
                case JsonValueKind.Number:
                {
                    double value = instance.GetDouble();
                    if (schema.TryGetProperty("minimum", out JsonElement minimum) && value < minimum.GetDouble())
                        errors.Add($"{path}: {value} < minimum {minimum.GetDouble()}");
                    if (schema.TryGetProperty("maximum", out JsonElement maximum) && value > maximum.GetDouble())
                        errors.Add($"{path}: {value} > maximum {maximum.GetDouble()}");
                    if (schema.TryGetProperty("exclusiveMinimum", out JsonElement exclusiveMin) && value <= exclusiveMin.GetDouble())
                        errors.Add($"{path}: {value} <= exclusiveMinimum {exclusiveMin.GetDouble()}");
                    break;
                }
            }
        }

        private static string KindOf(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.Object => "object",
            JsonValueKind.Array => "array",
            JsonValueKind.String => "string",
            JsonValueKind.Number => element.GetRawText().Contains('.') || element.GetRawText().Contains('e') || element.GetRawText().Contains('E') ? "number" : "integer",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            JsonValueKind.Null => "null",
            _ => "unknown"
        };
    }
}
