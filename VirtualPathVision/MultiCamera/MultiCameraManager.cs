using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VirtualPathVision.CameraBridge;

namespace VirtualPathVision.MultiCamera;

/// <summary>
/// Runs concurrent CameraBridge sessions for every enabled camera in a <see cref="CameraRegistry"/>
/// (one task per camera) and routes each captured <see cref="CameraFrame"/> to the camera's
/// handler / the <see cref="FrameReceived"/> event. Status, last frame time, FPS, error text and
/// intrinsics are written back to the registry.
///
/// <para><b>Failure isolation</b>: a camera that disconnects or fails is marked
/// <see cref="CameraOnlineStatus.Reconnecting"/> / <see cref="CameraOnlineStatus.Error"/> and
/// retried after a restart delay; other camera sessions are unaffected. Cameras without an
/// <c>endpointUrl</c> (local device index only) stay <see cref="CameraOnlineStatus.Offline"/> with
/// an explanatory message because the headless manager only drives the HTTP camera bridge.</para>
/// </summary>
public sealed class MultiCameraManager : IDisposable, IAsyncDisposable
{
    private readonly CameraRegistry _registry;
    private readonly CameraBridgeOptions _defaultOptions;
    private readonly TimeSpan _restartDelay;
    private readonly Func<CameraRegistration, CameraBridgeClient> _clientFactory;
    private readonly object _gate = new();
    private readonly Dictionary<string, CameraSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Action<CameraFrame>> _handlers = new(StringComparer.OrdinalIgnoreCase);
    private readonly FpsCounter _fps = new();
    private bool _running;
    private int _disposed;

    /// <summary>Raised for every frame from every camera with the camera id (handlers run on the capture task).</summary>
    public event Action<string, CameraFrame>? FrameReceived;

    /// <summary>Raised when a camera's online status or error message changes.</summary>
    public event Action<string, CameraOnlineStatus, string?>? StatusChanged;

    public MultiCameraManager(
        CameraRegistry registry,
        CameraBridgeOptions? defaultOptions = null,
        TimeSpan? restartDelay = null,
        Func<CameraRegistration, CameraBridgeClient>? clientFactory = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _defaultOptions = defaultOptions?.Clone() ?? new CameraBridgeOptions();
        _restartDelay = restartDelay ?? TimeSpan.FromSeconds(1);
        if (_restartDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(restartDelay), "restartDelay must be >= 0.");
        _clientFactory = clientFactory ?? DefaultClientFactory;
    }

    public CameraRegistry Registry => _registry;

    public bool IsRunning
    {
        get { lock (_gate) return _running; }
    }

    public int ActiveCameraCount
    {
        get { lock (_gate) return _sessions.Count; }
    }

