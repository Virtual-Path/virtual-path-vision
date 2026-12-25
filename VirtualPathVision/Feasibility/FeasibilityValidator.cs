using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using VirtualPathVision.CameraBridge;
using VirtualPathVision.Inspection;
using VirtualPathVision.Inspection.Agent;

namespace VirtualPathVision.Feasibility;

/// <summary>
/// Runs a labelled sample set through the surface-defect inspection pipeline and emits a
/// contract-v1 <see cref="FeasibilityReport"/>.
///
/// <para><b>Sample sources</b> (in precedence order): a labelled dataset folder
/// (<c>cameraSource.datasetDir</c>/<c>syntheticDatasetDir</c>: <c>labels.jsonl</c> + images, the
/// same layout as <see cref="SyntheticDataset"/> and <c>EvaluationRunner</c>, with optional
/// <c>sizeMm</c>/<c>defectType</c> per line); a live CameraBridge
/// (<c>cameraSource.baseUrl</c>/<c>cameraBaseUrl</c>; frames are captured through
/// <see cref="CameraBridgeClient"/> and optional <c>labels</c> supply ground truth); otherwise
/// the built-in deterministic <see cref="SyntheticFeasibilityGenerator"/>.</para>
///
/// <para><b>Metrics</b>: <c>detectionRate</c> = detected defect samples / all defect samples,
/// <c>falsePositiveRate</c> = flagged clean samples / all clean samples,
/// <c>defectTypeBreakdown</c> per declared defect type, <c>minDefectSizeMm</c> = smallest size
/// class whose per-class detection rate reaches <c>minDetectionRate</c>.
/// <c>feasible</c> is true only when at least one defect and one clean sample were evaluated and
/// both rate thresholds hold. Empty sample sets yield <c>feasible=false</c> with null rates
/// (not an error).</para>
///
/// <para><b>Evidence</b>: when <see cref="FeasibilityOptions.ArtifactsRoot"/> is non-empty, each
/// run writes <c>&lt;ArtifactsRoot&gt;/&lt;runId&gt;/samples/*</c> plus
/// <c>feasibility-report.json</c>; <c>evidenceRefs</c> lists the saved sample paths.</para>
/// </summary>
public sealed class FeasibilityValidator
{
    public const string DefaultAlgorithmProfile = "surface-defect-v1+agentic-recheck";
    public const double DefaultMinDefectSizeMm = 0.5;
    public const double DefaultMaxDefectSizeMm = 2.0;
    public const double DefaultMinDetectionRate = 0.9;
    public const double DefaultMaxFalsePositiveRate = 0.05;
    public const int DefaultSeed = 42;

    private readonly FeasibilityOptions _options;
    private readonly FeasibilityDetector? _customDetector;
    private readonly Func<CameraBridgeOptions, CameraBridgeClient> _clientFactory;

