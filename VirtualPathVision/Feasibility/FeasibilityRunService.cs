using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualPathVision.Feasibility;

/// <summary>A stored feasibility run: server-assigned id, report and storage timestamp.</summary>
public sealed record FeasibilityRecord(string Id, FeasibilityReport Report, DateTimeOffset StoredAtUtc);

/// <summary>
/// Bounded in-memory store of recent feasibility reports (newest first). The report body stays
/// pure contract v1; the server id lives only in the API wrapper / response headers.
/// </summary>
public sealed class FeasibilityReportStore
{
    public const int DefaultCapacity = 50;
    private readonly object _gate = new();
    private readonly LinkedList<FeasibilityRecord> _items = new();
    private readonly Dictionary<string, FeasibilityRecord> _byId = new(StringComparer.Ordinal);
    private readonly int _capacity;

    public FeasibilityReportStore(int capacity = DefaultCapacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    public int Capacity => _capacity;

    public int Count
    {
        get { lock (_gate) return _byId.Count; }
    }

    public FeasibilityRecord Add(FeasibilityRecord record)
    {
        if (record == null) throw new ArgumentNullException(nameof(record));
        if (string.IsNullOrWhiteSpace(record.Id)) throw new ArgumentException("Record id is required.", nameof(record));
        lock (_gate)
        {
            _items.AddFirst(record);
            _byId[record.Id] = record;
            while (_items.Count > _capacity)
            {
                LinkedListNode<FeasibilityRecord> last = _items.Last!;
                _items.RemoveLast();
                _byId.Remove(last.Value.Id);
            }
        }
        return record;
    }

    public FeasibilityRecord? Get(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate) return _byId.TryGetValue(id, out FeasibilityRecord? record) ? record : null;
    }

    public FeasibilityRecord? Latest
    {
        get { lock (_gate) return _items.First?.Value; }
    }

    /// <summary>Newest-first slice; <paramref name="limit"/> is clamped to 1..capacity.</summary>
    public IReadOnlyList<FeasibilityRecord> GetRecent(int limit)
    {
        int take = Math.Clamp(limit, 1, _capacity);
        lock (_gate) return _items.Take(take).ToList();
    }
}

/// <summary>
/// Executes a validation request and records the report. Used by <c>LocalApiServer</c>'s
/// <c>POST /api/v1/feasibility</c> route and by the UI / tests.
/// </summary>
public sealed class FeasibilityRunService
{
    private readonly FeasibilityValidator _validator;
    private readonly FeasibilityReportStore _store;
    private readonly TimeProvider _timeProvider;

    public FeasibilityRunService(
        FeasibilityValidator? validator = null,
        FeasibilityReportStore? store = null,
        TimeProvider? timeProvider = null)
    {
        _validator = validator ?? new FeasibilityValidator();
        _store = store ?? new FeasibilityReportStore();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public FeasibilityValidator Validator => _validator;

    public FeasibilityReportStore Store => _store;

    public async Task<FeasibilityRecord> RunAsync(FeasibilityRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        FeasibilityReport report = await _validator.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        var record = new FeasibilityRecord(
            Guid.NewGuid().ToString("N"),
            report,
            _timeProvider.GetUtcNow().ToUniversalTime());
        _store.Add(record);
        return record;
    }
}