    /// <summary>Starts one supervised session per enabled camera. Idempotent; safe to call again after <see cref="StopAsync"/>.</summary>
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_running) return Task.CompletedTask;
            _running = true;
        }

        foreach (CameraDeviceSnapshot camera in _registry.List())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (camera.Enabled)
                StartSession(camera);
            else
                SetStatus(camera.Id, CameraOnlineStatus.Offline, null);
        }
        return Task.CompletedTask;
    }

    /// <summary>Cancels every session, waits for the capture tasks to finish and marks cameras Offline.</summary>
    public async Task StopAsync()
    {
        List<KeyValuePair<string, CameraSession>> sessions;
        lock (_gate)
        {
            _running = false;
            sessions = _sessions.ToList();
            _sessions.Clear();
        }

        foreach (KeyValuePair<string, CameraSession> pair in sessions)
            pair.Value.Cts.Cancel();

        foreach (KeyValuePair<string, CameraSession> pair in sessions)
        {
            CameraSession session = pair.Value;
            try { await session.Task.ConfigureAwait(false); } catch { /* task faults are already reflected in status */ }
            session.Client.Dispose();
            session.Cts.Dispose();
            _fps.Remove(session.CameraId);
            if (_registry.Get(session.CameraId) != null)
                SetStatus(session.CameraId, CameraOnlineStatus.Offline, null);
        }
    }

    /// <summary>Registers a camera and, when the manager is running and the camera is enabled, starts its session.</summary>
    public Task<CameraDeviceSnapshot> AddCameraAsync(CameraRegistration registration, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        CameraDeviceSnapshot snapshot = _registry.Register(registration);
        if (IsRunning)
        {
            if (snapshot.Enabled) StartSession(snapshot);
            else SetStatus(snapshot.Id, CameraOnlineStatus.Offline, null);
        }
        return Task.FromResult(_registry.Get(snapshot.Id) ?? snapshot);
    }

    /// <summary>Updates a registration and restarts its session when the manager is running.</summary>
    public async Task<CameraDeviceSnapshot> UpdateCameraAsync(CameraRegistration registration, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        CameraDeviceSnapshot updated = _registry.Update(registration);
        if (IsRunning)
        {
            await StopSessionAsync(updated.Id).ConfigureAwait(false);
            if (updated.Enabled) StartSession(updated);
            else SetStatus(updated.Id, CameraOnlineStatus.Offline, null);
        }
        return _registry.Get(updated.Id) ?? updated;
    }

    /// <summary>Stops the camera's session (if any), removes its routed handler and deletes it from the registry.</summary>
    public async Task<bool> RemoveCameraAsync(string id, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await StopSessionAsync(id).ConfigureAwait(false);
        _fps.Remove(id);
        lock (_gate) _handlers.Remove(id);
        return _registry.Remove(id);
    }

    /// <summary>Routes frames for one camera to a dedicated callback (in addition to <see cref="FrameReceived"/>). Pass null to clear.</summary>
    public void SetFrameHandler(string cameraId, Action<CameraFrame>? handler)
    {
        if (string.IsNullOrWhiteSpace(cameraId)) throw new ArgumentException("cameraId is required.", nameof(cameraId));
        string key = cameraId.Trim();
        lock (_gate)
        {
            if (handler == null) _handlers.Remove(key);
            else _handlers[key] = handler;
        }
    }

    public void ClearFrameHandler(string cameraId) => SetFrameHandler(cameraId, null);

    private CameraBridgeClient DefaultClientFactory(CameraRegistration registration)
    {
        if (string.IsNullOrWhiteSpace(registration.EndpointUrl))
            throw new InvalidOperationException("Camera has no endpointUrl.");
        CameraBridgeOptions options = _defaultOptions.Clone();
        options.BaseUrl = registration.EndpointUrl;
        return new CameraBridgeClient(options);
    }

    private void StartSession(CameraDeviceSnapshot snapshot)
    {
        if (!snapshot.Enabled)
        {
            SetStatus(snapshot.Id, CameraOnlineStatus.Offline, null);
            return;
        }
        if (string.IsNullOrWhiteSpace(snapshot.EndpointUrl))
        {
            SetStatus(snapshot.Id, CameraOnlineStatus.Offline,
                "Local device capture is not managed by the camera-bridge manager (configure endpointUrl).");
            return;
        }

        lock (_gate)
        {
            if (_sessions.ContainsKey(snapshot.Id)) return;
        }

        CameraBridgeClient client;
        try
        {
            client = _clientFactory(snapshot.Registration);
        }
        catch (Exception ex)
        {
            SetStatus(snapshot.Id, CameraOnlineStatus.Error, "Camera client could not be created: " + ex.Message);
            return;
        }

        var cts = new CancellationTokenSource();
        var session = new CameraSession(snapshot.Id, client, cts, snapshot.EndpointUrl!);
        lock (_gate)
        {
            if (!_running || _sessions.ContainsKey(snapshot.Id))
            {
                cts.Dispose();
                client.Dispose();
                return;
            }
            _sessions[snapshot.Id] = session;
        }

        SetStatus(snapshot.Id, CameraOnlineStatus.Reconnecting, null);
        session.Task = Task.Run(() => RunSessionAsync(session, cts.Token));
    }

    private async Task StopSessionAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        string key = id.Trim();
        CameraSession? session;
        lock (_gate)
        {
            _sessions.TryGetValue(key, out session);
            if (session != null) _sessions.Remove(key);
        }
        if (session == null) return;

        session.Cts.Cancel();
        try { await session.Task.ConfigureAwait(false); } catch { }
        session.Client.Dispose();
        session.Cts.Dispose();
        _fps.Remove(key);
    }

    private async Task RunSessionAsync(CameraSession session, CancellationToken ct)
    {
        CameraBridgeClient client = session.Client;
        Action<CameraBridgeStatus> statusHandler = status => OnClientStatus(session.CameraId, status);
        client.StatusChanged += statusHandler;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? lastError = null;
                try
                {
                    await foreach (CameraFrame frame in client.OpenMjpegStreamAsync(ct).WithCancellation(ct).ConfigureAwait(false))
                        OnFrame(session.CameraId, frame);

                    if (ct.IsCancellationRequested) break;
                    lastError = client.Status.LastError ?? "MJPEG stream ended.";
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }

                if (ct.IsCancellationRequested) break;

                SetStatus(session.CameraId, CameraOnlineStatus.Error, lastError);

                try { await Task.Delay(_restartDelay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                if (ct.IsCancellationRequested) break;

                CameraDeviceSnapshot? current = _registry.Get(session.CameraId);
                if (current == null || !current.Enabled || string.IsNullOrWhiteSpace(current.EndpointUrl)) break;
                if (!string.Equals(current.EndpointUrl, session.EndpointUrl, StringComparison.OrdinalIgnoreCase)) break;

                SetStatus(session.CameraId, CameraOnlineStatus.Reconnecting, null);
            }
        }
        finally
        {
            client.StatusChanged -= statusHandler;
        }
    }

    private void OnClientStatus(string cameraId, CameraBridgeStatus status)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(cameraId, out CameraSession? session)) return;
            if (!ReferenceEquals(session.Client.Status, status)) return;
        }

        CameraOnlineStatus mapped = status.State switch
        {
            CameraBridgeConnectionState.Connected => CameraOnlineStatus.Online,
            CameraBridgeConnectionState.Connecting => CameraOnlineStatus.Reconnecting,
            CameraBridgeConnectionState.Reconnecting => CameraOnlineStatus.Reconnecting,
            CameraBridgeConnectionState.Error => CameraOnlineStatus.Error,
            _ => CameraOnlineStatus.Offline
        };
        SetStatus(cameraId, mapped, status.LastError);
    }

    private void OnFrame(string cameraId, CameraFrame frame)
    {
        double fps = _fps.Record(cameraId, frame.TimestampUtc);
        // A frame already in flight when the camera is removed is dropped (RecordFrame returns null).
        if (_registry.RecordFrame(cameraId, frame.TimestampUtc, fps, frame.Intrinsics) == null) return;

        Action<CameraFrame>? handler;
        lock (_gate) _handlers.TryGetValue(cameraId, out handler);
        try { handler?.Invoke(frame); } catch { /* a faulty routing handler must not kill the capture loop */ }
        try { FrameReceived?.Invoke(cameraId, frame); } catch { }
    }

    private void SetStatus(string cameraId, CameraOnlineStatus status, string? error)
    {
        CameraDeviceSnapshot? before = _registry.Get(cameraId);
        if (before == null) return;
        CameraDeviceSnapshot? after = _registry.UpdateStatus(cameraId, status, error);
        if (after == null) return;
        bool changed = before.Status != after.Status ||
                       !string.Equals(before.ErrorMessage, after.ErrorMessage, StringComparison.Ordinal);
        if (!changed) return;
        try { StatusChanged?.Invoke(cameraId, after.Status, after.ErrorMessage); } catch { }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
            throw new ObjectDisposedException(nameof(MultiCameraManager));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { StopAsync().ConfigureAwait(false).GetAwaiter().GetResult(); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await StopAsync().ConfigureAwait(false);
    }

    private sealed class CameraSession
    {
        public CameraSession(string cameraId, CameraBridgeClient client, CancellationTokenSource cts, string endpointUrl)
        {
            CameraId = cameraId;
            Client = client;
            Cts = cts;
            EndpointUrl = endpointUrl;
        }

        public string CameraId { get; }
        public CameraBridgeClient Client { get; }
        public CancellationTokenSource Cts { get; }
        public string EndpointUrl { get; }
        public Task Task { get; set; } = Task.CompletedTask;
    }

    private sealed class FpsCounter
    {
        private readonly Dictionary<string, (DateTimeOffset Last, double Ewma)> _state = new(StringComparer.OrdinalIgnoreCase);

        public double Record(string id, DateTimeOffset timestamp)
        {
            lock (_state)
            {
                if (!_state.TryGetValue(id, out (DateTimeOffset Last, double Ewma) state))
                {
                    _state[id] = (timestamp, 0);
                    return 0;
                }
                double dt = (timestamp - state.Last).TotalSeconds;
                if (dt <= 0) return Math.Round(state.Ewma, 2);
                double instant = 1.0 / dt;
                double ewma = state.Ewma <= 0 ? instant : state.Ewma * 0.6 + instant * 0.4;
                _state[id] = (timestamp, ewma);
                return Math.Round(ewma, 2);
            }
        }

        public void Remove(string id)
        {
            lock (_state) _state.Remove(id);
        }
    }
}