    public FeasibilityValidator(
        FeasibilityOptions? options = null,
        FeasibilityDetector? detector = null,
        Func<CameraBridgeOptions, CameraBridgeClient>? clientFactory = null)
    {
        _options = options ?? new FeasibilityOptions();
        if (_options.DefaultSampleCount < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "DefaultSampleCount must be >= 0.");
        if (_options.PixelsPerMm <= 0 || double.IsNaN(_options.PixelsPerMm) || double.IsInfinity(_options.PixelsPerMm))
            throw new ArgumentOutOfRangeException(nameof(options), "PixelsPerMm must be positive.");
        if (_options.MaxEvidenceRefs < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxEvidenceRefs must be >= 0.");
        if (_options.CameraRequestTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "CameraRequestTimeout must be positive.");
        if (_options.CameraMaxRetries < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "CameraMaxRetries must be >= 0.");
        _customDetector = detector;
        _clientFactory = clientFactory ?? (o => new CameraBridgeClient(o));
    }

    /// <summary>Validates the request, evaluates samples and returns the feasibility report.</summary>
    /// <exception cref="FeasibilityValidationException">Request/dataset/source validation failed.</exception>
    public async Task<FeasibilityReport> ValidateAsync(FeasibilityRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        ResolvedRequest resolved = Resolve(request);

        DateTimeOffset now = _options.TimeProvider.GetUtcNow().ToUniversalTime();
        string? outputDir = null;
        string? evidenceDir = null;
        if (!string.IsNullOrWhiteSpace(_options.ArtifactsRoot))
        {
            string runBase = SanitizeRunName(_options.RunId ?? resolved.ScenarioId ?? "run");
            string runName = $"{runBase}-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
            outputDir = Path.GetFullPath(Path.Combine(_options.ArtifactsRoot, runName));
            evidenceDir = Path.Combine(outputDir, "samples");
            Directory.CreateDirectory(evidenceDir);
        }

        var context = new RunContext(evidenceDir);
        FeasibilityDetector detect = ResolveDetector(resolved.AlgorithmProfile);

        switch (resolved.SourceType)
        {
            case "dataset":
                RunDataset(resolved, context, detect, cancellationToken);
                break;
            case "cameraBridge":
                await RunCameraBridgeAsync(resolved, context, detect, cancellationToken).ConfigureAwait(false);
                break;
            default:
                RunSynthetic(resolved, context, detect, cancellationToken);
                break;
        }

        FeasibilityReport report = BuildReport(resolved, context, now);
        if (outputDir != null)
        {
            Directory.CreateDirectory(outputDir);
            File.WriteAllText(
                Path.Combine(outputDir, "feasibility-report.json"),
                FeasibilityJson.SerializeReport(report, indented: true),
                new UTF8Encoding(false));
        }
        return report;
    }

    // ───────────────────────────── request resolution ─────────────────────────────

    private ResolvedRequest Resolve(FeasibilityRequest request)
    {
        var r = new ResolvedRequest
        {
            ScenarioId = NormalizeIdentifier(request.ScenarioId, "scenarioId"),
            ProductId = NormalizeIdentifier(request.ProductId, "productId"),
            Seed = request.Seed ?? DefaultSeed,
            MinDetectionRate = NormalizeRate(request.MinDetectionRate, DefaultMinDetectionRate, "minDetectionRate"),
            MaxFalsePositiveRate = NormalizeRate(request.MaxFalsePositiveRate, DefaultMaxFalsePositiveRate, "maxFalsePositiveRate"),
            CameraSpec = ValidateCameraSpec(request.CameraSpec)
        };

        if (request.SampleCount.HasValue && request.SampleCount.Value < 0)
            throw new FeasibilityValidationException("invalid_request", "sampleCount must be >= 0.");

        string profile = (request.AlgorithmProfile ?? string.Empty).Trim();
        if (profile.Length == 0) profile = DefaultAlgorithmProfile;
        if (profile.Length > 128)
            throw new FeasibilityValidationException("invalid_request", "algorithmProfile must be at most 128 characters.");
        r.AlgorithmProfile = profile;

        FeasibilityDefectSpec? spec = request.DefectSpec;
        if (spec?.DefectTypes != null)
        {
            var types = new List<string>();
            foreach (string rawType in spec.DefectTypes)
            {
                string name = (rawType ?? string.Empty).Trim().ToLowerInvariant();
                if (name.Length == 0) continue;
                if (name.Length > 64)
                    throw new FeasibilityValidationException("invalid_request", "defectSpec.defectTypes entries must be at most 64 characters.");
                if (!types.Contains(name, StringComparer.OrdinalIgnoreCase)) types.Add(name);
            }
            if (types.Count == 0 && spec.DefectTypes.Count > 0)
                throw new FeasibilityValidationException("invalid_request", "defectSpec.defectTypes contains no valid defect type.");
            if (types.Count > 32)
                throw new FeasibilityValidationException("invalid_request", "defectSpec.defectTypes supports at most 32 types.");
            if (types.Count > 0) r.ExplicitDefectTypes = types;
        }

        double minSize = spec?.MinSizeMm ?? DefaultMinDefectSizeMm;
        double maxSize = spec?.MaxSizeMm ?? DefaultMaxDefectSizeMm;
        bool hasMin = spec?.MinSizeMm.HasValue == true;
        bool hasMax = spec?.MaxSizeMm.HasValue == true;
        if (!hasMin && hasMax && maxSize < minSize) minSize = maxSize;
        if (hasMin && !hasMax && minSize > maxSize) maxSize = minSize;
        if (double.IsNaN(minSize) || double.IsInfinity(minSize) || minSize <= 0)
            throw new FeasibilityValidationException("invalid_request", "defectSpec.minSizeMm must be a positive number.");
        if (double.IsNaN(maxSize) || double.IsInfinity(maxSize) || maxSize < minSize)
            throw new FeasibilityValidationException("invalid_request", "defectSpec.maxSizeMm must be >= minSizeMm.");
        r.MinSizeMm = minSize;
        r.MaxSizeMm = maxSize;

        FeasibilityCameraSource? source = request.CameraSource;
        string? type = string.IsNullOrWhiteSpace(source?.Type) ? null : source!.Type!.Trim();
        string? baseUrl = FirstNonEmpty(source?.BaseUrl, request.CameraBaseUrl);
        string? datasetDir = FirstNonEmpty(source?.DatasetDir, request.SyntheticDatasetDir);

        if (type == null)
        {
            r.SourceType = datasetDir != null ? "dataset" : baseUrl != null ? "cameraBridge" : "synthetic";
        }
        else
        {
            switch (type.ToLowerInvariant())
            {
                case "synthetic":
                case "builtin":
                case "generated":
                    r.SourceType = "synthetic";
                    break;
                case "dataset":
                case "datasetdir":
                case "syntheticdataset":
                    r.SourceType = "dataset";
                    break;
                case "camerabridge":
                case "camera-bridge":
                case "camera":
                case "live":
                    r.SourceType = "cameraBridge";
                    break;
                default:
                    throw new FeasibilityValidationException(
                        "invalid_request", $"Unsupported cameraSource.type '{type}' (expected synthetic, dataset or cameraBridge).");
            }
        }

        switch (r.SourceType)
        {
            case "dataset":
                if (datasetDir == null)
                    throw new FeasibilityValidationException("invalid_request", "dataset source requires cameraSource.datasetDir (or syntheticDatasetDir).");
                if (!Directory.Exists(datasetDir))
                    throw new FeasibilityValidationException("dataset_not_found", $"Synthetic dataset directory not found: {datasetDir}");
                if (!File.Exists(Path.Combine(datasetDir, "labels.jsonl")))
                    throw new FeasibilityValidationException("dataset_labels_missing", $"Dataset directory has no labels.jsonl: {datasetDir}");
                r.DatasetDir = datasetDir;
                r.SampleCount = request.SampleCount;
                break;

            case "cameraBridge":
                if (baseUrl == null || !Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    throw new FeasibilityValidationException("invalid_request", "CameraBridge source requires an absolute http(s) baseUrl.");
                }
                r.BaseUrl = baseUrl;
                r.FrameCount = source?.FrameCount ?? request.SampleCount ?? 10;
                if (r.FrameCount < 0)
                    throw new FeasibilityValidationException("invalid_request", "cameraSource.frameCount must be >= 0.");
                if (source?.Labels != null)
                    r.LiveLabels = source.Labels.Select(l => string.IsNullOrWhiteSpace(l) ? null : l.Trim().ToLowerInvariant()).ToList();
                break;

            default:
                r.SampleCount = request.SampleCount ?? _options.DefaultSampleCount;
                break;
        }

        return r;
    }

    private static string? NormalizeIdentifier(string? value, string fieldName)
    {
        if (value == null) return null;
        string trimmed = value.Trim();
        if (trimmed.Length == 0) return null;
        if (trimmed.Length > 128)
            throw new FeasibilityValidationException("invalid_request", $"{fieldName} must be at most 128 characters.");
        return trimmed;
    }

    private static double NormalizeRate(double? value, double fallback, string fieldName)
    {
        double rate = value ?? fallback;
        if (double.IsNaN(rate) || double.IsInfinity(rate) || rate < 0.0 || rate > 1.0)
            throw new FeasibilityValidationException("invalid_request", $"{fieldName} must be between 0 and 1.");
        return rate;
    }

    private static FeasibilityCameraSpec? ValidateCameraSpec(FeasibilityCameraSpec? spec)
    {
        if (spec == null) return null;
        string? model = null;
        if (!string.IsNullOrWhiteSpace(spec.Model))
        {
            model = spec.Model.Trim();
            if (model.Length > 128)
                throw new FeasibilityValidationException("invalid_request", "cameraSpec.model must be at most 128 characters.");
        }
        if (spec.FocalLengthMm.HasValue && (double.IsNaN(spec.FocalLengthMm.Value) || double.IsInfinity(spec.FocalLengthMm.Value) || spec.FocalLengthMm.Value <= 0))
            throw new FeasibilityValidationException("invalid_request", "cameraSpec.focalLengthMm must be > 0.");
        if (spec.WorkingDistanceMm.HasValue && (double.IsNaN(spec.WorkingDistanceMm.Value) || double.IsInfinity(spec.WorkingDistanceMm.Value) || spec.WorkingDistanceMm.Value <= 0))
            throw new FeasibilityValidationException("invalid_request", "cameraSpec.workingDistanceMm must be > 0.");
        int[]? resolution = null;
        if (spec.Resolution != null)
        {
            if (spec.Resolution.Length != 2 || spec.Resolution[0] <= 0 || spec.Resolution[1] <= 0)
                throw new FeasibilityValidationException("invalid_request", "cameraSpec.resolution must be two positive integers [width, height].");
            resolution = (int[])spec.Resolution.Clone();
        }
        return new FeasibilityCameraSpec
        {
            Model = model,
            FocalLengthMm = spec.FocalLengthMm,
            WorkingDistanceMm = spec.WorkingDistanceMm,
            Resolution = resolution
        };
    }

    private static string? FirstNonEmpty(string? first, string? second)
    {
        if (!string.IsNullOrWhiteSpace(first)) return first.Trim();
        if (!string.IsNullOrWhiteSpace(second)) return second.Trim();
        return null;
    }

    // ───────────────────────────── detectors ─────────────────────────────

    private FeasibilityDetector ResolveDetector(string profile)
    {
        if (_customDetector != null) return _customDetector;

        var detector = new DefectDetector();
        if (profile.Contains("agentic", StringComparison.OrdinalIgnoreCase))
        {
            var agent = new InspectionAgent(detector, new AgentOptions());
            return (frame, sample) =>
            {
                AgentOutcome outcome = agent.Inspect(sample.Id, frame);
                bool detected = outcome.Action is LineAction.Reject or LineAction.Quarantine;
                return new FeasibilityDetection(detected, outcome.Final.Defect, outcome.Final.Score);
            };
        }

        return (frame, sample) =>
        {
            InspectionResult result = detector.Detect(frame);
            return new FeasibilityDetection(result.IsNg, result.Defect, result.Score);
        };
    }

    // ───────────────────────────── sample sources ─────────────────────────────

    private void RunSynthetic(ResolvedRequest r, RunContext ctx, FeasibilityDetector detect, CancellationToken ct)
    {
        int count = r.SampleCount ?? _options.DefaultSampleCount;
        IReadOnlyList<string> types = r.ExplicitDefectTypes ?? SyntheticFeasibilityGenerator.DefaultDefectTypes;
        IReadOnlyList<SyntheticSamplePlan> plans = SyntheticFeasibilityGenerator.Plan(
            count, types, r.Seed, r.MinSizeMm, r.MaxSizeMm);

        foreach (SyntheticSamplePlan plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            using Mat frame = SyntheticFeasibilityGenerator.Render(plan, _options.PixelsPerMm);
            int evidenceIndex = ctx.EvaluatedCount;
            var descriptor = new FeasibilitySampleDescriptor(
                evidenceIndex, $"synthetic-{plan.Index + 1:D4}", plan.Label, plan.IsDefect,
                plan.DefectType, plan.SizeMm, null);
            FeasibilityDetection detection = detect(frame, descriptor);
            ctx.Record(descriptor, detection);
            SaveEvidencePng(ctx, frame, evidenceIndex, plan.Label);
        }

        ctx.CameraSpec = MergeCameraSpec(r.CameraSpec, new FeasibilityCameraSpec
        {
            Resolution = new[] { SyntheticFeasibilityGenerator.Width, SyntheticFeasibilityGenerator.Height }
        });
        ctx.SourceNote = $"Synthetic samples generated deterministically (seed={r.Seed}, {_options.PixelsPerMm.ToString("0.##", CultureInfo.InvariantCulture)} px/mm, {count} requested).";
    }

    private void RunDataset(ResolvedRequest r, RunContext ctx, FeasibilityDetector detect, CancellationToken ct)
    {
        string dir = r.DatasetDir!;
        List<RawDatasetLabel> labels = ReadDatasetLabels(Path.Combine(dir, "labels.jsonl"));
        int limit = r.SampleCount ?? int.MaxValue;
        int skipped = 0;
        int? width = null;
        int? height = null;

        foreach (RawDatasetLabel raw in labels)
        {
            if (ctx.EvaluatedCount >= limit) break;
            ct.ThrowIfCancellationRequested();

            string relativeFile = raw.File.Trim();
            string imagePath = Path.Combine(dir, relativeFile);
            if (!File.Exists(imagePath))
            {
                skipped++;
                continue;
            }

            using Mat frame = Cv2.ImRead(imagePath, ImreadModes.Grayscale);
            if (frame.Empty())
            {
                skipped++;
                continue;
            }

            width ??= frame.Width;
            height ??= frame.Height;

            string rawLabel = (raw.Label ?? string.Empty).Trim().ToLowerInvariant();
            string? explicitType = string.IsNullOrWhiteSpace(raw.DefectType) ? null : raw.DefectType.Trim().ToLowerInvariant();
            bool isDefect = explicitType != null || !rawLabel.Equals("good", StringComparison.OrdinalIgnoreCase);
            string defectType = isDefect ? (explicitType ?? rawLabel) : "good";
            if (isDefect && (defectType.Length == 0 || defectType == "good"))
            {
                isDefect = false;
                defectType = "good";
            }

            double? sizeMm = raw.SizeMm ?? raw.DefectSizeMm;
            if (sizeMm.HasValue && (double.IsNaN(sizeMm.Value) || double.IsInfinity(sizeMm.Value) || sizeMm.Value < 0))
                throw new FeasibilityValidationException("dataset_labels_invalid", $"Sample '{relativeFile}' has an invalid sizeMm.");

            int evidenceIndex = ctx.EvaluatedCount;
            var descriptor = new FeasibilitySampleDescriptor(
                evidenceIndex, relativeFile, isDefect ? defectType : "good", isDefect, defectType, sizeMm, imagePath);
            FeasibilityDetection detection = detect(frame, descriptor);
            ctx.Record(descriptor, detection);
            SaveEvidencePng(ctx, frame, evidenceIndex, isDefect ? defectType : "good");
        }

        if (skipped > 0)
            ctx.SourceNote = $"Dataset '{Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}': {skipped} missing/unreadable sample file(s) were skipped.";
        else
            ctx.SourceNote = $"Dataset '{Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}' evaluated from labels.jsonl.";

        ctx.CameraSpec = MergeCameraSpec(r.CameraSpec, new FeasibilityCameraSpec
        {
            Resolution = width.HasValue && height.HasValue ? new[] { width.Value, height.Value } : ReadManifestResolution(dir)
        });
    }

    private async Task RunCameraBridgeAsync(ResolvedRequest r, RunContext ctx, FeasibilityDetector detect, CancellationToken ct)
    {
        var options = new CameraBridgeOptions
        {
            BaseUrl = r.BaseUrl!,
            CameraId = "cam1",
            RequestTimeout = _options.CameraRequestTimeout,
            MaxRetries = _options.CameraMaxRetries,
            RetryBaseDelay = TimeSpan.FromMilliseconds(50),
            MaxRetryDelay = TimeSpan.FromMilliseconds(500)
        };

        using CameraBridgeClient client = _clientFactory(options);
        CameraBridgeIntrinsics intrinsics;
        try
        {
            intrinsics = await client.GetIntrinsicsAsync(ct).ConfigureAwait(false);
        }
        catch (CameraBridgeException ex)
        {
            throw new FeasibilityValidationException("camera_bridge_error", "CameraBridge intrinsics request failed: " + ex.Message);
        }

        ctx.CameraSpec = MergeCameraSpec(r.CameraSpec, new FeasibilityCameraSpec
        {
            Model = intrinsics.Model,
            FocalLengthMm = intrinsics.FocalLengthMm,
            WorkingDistanceMm = intrinsics.WorkingDistanceMm,
            Resolution = new[] { intrinsics.Width, intrinsics.Height }
        });

        int frames = r.FrameCount;
        int unlabelled = 0;
        for (int i = 0; i < frames; i++)
        {
            ct.ThrowIfCancellationRequested();

            byte[] jpeg;
            try
            {
                _ = await client.GetDepthAsync(ct).ConfigureAwait(false);
                jpeg = await client.GetRgbJpegAsync(ct).ConfigureAwait(false);
            }
            catch (CameraBridgeException ex)
            {
                throw new FeasibilityValidationException("camera_bridge_error", $"CameraBridge frame {i + 1} capture failed: {ex.Message}");
            }

            string? label = r.LiveLabels != null && i < r.LiveLabels.Count ? r.LiveLabels[i] : null;
            if (string.IsNullOrEmpty(label))
            {
                unlabelled++;
                SaveEvidenceJpeg(ctx, jpeg, i, "unlabelled");
                continue;
            }

            Mat gray;
            try
            {
                gray = CameraBridgeImageCodec.DecodeGray(jpeg);
            }
            catch (InvalidDataException ex)
            {
                throw new FeasibilityValidationException("camera_bridge_error", $"CameraBridge frame {i + 1} is not a decodable image: {ex.Message}");
            }

            using (gray)
            {
                bool isDefect = !label.Equals("good", StringComparison.OrdinalIgnoreCase);
                string defectType = isDefect ? label : "good";
                int evidenceIndex = ctx.EvaluatedCount;
                var descriptor = new FeasibilitySampleDescriptor(
                    evidenceIndex, $"live-{i + 1:D4}", isDefect ? defectType : "good", isDefect, defectType, null, null);
                FeasibilityDetection detection = detect(gray, descriptor);
                ctx.Record(descriptor, detection);
                SaveEvidenceJpeg(ctx, jpeg, i, isDefect ? defectType : "good");
            }
        }

        var notes = new List<string>
        {
            $"Live CameraBridge source '{r.BaseUrl}' captured {frames} frame(s), {unlabelled} without ground-truth label."
        };
        if (r.LiveLabels == null && frames > 0)
            notes.Add("No cameraSource.labels were supplied; live frames are evidence only and metrics require labelled samples.");
        else if (unlabelled > 0)
            notes.Add("Unlabelled frames were excluded from the metrics.");
        ctx.SourceNote = string.Join(" ", notes);
    }

    private static List<RawDatasetLabel> ReadDatasetLabels(string labelsPath)
    {
        var labels = new List<RawDatasetLabel>();
        int lineNumber = 0;
        foreach (string line in File.ReadLines(labelsPath))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            RawDatasetLabel? raw;
            try
            {
                raw = JsonSerializer.Deserialize<RawDatasetLabel>(line, FeasibilityJson.Options);
            }
            catch (JsonException ex)
            {
                throw new FeasibilityValidationException("dataset_labels_invalid", $"labels.jsonl line {lineNumber}: {ex.Message}");
            }
            if (raw == null || string.IsNullOrWhiteSpace(raw.File))
                throw new FeasibilityValidationException("dataset_labels_invalid", $"labels.jsonl line {lineNumber}: 'file' is required.");
            if (string.IsNullOrWhiteSpace(raw.Label) && string.IsNullOrWhiteSpace(raw.DefectType))
                throw new FeasibilityValidationException("dataset_labels_invalid", $"labels.jsonl line {lineNumber}: 'label' is required.");
            labels.Add(raw);
        }
        return labels;
    }

