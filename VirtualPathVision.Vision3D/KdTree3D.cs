using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

/// <summary>Static KD-tree over 3D points for nearest-neighbour queries.</summary>
public sealed class KdTree3D
{
    private struct Node
    {
        public int PointIndex;
        public int Left;
        public int Right;
        public int Axis;
    }

    private sealed class AxisComparer : IComparer<int>
    {
        private readonly Vector3[] _points;
        private readonly int _axis;
        public AxisComparer(Vector3[] points, int axis) { _points = points; _axis = axis; }
        public int Compare(int a, int b)
        {
            float va = _axis == 0 ? _points[a].X : _axis == 1 ? _points[a].Y : _points[a].Z;
            float vb = _axis == 0 ? _points[b].X : _axis == 1 ? _points[b].Y : _points[b].Z;
            return va.CompareTo(vb);
        }
    }

    private readonly Vector3[] _points;
    private readonly List<Node> _nodes = new();
    private readonly int _root = -1;

    public int Count => _points.Length;

    public KdTree3D(IReadOnlyList<Vector3> points)
    {
        _points = new Vector3[points.Count];
        for (int i = 0; i < points.Count; i++) _points[i] = points[i];
        if (_points.Length == 0) return;
        var indices = new int[_points.Length];
        for (int i = 0; i < indices.Length; i++) indices[i] = i;
        _root = Build(indices, 0, indices.Length, 0);
    }

    private int Build(int[] indices, int start, int count, int depth)
    {
        if (count <= 0) return -1;
        int axis = depth % 3;
        Array.Sort(indices, start, count, new AxisComparer(_points, axis));
        int mid = start + count / 2;
        int nodeIndex = _nodes.Count;
        _nodes.Add(default);
        int left = Build(indices, start, mid - start, depth + 1);
        int right = Build(indices, mid + 1, start + count - mid - 1, depth + 1);
        _nodes[nodeIndex] = new Node { PointIndex = indices[mid], Left = left, Right = right, Axis = axis };
        return nodeIndex;
    }

    public int Nearest(Vector3 query, out float bestDistanceSquared, float maxDistanceSquared = float.PositiveInfinity)
    {
        int bestIndex = -1;
        float best = maxDistanceSquared;
        if (_root >= 0) SearchNearest(_root, query, ref bestIndex, ref best);
        bestDistanceSquared = bestIndex < 0 ? float.PositiveInfinity : best;
        return bestIndex;
    }

    private void SearchNearest(int nodeIndex, Vector3 query, ref int bestIndex, ref float best)
    {
        if (nodeIndex < 0) return;
        var node = _nodes[nodeIndex];
        var p = _points[node.PointIndex];
        float dx = query.X - p.X, dy = query.Y - p.Y, dz = query.Z - p.Z;
        float distSq = dx * dx + dy * dy + dz * dz;
        if (distSq < best) { best = distSq; bestIndex = node.PointIndex; }

        float diff = node.Axis == 0 ? query.X - p.X : node.Axis == 1 ? query.Y - p.Y : query.Z - p.Z;
        int near = diff <= 0 ? node.Left : node.Right;
        int far = diff <= 0 ? node.Right : node.Left;
        SearchNearest(near, query, ref bestIndex, ref best);
        if (diff * diff < best) SearchNearest(far, query, ref bestIndex, ref best);
    }

    public void RadiusSearch(Vector3 query, float radius, List<int> results)
    {
        if (results == null) throw new ArgumentNullException(nameof(results));
        results.Clear();
        if (_root < 0 || radius <= 0f) return;
        float radiusSq = radius * radius;
        SearchRadius(_root, query, radiusSq, results);
    }

    private void SearchRadius(int nodeIndex, Vector3 query, float radiusSq, List<int> results)
    {
        if (nodeIndex < 0) return;
        var node = _nodes[nodeIndex];
        var p = _points[node.PointIndex];
        float dx = query.X - p.X, dy = query.Y - p.Y, dz = query.Z - p.Z;
        float distSq = dx * dx + dy * dy + dz * dz;
        if (distSq <= radiusSq) results.Add(node.PointIndex);
        float diff = node.Axis == 0 ? query.X - p.X : node.Axis == 1 ? query.Y - p.Y : query.Z - p.Z;
        if (diff <= 0)
        {
            SearchRadius(node.Left, query, radiusSq, results);
            if (diff * diff <= radiusSq) SearchRadius(node.Right, query, radiusSq, results);
        }
        else
        {
            SearchRadius(node.Right, query, radiusSq, results);
            if (diff * diff <= radiusSq) SearchRadius(node.Left, query, radiusSq, results);
        }
    }

    /// <summary>Return up to k nearest points with their squared distances, sorted ascending.</summary>
    public List<(int Index, float DistanceSquared)> KNearest(Vector3 query, int k, int excludeIndex = -1)
    {
        var result = new List<(int Index, float DistanceSquared)>();
        if (_root < 0 || k <= 0) return result;
        var heap = new PriorityQueue<int, float>();
        SearchKNearest(_root, query, k, excludeIndex, heap, out _);

        var entries = new List<(int Index, float DistSq)>();
        while (heap.Count > 0)
        {
            int idx = heap.Dequeue();
            var p = _points[idx];
            float dx = query.X - p.X, dy = query.Y - p.Y, dz = query.Z - p.Z;
            entries.Add((idx, dx * dx + dy * dy + dz * dz));
        }
        entries.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
        foreach (var e in entries) result.Add((e.Index, e.DistSq));
        return result;
    }

    private void SearchKNearest(int nodeIndex, Vector3 query, int k, int excludeIndex,
        PriorityQueue<int, float> heap, out float worstDistSq)
    {
        worstDistSq = WorstSquared(heap, k);
        if (nodeIndex < 0) return;
        var node = _nodes[nodeIndex];
        var p = _points[node.PointIndex];
        float dx = query.X - p.X, dy = query.Y - p.Y, dz = query.Z - p.Z;
        float distSq = dx * dx + dy * dy + dz * dz;
        if (node.PointIndex != excludeIndex && (heap.Count < k || distSq < worstDistSq))
        {
            heap.Enqueue(node.PointIndex, -distSq);
            if (heap.Count > k) heap.Dequeue();
        }
        worstDistSq = WorstSquared(heap, k);
        float diff = node.Axis == 0 ? query.X - p.X : node.Axis == 1 ? query.Y - p.Y : query.Z - p.Z;
        int near = diff <= 0 ? node.Left : node.Right;
        int far = diff <= 0 ? node.Right : node.Left;
        SearchKNearest(near, query, k, excludeIndex, heap, out worstDistSq);
        if (diff * diff <= worstDistSq) SearchKNearest(far, query, k, excludeIndex, heap, out worstDistSq);
        worstDistSq = WorstSquared(heap, k);
    }

    private static float WorstSquared(PriorityQueue<int, float> heap, int k)
    {
        if (heap.Count < k) return float.PositiveInfinity;
        heap.TryPeek(out _, out float priority);
        return -priority;
    }
}
