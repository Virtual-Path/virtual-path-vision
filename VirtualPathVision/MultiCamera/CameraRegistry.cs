using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VirtualPathVision.CameraBridge;

namespace VirtualPathVision.MultiCamera;

/// <summary>Runtime connection status of a registered camera.</summary>
public enum CameraOnlineStatus
{
    Offline,
    Online,
    Reconnecting,
    Error
}

/// <summary>Persisted camera registration (identity, placement, endpoint or local device index).</summary>
public sealed class CameraRegistration
{
    /// <summary>Unique camera identifier (<c>[A-Za-z0-9][A-Za-z0-9_.-]*</c>, max 64 chars).</summary>
    public string Id { get; set; } = "";

    /// <summary>Display name (defaults to <see cref="Id"/>).</summary>
    public string Name { get; set; } = "";

    /// <summary>Optional station identifier.</summary>
    public string? Station { get; set; }

    /// <summary>Optional line identifier.</summary>
    public string? Line { get; set; }

    /// <summary>CameraBridge base URL (e.g. <c>http://127.0.0.1:8080</c>); frames come from <c>&lt;EndpointUrl&gt;/cam1</c>.</summary>
    public string? EndpointUrl { get; set; }

    /// <summary>Local camera device index (alternative to <see cref="EndpointUrl"/>).</summary>
    public int? DeviceIndex { get; set; }

    /// <summary>Disabled cameras are persisted but never started by <see cref="MultiCameraManager"/>.</summary>
    public bool Enabled { get; set; } = true;

    public CameraRegistration Clone() => new()
    {
        Id = Id,
        Name = Name,
        Station = Station,
        Line = Line,
        EndpointUrl = EndpointUrl,
        DeviceIndex = DeviceIndex,
        Enabled = Enabled
    };
}

/// <summary>Immutable view of one camera: registration + runtime status + cached intrinsics.</summary>
public sealed record CameraDeviceSnapshot(
    CameraRegistration Registration,
    CameraOnlineStatus Status,
    DateTimeOffset? LastFrameUtc,
    double Fps,
    string? ErrorMessage,
    CameraBridgeIntrinsics? Intrinsics,
    DateTimeOffset UpdatedAtUtc)
{
    public string Id => Registration.Id;
    public string Name => Registration.Name;
    public string? Station => Registration.Station;
    public string? Line => Registration.Line;
    public string? EndpointUrl => Registration.EndpointUrl;
    public int? DeviceIndex => Registration.DeviceIndex;
    public bool Enabled => Registration.Enabled;
}

/// <summary>
/// Thread-safe registry of cameras: definitions, live status (offline / online / reconnecting /
/// error), last frame time, FPS, error message and an intrinsics cache per camera.
/// <para><b>Persistence</b>: <see cref="Save"/> writes a camelCase JSON document
/// (<c>{ "schemaVersion": "1.0", "cameras": [ { id, name, station, line, endpointUrl,
/// deviceIndex, enabled, intrinsics } ] }</c>); <see cref="Load"/> restores registrations and
/// the intrinsics cache. Runtime status starts at <see cref="CameraOnlineStatus.Offline"/> on load.</para>
/// </summary>
public sealed class CameraRegistry
{
    public const string SchemaVersion = "1.0";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, CameraDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _timeProvider;

    public CameraRegistry(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int Count
    {
        get { lock (_gate) return _devices.Count; }
    }

    /// <summary>Registers a new camera. Throws <see cref="ArgumentException"/> on invalid data and <see cref="InvalidOperationException"/> on duplicate ids.</summary>
    public CameraDeviceSnapshot Register(CameraRegistration registration)
    {
        CameraRegistration normalized = Normalize(registration);
        lock (_gate)
        {
            if (_devices.ContainsKey(normalized.Id))
                throw new InvalidOperationException($"Camera '{normalized.Id}' is already registered.");
            var device = new CameraDevice(normalized, Now());
            _devices[normalized.Id] = device;
            return device.Snapshot();
        }
    }

    /// <summary>Updates a registration in place, preserving runtime status and intrinsics cache (cache is cleared when the source endpoint changes).</summary>
    public CameraDeviceSnapshot Update(CameraRegistration registration)
    {
        CameraRegistration normalized = Normalize(registration);
        lock (_gate)
        {
            if (!_devices.TryGetValue(normalized.Id, out CameraDevice? device))
                throw new KeyNotFoundException($"Camera '{normalized.Id}' is not registered.");
            bool sourceChanged =
                !string.Equals(device.Registration.EndpointUrl, normalized.EndpointUrl, StringComparison.OrdinalIgnoreCase) ||
                device.Registration.DeviceIndex != normalized.DeviceIndex;
            device.Registration = normalized;
            if (sourceChanged) device.Intrinsics = null;
            device.UpdatedAtUtc = Now();
            return device.Snapshot();
        }
    }

    public bool Remove(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_gate) return _devices.Remove(id.Trim());
    }

