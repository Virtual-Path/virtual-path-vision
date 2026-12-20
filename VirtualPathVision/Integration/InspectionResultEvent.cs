using System;
using System.Text.Json;

namespace VirtualPathVision.Integration;

/// <summary>
/// Standard inspection-result event exposed by the local REST/SSE API (SSE),
/// webhook and MQTT publisher. Timestamps are UTC ISO-8601; field names are
/// camelCase via <see cref="IntegrationJson.Options"/>.
/// </summary>
public sealed record InspectionResultEvent(
    string EventId,
    DateTimeOffset TimestampUtc,
    string SchemaVersion,
    string DeviceId,
    string Source,
    string Sn,
    bool Passed,
    string Verdict,
    int StableFrames,
    double Confidence,
    string? DefectType,
    string? DefectDesc,
    int PassedCount,
    int FailedCount,
    double YieldRate,
    long? WorkOrderId = null);

/// <summary>Current event schema version.</summary>
public static class InspectionResultSchema
{
    public const string Version = "1.0";
}

/// <summary>Shared JSON options for integration payloads (camelCase, ISO dates).</summary>
public static class IntegrationJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
