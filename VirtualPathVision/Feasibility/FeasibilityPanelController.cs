using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.Feasibility;

/// <summary>
/// View-model logic behind the quality-feasibility panel (<c>质量可行性</c>). Holds the form
/// as plain strings, converts it into a <see cref="FeasibilityRequest"/>, runs it through
/// <see cref="FeasibilityRunService"/> with busy/cancel state and saves the resulting report.
/// Has no WPF dependency so it can be unit-tested headlessly.
/// </summary>
public sealed class FeasibilityPanelController
{
    public const string SourceSynthetic = "synthetic";
    public const string SourceCameraBridge = "cameraBridge";
    public const string SourceDataset = "dataset";

    private readonly FeasibilityRunService _service;
    private readonly object _gate = new();
    private CancellationTokenSource? _runCts;
    private int _busy;

    public FeasibilityPanelController(FeasibilityRunService? service = null)
    {
        _service = service ?? new FeasibilityRunService();
    }

    public FeasibilityRunService Service => _service;

    // ───────────────────────────── form fields ─────────────────────────────

    /// <summary><see cref="SourceSynthetic"/>, <see cref="SourceCameraBridge"/> or <see cref="SourceDataset"/>.</summary>
    public string SourceMode { get; set; } = SourceSynthetic;

    /// <summary>CameraBridge base URL used when <see cref="SourceMode"/> is <see cref="SourceCameraBridge"/>.</summary>
    public string CameraBaseUrl { get; set; } = "http://127.0.0.1:8080";

    /// <summary>Optional comma-separated ground-truth labels for live frames (<c>good</c> or a defect type).</summary>
    public string LiveLabels { get; set; } = "";

    /// <summary>Dataset folder containing <c>labels.jsonl</c> used when <see cref="SourceMode"/> is <see cref="SourceDataset"/>.</summary>
    public string DatasetDir { get; set; } = "";

    /// <summary>Algorithm profile; empty means the validator default (<c>surface-defect-v1+agentic-recheck</c>).</summary>
    public string AlgorithmProfile { get; set; } = "";

    /// <summary>Comma/semicolon separated defect type names.</summary>
    public string DefectTypes { get; set; } = "scratch, spot, stain";

    public string MinSizeMm { get; set; } = "0.4";
    public string MaxSizeMm { get; set; } = "2.0";
    public string SampleCount { get; set; } = "30";
    public string Seed { get; set; } = "42";
    public string MinDetectionRate { get; set; } = "0.9";
    public string MaxFalsePositiveRate { get; set; } = "0.05";
    public string ScenarioId { get; set; } = "";
    public string ProductId { get; set; } = "";

    // ───────────────────────────── runtime state ─────────────────────────────

    public bool IsBusy => Volatile.Read(ref _busy) != 0;
    public FeasibilityRecord? LastRecord { get; private set; }
    public FeasibilityReport? LastReport => LastRecord?.Report;
    public string? LastError { get; private set; }
    public bool LastRunCancelled { get; private set; }

    /// <summary>Raised when busy state or the last result/error changes (may fire on a worker thread).</summary>
    public event Action? StateChanged;

    // ───────────────────────────── request building ─────────────────────────────

    /// <summary>
    /// Converts the current form fields into a <see cref="FeasibilityRequest"/>. Returns false with a
    /// human-readable <paramref name="error"/> when a field cannot be parsed or is out of range.
    /// Domain validation (dataset existence, URL checks for the bridge, …) still happens in the validator.
    /// </summary>
    public bool TryBuildRequest(out FeasibilityRequest? request, out string? error)
    {
        request = null;
        error = null;

        double? minSize = null;
        if (!TryOptionalDouble(MinSizeMm, "minSizeMm", out minSize, out error)) return false;
        if (minSize.HasValue && minSize.Value <= 0)
        {
            error = "minSizeMm must be > 0.";
            return false;
        }
        double? maxSize = null;
        if (!TryOptionalDouble(MaxSizeMm, "maxSizeMm", out maxSize, out error)) return false;
        if (maxSize.HasValue && maxSize.Value <= 0)
        {
            error = "maxSizeMm must be > 0.";
            return false;
        }
        if (minSize.HasValue && maxSize.HasValue && maxSize.Value < minSize.Value)
        {
            error = "maxSizeMm must be >= minSizeMm.";
            return false;
        }

        int? sampleCount = null;
        if (!TryOptionalInt(SampleCount, "sampleCount", out sampleCount, out error)) return false;
        if (sampleCount.HasValue && sampleCount.Value < 0)
        {
            error = "sampleCount must be >= 0.";
            return false;
        }

        int? seed = null;
        if (!TryOptionalInt(Seed, "seed", out seed, out error)) return false;

        double? minDetectionRate = null;
        if (!TryOptionalRate(MinDetectionRate, "minDetectionRate", out minDetectionRate, out error)) return false;
        double? maxFalsePositiveRate = null;
        if (!TryOptionalRate(MaxFalsePositiveRate, "maxFalsePositiveRate", out maxFalsePositiveRate, out error)) return false;

        string profile = (AlgorithmProfile ?? string.Empty).Trim();
        if (profile.Length > 128)
        {
            error = "algorithmProfile must be at most 128 characters.";
            return false;
        }

        var spec = new FeasibilityDefectSpec { MinSizeMm = minSize, MaxSizeMm = maxSize };
        List<string> types = SplitList(DefectTypes, lowerCase: true);
        if (types.Count > 0) spec.DefectTypes = types;

        var req = new FeasibilityRequest
        {
            ScenarioId = NullIfEmpty(ScenarioId),
            ProductId = NullIfEmpty(ProductId),
            DefectSpec = spec,
            AlgorithmProfile = profile.Length == 0 ? null : profile,
            SampleCount = sampleCount,
            Seed = seed,
            MinDetectionRate = minDetectionRate,
            MaxFalsePositiveRate = maxFalsePositiveRate
        };

        string mode = (SourceMode ?? string.Empty).Trim();
        if (mode.Equals(SourceSynthetic, StringComparison.OrdinalIgnoreCase))
        {
            req.CameraSource = new FeasibilityCameraSource { Type = SourceSynthetic };
        }
        else if (mode.Equals(SourceCameraBridge, StringComparison.OrdinalIgnoreCase))
        {
            string url = (CameraBaseUrl ?? string.Empty).Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                error = "CameraBridge URL must be an absolute http(s) URL.";
                return false;
            }
            var source = new FeasibilityCameraSource { Type = SourceCameraBridge, BaseUrl = url };
            if (sampleCount.HasValue) source.FrameCount = sampleCount.Value;
            // Positional per frame: keep order and duplicates, only trim/lowercase.
            List<string> labels = SplitList(LiveLabels, lowerCase: true, distinct: false);
            if (labels.Count > 0) source.Labels = labels;
            req.CameraSource = source;
        }
        else if (mode.Equals(SourceDataset, StringComparison.OrdinalIgnoreCase))
        {
            string dir = (DatasetDir ?? string.Empty).Trim();
            if (dir.Length == 0)
            {
                error = "Dataset folder is required for the dataset source.";
                return false;
            }
            req.CameraSource = new FeasibilityCameraSource { Type = SourceDataset, DatasetDir = dir };
        }
        else
        {
            error = $"Unsupported source mode '{mode}'.";
            return false;
        }