    public CameraDeviceSnapshot? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate) return _devices.TryGetValue(id.Trim(), out CameraDevice? device) ? device.Snapshot() : null;
    }

    public bool TryGet(string id, out CameraDeviceSnapshot? snapshot)
    {
        snapshot = Get(id);
        return snapshot != null;
    }

    /// <summary>All cameras ordered by id (ordinal, case-insensitive).</summary>
    public IReadOnlyList<CameraDeviceSnapshot> List()
    {
        lock (_gate)
        {
            return _devices.Values
                .OrderBy(d => d.Registration.Id, StringComparer.OrdinalIgnoreCase)
                .Select(d => d.Snapshot())
                .ToList();
        }
    }

    /// <summary>Sets runtime status/error (used by <see cref="MultiCameraManager"/> and tests). Returns the snapshot, or null if the camera is not registered.</summary>
    public CameraDeviceSnapshot? UpdateStatus(string id, CameraOnlineStatus status, string? errorMessage = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate)
        {
            if (!_devices.TryGetValue(id.Trim(), out CameraDevice? device)) return null;
            device.Status = status;
            device.ErrorMessage = errorMessage;
            if (status != CameraOnlineStatus.Online) device.Fps = 0;
            device.UpdatedAtUtc = Now();
            return device.Snapshot();
        }
    }

    /// <summary>Records a received frame: status Online, last frame time, FPS, cleared error and refreshed intrinsics cache.</summary>
    public CameraDeviceSnapshot? RecordFrame(string id, DateTimeOffset frameTimestampUtc, double fps, CameraBridgeIntrinsics? intrinsics = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate)
        {
            if (!_devices.TryGetValue(id.Trim(), out CameraDevice? device)) return null;
            device.Status = CameraOnlineStatus.Online;
            device.LastFrameUtc = frameTimestampUtc;
            device.Fps = fps < 0 || double.IsNaN(fps) || double.IsInfinity(fps) ? 0 : fps;
            device.ErrorMessage = null;
            if (intrinsics != null) device.Intrinsics = intrinsics;
            device.UpdatedAtUtc = Now();
            return device.Snapshot();
        }
    }

    /// <summary>Caches intrinsics for a camera without touching status. Returns false when the camera is not registered.</summary>
    public bool UpdateIntrinsics(string id, CameraBridgeIntrinsics? intrinsics)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_gate)
        {
            if (!_devices.TryGetValue(id.Trim(), out CameraDevice? device)) return false;
            device.Intrinsics = intrinsics;
            device.UpdatedAtUtc = Now();
            return true;
        }
    }

    // ───────────────────────────── persistence ─────────────────────────────

    /// <summary>Serializes registrations + cached intrinsics to indented camelCase JSON.</summary>
    public string ToJson()
    {
        RegistryDocument document = BuildDocument();
        return JsonSerializer.Serialize(document, JsonOptions);
    }

    /// <summary>Atomically writes <see cref="ToJson"/> to <paramref name="path"/> (parent directories are created).</summary>
    public void Save(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path is required.", nameof(path));
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string tempPath = fullPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(tempPath, ToJson(), new UTF8Encoding(false));
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best effort */ }
            }
        }
    }

    /// <summary>Loads a registry from JSON. Returns an empty registry when the file does not exist.</summary>
    public static CameraRegistry Load(string path, TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path is required.", nameof(path));
        var registry = new CameraRegistry(timeProvider);
        if (!File.Exists(path)) return registry;
        registry.LoadFrom(path);
        return registry;
    }

    /// <summary>Replaces this registry's contents with the JSON file at <paramref name="path"/>.</summary>
    public void LoadFrom(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path is required.", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException("Camera registry file not found.", path);
        RegistryDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<RegistryDocument>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Camera registry JSON is invalid: " + ex.Message, ex);
        }
        if (document == null)
            throw new InvalidDataException("Camera registry JSON is empty.");

        if (!string.IsNullOrWhiteSpace(document.SchemaVersion) && document.SchemaVersion != SchemaVersion)
            throw new InvalidDataException($"Unsupported camera registry schemaVersion '{document.SchemaVersion}' (expected {SchemaVersion}).");

        var loaded = new List<(CameraRegistration Registration, CameraBridgeIntrinsics? Intrinsics)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CameraRegistrationEntry? entry in document.Cameras ?? new List<CameraRegistrationEntry?>())
        {
            if (entry == null) continue;
            CameraRegistration normalized = Normalize(new CameraRegistration
            {
                Id = entry.Id,
                Name = entry.Name,
                Station = entry.Station,
                Line = entry.Line,
                EndpointUrl = entry.EndpointUrl,
                DeviceIndex = entry.DeviceIndex,
                Enabled = entry.Enabled
            });
            if (!seen.Add(normalized.Id))
                throw new InvalidDataException($"Camera registry contains duplicate id '{normalized.Id}'.");
            loaded.Add((normalized, entry.Intrinsics));
        }

        DateTimeOffset now = Now();
        lock (_gate)
        {
            _devices.Clear();
            foreach ((CameraRegistration registration, CameraBridgeIntrinsics? intrinsics) in loaded)
            {
                _devices[registration.Id] = new CameraDevice(registration, now) { Intrinsics = intrinsics };
            }
        }
    }

    private RegistryDocument BuildDocument()
    {
        RegistryDocument document = new() { SchemaVersion = SchemaVersion };
        var cameras = new List<CameraRegistrationEntry?>();
        lock (_gate)
        {
            foreach (CameraDevice device in _devices.Values.OrderBy(d => d.Registration.Id, StringComparer.OrdinalIgnoreCase))
            {
                CameraRegistration r = device.Registration;
                cameras.Add(new CameraRegistrationEntry
                {
                    Id = r.Id,
                    Name = r.Name,
                    Station = r.Station,
                    Line = r.Line,
                    EndpointUrl = r.EndpointUrl,
                    DeviceIndex = r.DeviceIndex,
                    Enabled = r.Enabled,
                    Intrinsics = device.Intrinsics
                });
            }
        }
        document.Cameras = cameras;
        return document;
    }

    private DateTimeOffset Now() => _timeProvider.GetUtcNow().ToUniversalTime();

    private static CameraRegistration Normalize(CameraRegistration? registration)
    {
        if (registration == null) throw new ArgumentNullException(nameof(registration));

        string id = (registration.Id ?? string.Empty).Trim();
        if (id.Length == 0) throw new ArgumentException("Camera id is required.", nameof(registration));
        if (id.Length > 64) throw new ArgumentException("Camera id must be at most 64 characters.", nameof(registration));
        if (!IsValidId(id))
            throw new ArgumentException($"Camera id '{id}' must match [A-Za-z0-9][A-Za-z0-9_.-]*.", nameof(registration));

        string name = string.IsNullOrWhiteSpace(registration.Name) ? id : registration.Name.Trim();
        if (name.Length > 128) throw new ArgumentException("Camera name must be at most 128 characters.", nameof(registration));

        string? station = CleanOptional(registration.Station, 128, "station");
        string? line = CleanOptional(registration.Line, 128, "line");

        string? endpoint = string.IsNullOrWhiteSpace(registration.EndpointUrl) ? null : registration.EndpointUrl.Trim().TrimEnd('/');
        if (endpoint != null)
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("Camera endpointUrl must be an absolute http:// or https:// URL.", nameof(registration));
            }
        }

        int? deviceIndex = registration.DeviceIndex;
        if (deviceIndex.HasValue && deviceIndex.Value < 0)
            throw new ArgumentException("Camera deviceIndex must be >= 0.", nameof(registration));

        if (endpoint == null && !deviceIndex.HasValue)
            throw new ArgumentException("A camera needs either an endpointUrl or a local deviceIndex.", nameof(registration));

        return new CameraRegistration
        {
            Id = id,
            Name = name,
            Station = station,
            Line = line,
            EndpointUrl = endpoint,
            DeviceIndex = deviceIndex,
            Enabled = registration.Enabled
        };
    }

    private static string? CleanOptional(string? value, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new ArgumentException($"Camera {field} must be at most {maxLength} characters.", nameof(value));
        return trimmed;
    }

    private static bool IsValidId(string id)
    {
        if (!char.IsLetterOrDigit(id[0])) return false;
        foreach (char c in id)
        {
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '-' && c != '.') return false;
        }
        return true;
    }

    private sealed class CameraDevice
    {
        public CameraDevice(CameraRegistration registration, DateTimeOffset now)
        {
            Registration = registration;
            UpdatedAtUtc = now;
        }

        public CameraRegistration Registration { get; set; }
        public CameraOnlineStatus Status { get; set; } = CameraOnlineStatus.Offline;
        public DateTimeOffset? LastFrameUtc { get; set; }
        public double Fps { get; set; }
        public string? ErrorMessage { get; set; }
        public CameraBridgeIntrinsics? Intrinsics { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }

        public CameraDeviceSnapshot Snapshot() => new(
            Registration.Clone(), Status, LastFrameUtc, Fps, ErrorMessage, Intrinsics, UpdatedAtUtc);
    }

    private sealed class RegistryDocument
    {
        public string SchemaVersion { get; set; } = CameraRegistry.SchemaVersion;
        public List<CameraRegistrationEntry?>? Cameras { get; set; } = new();
    }

    private sealed class CameraRegistrationEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Station { get; set; }
        public string? Line { get; set; }
        public string? EndpointUrl { get; set; }
        public int? DeviceIndex { get; set; }
        public bool Enabled { get; set; } = true;
        public CameraBridgeIntrinsics? Intrinsics { get; set; }
    }
}
