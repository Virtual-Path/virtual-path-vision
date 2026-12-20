using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;

namespace VirtualPathVision.Integration;

/// <summary>
/// Thread-safe bounded in-memory ring buffer of inspection results plus
/// real-time fan-out subscriptions (used by the SSE endpoint).
/// </summary>
public sealed class InspectionResultStore
{
    private readonly object _gate = new();
    private readonly LinkedList<InspectionResultEvent> _events = new();
    private readonly List<Channel<InspectionResultEvent>> _subscribers = new();
    private readonly int _capacity;

    public InspectionResultStore(int capacity = 200)
    {
        _capacity = Math.Clamp(capacity, 1, 5000);
    }

    public void Add(InspectionResultEvent result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));

        Channel<InspectionResultEvent>[] subscribers;
        lock (_gate)
        {
            _events.AddLast(result);
            while (_events.Count > _capacity) _events.RemoveFirst();
            subscribers = _subscribers.ToArray();
        }

        foreach (var channel in subscribers)
            channel.Writer.TryWrite(result);
    }

    public InspectionResultEvent? Latest
    {
        get { lock (_gate) return _events.Last?.Value; }
    }

    public int Count
    {
        get { lock (_gate) return _events.Count; }
    }

    /// <summary>Returns up to <paramref name="limit"/> results, newest first.</summary>
    public IReadOnlyList<InspectionResultEvent> GetRecent(int limit)
    {
        if (limit <= 0) return Array.Empty<InspectionResultEvent>();
        limit = Math.Min(limit, 200);
        lock (_gate)
        {
            var list = new List<InspectionResultEvent>(Math.Min(limit, _events.Count));
            for (var node = _events.Last; node != null && list.Count < limit; node = node.Previous)
                list.Add(node.Value);
            return list;
        }
    }

    /// <summary>
    /// Creates a live subscription that receives all subsequently added results.
    /// Dispose the subscription to detach it; slow subscribers drop oldest items.
    /// </summary>
    public InspectionResultSubscription Subscribe()
    {
        var channel = Channel.CreateBounded<InspectionResultEvent>(new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
        lock (_gate) _subscribers.Add(channel);
        return new InspectionResultSubscription(this, channel);
    }

    private void Unsubscribe(Channel<InspectionResultEvent> channel)
    {
        lock (_gate) _subscribers.Remove(channel);
        channel.Writer.TryComplete();
    }

    public sealed class InspectionResultSubscription : IDisposable
    {
        private readonly InspectionResultStore _owner;
        private readonly Channel<InspectionResultEvent> _channel;
        private int _disposed;

        internal InspectionResultSubscription(InspectionResultStore owner, Channel<InspectionResultEvent> channel)
        {
            _owner = owner;
            _channel = channel;
        }

        public ChannelReader<InspectionResultEvent> Reader => _channel.Reader;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                _owner.Unsubscribe(_channel);
        }
    }
}
