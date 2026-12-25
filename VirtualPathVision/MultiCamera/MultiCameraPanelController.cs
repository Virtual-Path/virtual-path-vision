using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.CameraBridge;

namespace VirtualPathVision.MultiCamera;

/// <summary>
/// View-model logic behind the multi-camera panel (<c>多相机</c>): owns a
/// <see cref="CameraRegistry"/> persisted as JSON (default
/// <c>%LOCALAPPDATA%\VirtualPathVision\cameras.json</c>) and a <see cref="MultiCameraManager"/>
/// running one supervised CameraBridge session per enabled camera. Registry mutations are saved
/// automatically; load/save failures never throw out of the panel — they surface in
/// <see cref="LastError"/>. No WPF dependency; unit-testable headlessly.
/// </summary>
public sealed class MultiCameraPanelController : IAsyncDisposable, IDisposable
{
    private int _disposed;

    public MultiCameraPanelController(
        string? registryPath = null,
        CameraBridgeOptions? bridgeOptions = null,
        TimeSpan? restartDelay = null)
    {
        RegistryPath = string.IsNullOrWhiteSpace(registryPath) ? DefaultRegistryPath() : Path.GetFullPath(registryPath);
        Registry = new CameraRegistry();
        Manager = new MultiCameraManager(Registry, bridgeOptions, restartDelay);
        Load();
    }

    /// <summary>Absolute path of the camera registry JSON file.</summary>
    public string RegistryPath { get; }

    public CameraRegistry Registry { get; }
    public MultiCameraManager Manager { get; }
    public bool IsRunning => Manager.IsRunning;

    /// <summary>Last registry load/save error (null after a successful operation).</summary>
    public string? LastError { get; private set; }

    public static string DefaultRegistryPath()
    {
        // Optional override (tests / portable deployments); the app's default stays under %LOCALAPPDATA%.
        string? overridePath = Environment.GetEnvironmentVariable("VPV_CAMERA_REGISTRY_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath)) return Path.GetFullPath(overridePath.Trim());

        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDir)) baseDir = AppContext.BaseDirectory;
        return Path.Combine(baseDir, "VirtualPathVision", "cameras.json");
    }

    // ───────────────────────────── registry persistence ─────────────────────────────

    /// <summary>
    /// Loads the registry file into memory (a missing file leaves the registry empty). Refuses while
    /// the manager is running because sessions reference the current registrations.
    /// </summary>
    public bool Load()
    {
        LastError = null;
        if (Manager.IsRunning)
        {
            LastError = "Stop the cameras before reloading the registry.";
            return false;
        }
        if (!File.Exists(RegistryPath)) return true;
        try
        {
            Registry.LoadFrom(RegistryPath);
            return true;
        }
        catch (Exception ex)
        {
            LastError = "Camera registry could not be loaded: " + ex.Message;
            return false;
        }
    }

    /// <summary>Writes the registry JSON; failures are captured in <see cref="LastError"/>.</summary>
    public bool Save()
    {
        LastError = null;
        try
        {
            Registry.Save(RegistryPath);
            return true;
        }
        catch (Exception ex)
        {
            LastError = "Camera registry could not be saved: " + ex.Message;
            return false;
        }
    }

    // ───────────────────────────── registry editing ─────────────────────────────

    /// <summary>
    /// Validates the editor form fields and builds a <see cref="CameraRegistration"/>. Returns false
    /// with a message for a missing id, a non-http(s) endpoint, a negative device index, or when
    /// neither an endpoint nor a device index was supplied.
    /// </summary>
    public static bool TryBuildRegistration(
        string? id,
        string? name,
        string? station,
        string? line,
        string? endpointUrl,
        string? deviceIndexText,
        bool enabled,
        out CameraRegistration? registration,
        out string? error)
    {
        registration = null;
        error = null;

        string cameraId = (id ?? string.Empty).Trim();
        if (cameraId.Length == 0)
        {
            error = "Camera ID is required.";
            return false;
        }

        string endpoint = (endpointUrl ?? string.Empty).Trim();
        if (endpoint.Length > 0 &&
            (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) ||
             (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
        {
            error = "Endpoint URL must be an absolute http(s) URL.";
            return false;
        }

        int? deviceIndex = null;
        string indexText = (deviceIndexText ?? string.Empty).Trim();
        if (indexText.Length > 0)
        {
            if (!int.TryParse(indexText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) || index < 0)
            {
                error = "Device index must be a non-negative integer.";
                return false;
            }
            deviceIndex = index;
        }

        if (endpoint.Length == 0 && !deviceIndex.HasValue)
        {
            error = "Enter an endpoint URL or a local device index.";
            return false;
        }

        registration = new CameraRegistration
        {
            Id = cameraId,
            Name = (name ?? string.Empty).Trim(),
            Station = (station ?? string.Empty).Trim(),
            Line = (line ?? string.Empty).Trim(),
            EndpointUrl = endpoint.Length == 0 ? null : endpoint,
            DeviceIndex = deviceIndex,
            Enabled = enabled
        };
        return true;
    }

    /// <summary>Adds a new camera or updates an existing one (restarting its session when running) and saves the registry.</summary>
    /// <exception cref="ArgumentException">The registration is invalid (surfaced to the caller for display).</exception>
    /// <exception cref="InvalidOperationException">The id is already registered (add path).</exception>
    public async Task<CameraDeviceSnapshot> SaveCameraAsync(CameraRegistration registration, CancellationToken cancellationToken = default)
    {
        if (registration == null) throw new ArgumentNullException(nameof(registration));
        ThrowIfDisposed();
        CameraDeviceSnapshot snapshot = Registry.Get(registration.Id) == null
            ? await Manager.AddCameraAsync(registration, cancellationToken).ConfigureAwait(false)
            : await Manager.UpdateCameraAsync(registration, cancellationToken).ConfigureAwait(false);
        Save();
        return snapshot;
    }

    /// <summary>Removes a camera (stopping its session first) and saves the registry.</summary>
    public async Task<bool> RemoveCameraAsync(string id, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        bool removed = await Manager.RemoveCameraAsync(id, cancellationToken).ConfigureAwait(false);
        if (removed) Save();
        return removed;
    }

    /// <summary>Starts one session per enabled camera and saves any refreshed intrinsics on stop.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await Manager.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        ThrowIfDisposed();
        await Manager.StopAsync().ConfigureAwait(false);
        Save(); // persist the intrinsics cache refreshed while running
    }

    public IReadOnlyList<CameraDeviceSnapshot> ListSnapshots() => Registry.List();

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(MultiCameraPanelController));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { await Manager.DisposeAsync().ConfigureAwait(false); } catch { /* best effort */ }
        try { Registry.Save(RegistryPath); } catch { /* best effort */ }
    }

    public void Dispose()
    {
        try { DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { /* best effort */ }
    }
}