        request = req;
        return true;
    }

    // ───────────────────────────── execution ─────────────────────────────

    /// <summary>
    /// Builds the request and runs it. Returns null (with <see cref="LastError"/> or
    /// <see cref="LastRunCancelled"/> set) when the form is invalid, the run is cancelled or it fails.
    /// </summary>
    public async Task<FeasibilityRecord?> RunAsync()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return null;

        var cts = new CancellationTokenSource();
        lock (_gate) _runCts = cts;
        LastRunCancelled = false;
        LastError = null;
        try
        {
            OnStateChanged();
            if (!TryBuildRequest(out FeasibilityRequest? request, out string? buildError) || request == null)
            {
                LastError = buildError ?? "Invalid request.";
                return null;
            }

            // Run off the caller's thread: synthetic/dataset validation is CPU-bound and would
            // otherwise block the WPF dispatcher and delay cancellation.
            FeasibilityRecord record = await Task.Run(() => _service.RunAsync(request, cts.Token), cts.Token)
                .ConfigureAwait(false);
            LastRecord = record;
            return record;
        }
        catch (OperationCanceledException)
        {
            LastRunCancelled = true;
            return null;
        }
        catch (FeasibilityValidationException ex)
        {
            LastError = ex.Message;
            return null;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return null;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_runCts, cts)) _runCts = null;
            }
            cts.Dispose();
            Volatile.Write(ref _busy, 0);
            OnStateChanged();
        }
    }

    /// <summary>Requests cancellation of the run in progress (no-op when idle).</summary>
    public void Cancel()
    {
        lock (_gate)
        {
            try { _runCts?.Cancel(); } catch { /* already disposed */ }
        }
    }

    /// <summary>Writes the report as indented contract-v1 JSON (UTF-8 without BOM) and returns the full path.</summary>
    public static string SaveReport(FeasibilityReport report, string path)
    {
        if (report == null) throw new ArgumentNullException(nameof(report));
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Report path is required.", nameof(path));
        string fullPath = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(fullPath, FeasibilityJson.SerializeReport(report, indented: true), new UTF8Encoding(false));
        return fullPath;
    }

    // ───────────────────────────── formatting helpers (UI) ─────────────────────────────

    public static string FormatRate(double? rate)
        => rate.HasValue ? (rate.Value * 100.0).ToString("0.##", CultureInfo.InvariantCulture) + "%" : "—";

    public static string FormatMm(double? millimetres)
        => millimetres.HasValue ? millimetres.Value.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : "—";

    private void OnStateChanged()
    {
        try { StateChanged?.Invoke(); } catch { /* observers must not break the controller */ }
    }

    // ───────────────────────────── parsing helpers ─────────────────────────────

    private static bool TryOptionalDouble(string? text, string field, out double? value, out string? error)
    {
        value = null;
        error = null;
        string raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0) return true;
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ||
            double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed))
        {
            if (double.IsNaN(parsed) || double.IsInfinity(parsed))
            {
                error = $"{field} must be a finite number.";
                return false;
            }
            value = parsed;
            return true;
        }
        error = $"{field} must be a number.";
        return false;
    }

    private static bool TryOptionalInt(string? text, string field, out int? value, out string? error)
    {
        value = null;
        error = null;
        string raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0) return true;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            value = parsed;
            return true;
        }
        error = $"{field} must be an integer.";
        return false;
    }

    private static bool TryOptionalRate(string? text, string field, out double? value, out string? error)
    {
        if (!TryOptionalDouble(text, field, out value, out error)) return false;
        if (value.HasValue && (value.Value < 0.0 || value.Value > 1.0))
        {
            error = $"{field} must be between 0 and 1.";
            return false;
        }
        return true;
    }

    internal static List<string> SplitList(string? text, bool lowerCase, bool distinct = true)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        var seen = distinct ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
        foreach (string part in text.Split(new[] { ',', ';', '\n', '\r', '，', '；' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string item = part.Trim();
            if (item.Length == 0) continue;
            if (lowerCase) item = item.ToLowerInvariant();
            if (seen == null || seen.Add(item)) result.Add(item);
        }
        return result;
    }

    private static string? NullIfEmpty(string? text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