    private static int[]? ReadManifestResolution(string datasetDir)
    {
        string manifestPath = Path.Combine(datasetDir, "manifest.json");
        if (!File.Exists(manifestPath)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("width", out JsonElement w) && w.TryGetInt32(out int width) && width > 0 &&
                doc.RootElement.TryGetProperty("height", out JsonElement h) && h.TryGetInt32(out int height) && height > 0)
            {
                return new[] { width, height };
            }
        }
        catch (JsonException)
        {
            // A malformed optional manifest is ignored; image dimensions remain the source of truth.
        }
        return null;
    }

    // ───────────────────────────── report assembly ─────────────────────────────

    private FeasibilityReport BuildReport(ResolvedRequest r, RunContext ctx, DateTimeOffset now)
    {
        double? detectionRate = ctx.DefectTotal > 0
            ? Math.Round((double)ctx.DefectDetected / ctx.DefectTotal, 6)
            : null;
        double? falsePositiveRate = ctx.CleanTotal > 0
            ? Math.Round((double)ctx.CleanFlagged / ctx.CleanTotal, 6)
            : null;

        bool hasDefects = ctx.DefectTotal > 0;
        bool hasClean = ctx.CleanTotal > 0;
        double rawDetection = hasDefects ? (double)ctx.DefectDetected / ctx.DefectTotal : 0.0;
        double rawFalsePositive = hasClean ? (double)ctx.CleanFlagged / ctx.CleanTotal : 0.0;
        bool feasible = hasDefects && hasClean &&
                        rawDetection + 1e-12 >= r.MinDetectionRate &&
                        rawFalsePositive <= r.MaxFalsePositiveRate + 1e-12;

        double? minDefectSizeMm = null;
        foreach (KeyValuePair<double, (int Total, int Detected)> entry in ctx.SizeStats)
        {
            if (entry.Value.Total <= 0) continue;
            double rate = (double)entry.Value.Detected / entry.Value.Total;
            if (rate + 1e-12 >= r.MinDetectionRate)
            {
                minDefectSizeMm = entry.Key;
                break;
            }
        }

        var breakdown = new List<DefectTypeBreakdown>();
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ctx.EvaluatedCount > 0 && r.ExplicitDefectTypes != null)
        {
            foreach (string type in r.ExplicitDefectTypes)
            {
                if (!included.Add(type)) continue;
                breakdown.Add(new DefectTypeBreakdown
                {
                    DefectType = type,
                    Total = ctx.TypeTotal.TryGetValue(type, out int total) ? total : 0,
                    Detected = ctx.TypeDetected.TryGetValue(type, out int detected) ? detected : 0
                });
            }
        }
        foreach (string type in ctx.TypeOrder)
        {
            if (!included.Add(type)) continue;
            breakdown.Add(new DefectTypeBreakdown
            {
                DefectType = type,
                Total = ctx.TypeTotal[type],
                Detected = ctx.TypeDetected[type]
            });
        }

        var notes = new List<string>();
        if (!string.IsNullOrEmpty(ctx.SourceNote)) notes.Add(ctx.SourceNote);
        notes.Add(string.Create(CultureInfo.InvariantCulture,
            $"Evaluated {ctx.EvaluatedCount} sample(s): {ctx.DefectTotal} defect, {ctx.CleanTotal} clean; acceptance minDetectionRate={r.MinDetectionRate:0.###}, maxFalsePositiveRate={r.MaxFalsePositiveRate:0.###}."));
        if (ctx.EvaluatedCount == 0)
        {
            notes.Add("No samples were evaluated; at least one defect sample and one clean sample are required to establish feasibility.");
        }
        else if (!hasDefects || !hasClean)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture,
                $"Feasibility requires both defect and clean samples (got {ctx.DefectTotal} defect, {ctx.CleanTotal} clean); feasible is false."));
        }
        if (hasDefects && minDefectSizeMm == null)
            notes.Add("No defect size class reached minDetectionRate (or defect samples carried no sizeMm).");

        string noteText = string.Join(" ", notes);
        if (noteText.Length > 4000) noteText = noteText[..4000];

        return new FeasibilityReport
        {
            SchemaVersion = FeasibilitySchema.Version,
            Feasible = feasible,
            ScenarioId = r.ScenarioId,
            ProductId = r.ProductId,
            SampleCount = ctx.EvaluatedCount,
            DetectionRate = detectionRate,
            FalsePositiveRate = falsePositiveRate,
            MinDefectSizeMm = minDefectSizeMm,
            DefectTypeBreakdown = breakdown,
            AlgorithmProfile = r.AlgorithmProfile,
            CameraSpec = MergeCameraSpec(null, ctx.CameraSpec),
            EvidenceRefs = new List<string>(ctx.EvidenceRefs),
            Notes = noteText,
            GeneratedAt = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
        };
    }

    private static FeasibilityCameraSpec? MergeCameraSpec(FeasibilityCameraSpec? requested, FeasibilityCameraSpec? detected)
    {
        FeasibilityCameraSpec? result = null;
        if (requested != null) result = requested.Clone();
        if (detected != null)
        {
            result ??= new FeasibilityCameraSpec();
            result.Model ??= detected.Model;
            result.FocalLengthMm ??= detected.FocalLengthMm;
            result.WorkingDistanceMm ??= detected.WorkingDistanceMm;
            result.Resolution ??= detected.Resolution;
        }
        if (result == null) return null;
        bool any = result.Model != null || result.FocalLengthMm.HasValue ||
                   result.WorkingDistanceMm.HasValue || result.Resolution != null;
        return any ? result : null;
    }

    // ───────────────────────────── evidence helpers ─────────────────────────────

    private void SaveEvidencePng(RunContext ctx, Mat gray, int index, string label)
    {
        if (ctx.EvidenceDirectory == null || !_options.SaveEvidenceImages || ctx.EvidenceRefs.Count >= _options.MaxEvidenceRefs)
            return;
        string file = Path.Combine(ctx.EvidenceDirectory, $"{index + 1:D4}-{SanitizeRunName(label)}.png");
        if (Cv2.ImWrite(file, gray))
            ctx.EvidenceRefs.Add(ToEvidenceRef(file));
    }

    private void SaveEvidenceJpeg(RunContext ctx, byte[] jpeg, int index, string label)
    {
        if (ctx.EvidenceDirectory == null || !_options.SaveEvidenceImages || ctx.EvidenceRefs.Count >= _options.MaxEvidenceRefs)
            return;
        if (jpeg.Length == 0) return;
        string file = Path.Combine(ctx.EvidenceDirectory, $"{index + 1:D4}-{SanitizeRunName(label)}.jpg");
        File.WriteAllBytes(file, jpeg);
        ctx.EvidenceRefs.Add(ToEvidenceRef(file));
    }

    private static string ToEvidenceRef(string fullPath)
    {
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, fullPath);
        if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            return relative.Replace('\\', '/');
        return fullPath.Replace('\\', '/');
    }

    internal static string SanitizeRunName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "run";
        var sb = new StringBuilder(value.Length);
        foreach (char c in value.Trim())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.') sb.Append(c);
            else if (c is ' ' or '/' or '\\' or ':') sb.Append('_');
        }
        string result = sb.ToString().Trim('.', '_');
        if (result.Length == 0) result = "run";
        return result.Length <= 64 ? result : result[..64];
    }

    // ───────────────────────────── nested types ─────────────────────────────

    private sealed class ResolvedRequest
    {
        public string? ScenarioId;
        public string? ProductId;
        public string AlgorithmProfile = DefaultAlgorithmProfile;
        public List<string>? ExplicitDefectTypes;
        public double MinSizeMm = DefaultMinDefectSizeMm;
        public double MaxSizeMm = DefaultMaxDefectSizeMm;
        public int? SampleCount;
        public int Seed = DefaultSeed;
        public double MinDetectionRate = DefaultMinDetectionRate;
        public double MaxFalsePositiveRate = DefaultMaxFalsePositiveRate;
        public string SourceType = "synthetic";
        public string? BaseUrl;
        public string? DatasetDir;
        public int FrameCount;
        public List<string?>? LiveLabels;
        public FeasibilityCameraSpec? CameraSpec;
    }

    private sealed class RawDatasetLabel
    {
        public string File { get; set; } = "";
        public string Label { get; set; } = "";
        public int[]? Bbox { get; set; }
        public int Seed { get; set; }
        public string? DefectType { get; set; }
        public double? SizeMm { get; set; }
        public double? DefectSizeMm { get; set; }
    }

    private sealed class RunContext
    {
        public RunContext(string? evidenceDirectory) => EvidenceDirectory = evidenceDirectory;

        public string? EvidenceDirectory { get; }
        public List<string> EvidenceRefs { get; } = new();
        public string? SourceNote { get; set; }
        public FeasibilityCameraSpec? CameraSpec { get; set; }

        public int EvaluatedCount { get; private set; }
        public int CleanTotal { get; private set; }
        public int CleanFlagged { get; private set; }
        public int DefectTotal { get; private set; }
        public int DefectDetected { get; private set; }
        public Dictionary<string, int> TypeTotal { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> TypeDetected { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> TypeOrder { get; } = new();
        public SortedDictionary<double, (int Total, int Detected)> SizeStats { get; } = new();

        public void Record(FeasibilitySampleDescriptor sample, FeasibilityDetection detection)
        {
            EvaluatedCount++;
            if (sample.IsDefect)
            {
                DefectTotal++;
                if (detection.Detected) DefectDetected++;

                string type = string.IsNullOrWhiteSpace(sample.DefectType) ? "unknown" : sample.DefectType;
                if (!TypeTotal.ContainsKey(type))
                {
                    TypeTotal[type] = 0;
                    TypeDetected[type] = 0;
                    TypeOrder.Add(type);
                }
                TypeTotal[type]++;
                if (detection.Detected) TypeDetected[type]++;

                if (sample.SizeMm.HasValue)
                {
                    double key = Math.Round(sample.SizeMm.Value, 4);
                    SizeStats.TryGetValue(key, out (int Total, int Detected) stat);
                    SizeStats[key] = (stat.Total + 1, stat.Detected + (detection.Detected ? 1 : 0));
                }
            }
            else
            {
                CleanTotal++;
                if (detection.Detected) CleanFlagged++;
            }
        }
    }
}
