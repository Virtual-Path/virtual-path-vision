using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;
using VirtualPathVision.Inspection;

namespace VirtualPathVision.Feasibility;

/// <summary>Feasibility report schema version (matches virtual-path-sim <c>feasibility-report.v1</c>).</summary>
public static class FeasibilitySchema
{
    public const string Version = "1.0";
}

/// <summary>Shared System.Text.Json options for feasibility requests/reports (camelCase, nulls omitted).</summary>
public static class FeasibilityJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public static string SerializeReport(FeasibilityReport report, bool indented = false)
        => JsonSerializer.Serialize(report, indented ? Indented : Options);

    public static FeasibilityReport? DeserializeReport(string json)
        => JsonSerializer.Deserialize<FeasibilityReport>(json, Options);

    public static FeasibilityRequest? DeserializeRequest(string json)
        => JsonSerializer.Deserialize<FeasibilityRequest>(json, Options);
}

/// <summary>Input for <c>POST /api/v1/feasibility</c> and <see cref="FeasibilityValidator"/>.</summary>
public sealed class FeasibilityRequest
{
    /// <summary>Scenario identifier (optional, 1..128 chars when present).</summary>
    public string? ScenarioId { get; set; }

    /// <summary>Product identifier (optional, 1..128 chars when present).</summary>
    public string? ProductId { get; set; }

    /// <summary>Defect matrix to exercise: defect types and physical size range in millimetres.</summary>
    public FeasibilityDefectSpec? DefectSpec { get; set; }

    /// <summary>Algorithm profile label recorded in the report. Default <c>surface-defect-v1+agentic-recheck</c>.</summary>
    public string? AlgorithmProfile { get; set; }

    /// <summary>
    /// Number of samples: synthetic generation count (default 30), dataset limit (absent = all) or
    /// live camera frame count. <c>0</c> evaluates no samples and yields <c>feasible=false</c>.
    /// </summary>
    public int? SampleCount { get; set; }

    /// <summary>Deterministic seed for synthetic generation and sample ordering (default 42).</summary>
    public int? Seed { get; set; }

    /// <summary>Where labelled samples come from. Empty means built-in synthetic generation.</summary>
    public FeasibilityCameraSource? CameraSource { get; set; }

    /// <summary>Convenience alias for <c>cameraSource.baseUrl</c>.</summary>
    public string? CameraBaseUrl { get; set; }

    /// <summary>Convenience alias for <c>cameraSource.datasetDir</c>.</summary>
    public string? SyntheticDatasetDir { get; set; }

    /// <summary>Minimum acceptable defect detection rate (0..1, default 0.9).</summary>
    public double? MinDetectionRate { get; set; }

    /// <summary>Maximum acceptable false-positive rate on clean samples (0..1, default 0.05).</summary>
    public double? MaxFalsePositiveRate { get; set; }

    /// <summary>Optional camera metadata override merged into the report's <c>cameraSpec</c>.</summary>
    public FeasibilityCameraSpec? CameraSpec { get; set; }
}

/// <summary>Defect matrix for synthetic generation / dataset filtering.</summary>
public sealed class FeasibilityDefectSpec
{
    /// <summary>Defect type names (for example <c>scratch</c>, <c>spot</c>, <c>stain</c>).</summary>
    public List<string>? DefectTypes { get; set; }

    /// <summary>Smallest defect size in millimetres (default 0.4).</summary>
    public double? MinSizeMm { get; set; }

    /// <summary>Largest defect size in millimetres (default 2.0).</summary>
    public double? MaxSizeMm { get; set; }
}

/// <summary>Sample source selection.</summary>
public sealed class FeasibilityCameraSource
{
    /// <summary><c>synthetic</c> (built-in deterministic generator), <c>dataset</c> (labels.jsonl folder) or <c>cameraBridge</c> (live Core camera).</summary>
    public string? Type { get; set; }

    /// <summary>CameraBridge base URL for <c>cameraBridge</c>.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Synthetic dataset folder for <c>dataset</c> (contains <c>labels.jsonl</c> and images).</summary>
    public string? DatasetDir { get; set; }

    /// <summary>Live frames to capture for <c>cameraBridge</c> (default: request sampleCount, else 10).</summary>
    public int? FrameCount { get; set; }

    /// <summary>
    /// Optional ground-truth labels for live frames (index 0 = first captured frame; <c>good</c> or a
    /// defect type). Only labelled frames enter the metrics; unlabelled frames are still captured as evidence.
    /// </summary>
    public List<string>? Labels { get; set; }
}

