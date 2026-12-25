using System;
using System.Net;

namespace VirtualPathVision.CameraBridge;

/// <summary>Configured connection, retry and stream-pairing behaviour of a <see cref="CameraBridgeClient"/>.</summary>
public sealed class CameraBridgeOptions
{
    /// <summary>CameraBridge base URL. A trailing <c>/&lt;CameraId&gt;</c> path is accepted and stripped.</summary>
    public string BaseUrl { get; set; } = "http://127.0.0.1:8080";

    /// <summary>Camera path segment served by the bridge (default <c>cam1</c>).</summary>
    public string CameraId { get; set; } = "cam1";

    /// <summary>Timeout for one one-shot HTTP request (intrinsics, depth PNG, RGB JPEG).</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Maximum wait for the next chunk of the MJPEG stream before treating it as stalled.</summary>
    public TimeSpan StreamReadTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Retries after the first attempt for one-shot calls and per-frame stream depth reads.</summary>
    public int MaxRetries { get; set; } = 3;

    /// <summary>Delay before the first retry; doubled on each subsequent retry.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Exponential backoff factor (clamped to at least 1).</summary>
    public double RetryBackoffFactor { get; set; } = 2.0;

    /// <summary>Upper bound for a single backoff delay.</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Consecutive stream failures (drop, timeout, connect error) tolerated before the stream ends in Error.</summary>
    public int MaxStreamReconnects { get; set; } = 3;

    /// <summary>Fetch <c>/cam1/depth</c> for every MJPEG frame so each <see cref="CameraFrame"/> has RGB + depth + intrinsics.</summary>
    public bool PairDepthOnStream { get; set; } = true;

    /// <summary>Decode each streamed JPEG to an RGB <see cref="Vision3D.ColorFrame"/> (off by default to keep capture cheap).</summary>
    public bool DecodeRgbOnStream { get; set; } = false;

    /// <summary>Refresh cached intrinsics every N streamed frames (<c>0</c> refreshes only on connect).</summary>
    public int IntrinsicsRefreshInterval { get; set; } = 30;

    public CameraBridgeOptions Clone() => new()
    {
        BaseUrl = BaseUrl,
        CameraId = CameraId,
        RequestTimeout = RequestTimeout,
        StreamReadTimeout = StreamReadTimeout,
        MaxRetries = MaxRetries,
        RetryBaseDelay = RetryBaseDelay,
        RetryBackoffFactor = RetryBackoffFactor,
        MaxRetryDelay = MaxRetryDelay,
        MaxStreamReconnects = MaxStreamReconnects,
        PairDepthOnStream = PairDepthOnStream,
        DecodeRgbOnStream = DecodeRgbOnStream,
        IntrinsicsRefreshInterval = IntrinsicsRefreshInterval
    };
}

/// <summary>Lifecycle state of a camera bridge connection.</summary>
public enum CameraBridgeConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Error
}

/// <summary>Immutable snapshot of a <see cref="CameraBridgeClient"/>'s connection state.</summary>
/// <param name="State">Lifecycle state</param>
/// <param name="LastFrameUtc">UTC time the last frame (streamed or captured) was received</param>
/// <param name="LastConnectedUtc">UTC time the connection last became healthy</param>
/// <param name="FramesReceived">Total frames received since construction</param>
/// <param name="Retries">Total retry/reconnect attempts made since construction</param>
/// <param name="LastError">Last error message, cleared on a successful connection</param>
public sealed record CameraBridgeStatus(
    CameraBridgeConnectionState State,
    DateTimeOffset? LastFrameUtc,
    DateTimeOffset? LastConnectedUtc,
    long FramesReceived,
    long Retries,
    string? LastError)
{
    public static CameraBridgeStatus Initial { get; } = new(
        CameraBridgeConnectionState.Disconnected, null, null, 0, 0, null);

    public bool IsConnected => State == CameraBridgeConnectionState.Connected;
}

/// <summary>Error raised for CameraBridge transport, HTTP-status or payload-contract failures.</summary>
public sealed class CameraBridgeException : Exception
{
    public CameraBridgeException(string message, bool transient, HttpStatusCode? statusCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        IsTransient = transient;
        StatusCode = statusCode;
    }

    /// <summary>True when the failure is worth retrying (network error, timeout, HTTP 408/429/5xx).</summary>
    public bool IsTransient { get; }

    public HttpStatusCode? StatusCode { get; }
}