/// <summary>Camera metadata section of the feasibility report (contract <c>cameraSpec</c>).</summary>
public sealed class FeasibilityCameraSpec
{
    public string? Model { get; set; }
    public double? FocalLengthMm { get; set; }
    public double? WorkingDistanceMm { get; set; }
    public int[]? Resolution { get; set; }

    public FeasibilityCameraSpec Clone() => new()
    {
        Model = Model,
        FocalLengthMm = FocalLengthMm,
        WorkingDistanceMm = WorkingDistanceMm,
        Resolution = Resolution == null ? null : (int[])Resolution.Clone()
    };
}

/// <summary>Per-defect-type detection counts (contract <c>defectTypeBreakdown[]</c>).</summary>
public sealed class DefectTypeBreakdown
{
    [JsonPropertyName("defectType")]
    public string DefectType { get; set; } = "";

    [JsonPropertyName("total")]
    public int Total { get; set; }

    [JsonPropertyName("detected")]
    public int Detected { get; set; }
}

/// <summary>
/// Quality feasibility report v1. Field names/types/constraints match
/// <c>virtual-path-sim/contracts/schemas/feasibility-report.v1.schema.json</c> exactly
/// (schemaVersion "1.0", camelCase, no additional properties, generatedAt UTC ending in Z).
/// </summary>
public sealed class FeasibilityReport
{
    public string SchemaVersion { get; set; } = FeasibilitySchema.Version;
    public bool Feasible { get; set; }
    public string? ScenarioId { get; set; }
    public string? ProductId { get; set; }
    public int SampleCount { get; set; }
    public double? DetectionRate { get; set; }
    public double? FalsePositiveRate { get; set; }
    public double? MinDefectSizeMm { get; set; }
    public List<DefectTypeBreakdown> DefectTypeBreakdown { get; set; } = new();
    public string AlgorithmProfile { get; set; } = "";
    public FeasibilityCameraSpec? CameraSpec { get; set; }
    public List<string>? EvidenceRefs { get; set; }
    public string? Notes { get; set; }
    public string GeneratedAt { get; set; } = "";
}

/// <summary>Input/contract validation failure (mapped to HTTP 400 by the REST API).</summary>
public sealed class FeasibilityValidationException : Exception
{
    public FeasibilityValidationException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Descriptor of one labelled sample handed to a <see cref="FeasibilityDetector"/>.</summary>
public sealed record FeasibilitySampleDescriptor(
    int Index,
    string Id,
    string Label,
    bool IsDefect,
    string DefectType,
    double? SizeMm,
    string? SourcePath);

/// <summary>Detector verdict for one sample.</summary>
public readonly record struct FeasibilityDetection(bool Detected, DefectClass DefectClass, double Score);

/// <summary>
/// Detector hook. The default runs <see cref="DefectDetector"/> (or the agentic inspection loop
/// when the profile contains "agentic"); tests may inject a deterministic fake.
/// </summary>
public delegate FeasibilityDetection FeasibilityDetector(Mat frame, FeasibilitySampleDescriptor sample);

/// <summary>Tuning knobs for <see cref="FeasibilityValidator"/>.</summary>
public sealed class FeasibilityOptions
{
    /// <summary>Root under which per-run evidence folders (<c>&lt;runId&gt;/samples/*.png</c>) are written. Empty disables artifact output.</summary>
    public string ArtifactsRoot { get; set; } = System.IO.Path.Combine("artifacts", "feasibility");

    /// <summary>Synthetic sample count when the request omits <c>sampleCount</c>.</summary>
    public int DefaultSampleCount { get; set; } = 30;

    /// <summary>Physical scale of the built-in synthetic renderer (pixels per millimetre).</summary>
    public double PixelsPerMm { get; set; } = 20.0;

    /// <summary>Upper bound on evidence files written and referenced per run.</summary>
    public int MaxEvidenceRefs { get; set; } = 200;

    /// <summary>Write evaluated sample images as evidence files.</summary>
    public bool SaveEvidenceImages { get; set; } = true;

    /// <summary>Optional fixed run folder name (a timestamp + short id suffix is still appended).</summary>
    public string? RunId { get; set; }

    /// <summary>Clock used for the run folder and <c>generatedAt</c>.</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>Request timeout for live CameraBridge captures.</summary>
    public TimeSpan CameraRequestTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Retries for live CameraBridge captures.</summary>
    public int CameraMaxRetries { get; set; } = 2;
}
