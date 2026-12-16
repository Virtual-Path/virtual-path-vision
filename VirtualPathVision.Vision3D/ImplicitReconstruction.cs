using System;
using System.Collections.Generic;
using System.Numerics;

namespace VirtualPathVision.Vision3D;

public static class ImplicitReconstruction
{
    /// <summary>
    /// Approximate watertight surface reconstruction with Surface Nets on a signed-distance grid
    /// derived from point normals oriented away from the cloud centroid.
    /// Suitable for closed/convex-ish objects; concave open scans should use Delaunay or enhance normals externally.
    /// </summary>
    public static TriangleMesh TriangulateImplicit(PointCloud3D cloud, int gridResolution = 28, int normalNeighbors = 10)
    {
        if (cloud == null) throw new ArgumentNullException(nameof(cloud));
        if (cloud.Count < 4) throw new ArgumentException("At least 4 points are required.", nameof(cloud));
        gridResolution = Math.Clamp(gridResolution, 8, 96);
        var bounds = cloud.GetBounds();
        var size = bounds.Size;
        float maxExtent = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        if (maxExtent <= 1e-6f) throw new ArgumentException("Cloud has zero extent.", nameof(cloud));
        float h = maxExtent / (gridResolution - 3);
        var origin = bounds.Min - new Vector3(h, h, h);
        int nx = Math.Max(4, (int)MathF.Ceiling(size.X / h) + 3);
        int ny = Math.Max(4, (int)MathF.Ceiling(size.Y / h) + 3);
        int nz = Math.Max(4, (int)MathF.Ceiling(size.Z / h) + 3);

        var points = cloud.Points;
        var tree = new KdTree3D(points);
        var normals = PointCloudNormals.Estimate(points, tree, normalNeighbors);
        var centroid = cloud.GetCentroid();
        for (int i = 0; i < normals.Length; i++)
        {
            if (Vector3.Dot(normals[i], points[i] - centroid) < 0f) normals[i] = -normals[i];
        }

        int Corner(int x, int y, int z) => (z * ny + y) * nx + x;
        var field = new float[nx * ny * nz];
        for (int z = 0; z < nz; z++)
            for (int y = 0; y < ny; y++)
                for (int x = 0; x < nx; x++)
                {
                    var q = origin + new Vector3(x * h, y * h, z * h);
                    int nearest = tree.Nearest(q, out _);
                    field[Corner(x, y, z)] = nearest >= 0
                        ? Vector3.Dot(q - points[nearest], normals[nearest])
                        : 1f;
                }

        int cvx = nx - 1, cvy = ny - 1, cvz = nz - 1;
        int CellIndex(int x, int y, int z) => (z * cvy + y) * cvx + x;
        var cellVertex = new int[cvx * cvy * cvz];
        for (int i = 0; i < cellVertex.Length; i++) cellVertex[i] = -1;
        var vertices = new List<Vector3>();
        var indices = new List<int>();

        int[,] off =
        {
            { 0, 0, 0 }, { 1, 0, 0 }, { 0, 1, 0 }, { 1, 1, 0 },
            { 0, 0, 1 }, { 1, 0, 1 }, { 0, 1, 1 }, { 1, 1, 1 }
        };
        int[,] edges =
        {
            { 0, 1 }, { 2, 3 }, { 4, 5 }, { 6, 7 },
            { 0, 2 }, { 1, 3 }, { 4, 6 }, { 5, 7 },
            { 0, 4 }, { 1, 5 }, { 2, 6 }, { 3, 7 }
        };
        for (int z = 0; z < cvz; z++)
            for (int y = 0; y < cvy; y++)
                for (int x = 0; x < cvx; x++)
                {
                    int mask = 0;
                    var values = new float[8];
                    var corners = new Vector3[8];
                    for (int c = 0; c < 8; c++)
                    {
                        int gx = x + off[c, 0], gy = y + off[c, 1], gz = z + off[c, 2];
                        values[c] = field[Corner(gx, gy, gz)];
                        corners[c] = origin + new Vector3(gx * h, gy * h, gz * h);
                        if (values[c] < 0f) mask |= 1 << c;
                    }
                    if (mask == 0 || mask == 255) continue;
                    Vector3 sum = Vector3.Zero;
                    int count = 0;
                    for (int e = 0; e < 12; e++)
                    {
                        int a = edges[e, 0], b = edges[e, 1];
                        if (((mask >> a) & 1) != ((mask >> b) & 1))
                        {
                            float va = values[a], vb = values[b];
                            float denom = va - vb;
                            float t = MathF.Abs(denom) > 1e-12f ? Math.Clamp(va / denom, 0f, 1f) : 0.5f;
                            sum += corners[a] + (corners[b] - corners[a]) * t;
                            count++;
                        }
                    }
                    if (count == 0) continue;
                    cellVertex[CellIndex(x, y, z)] = vertices.Count;
                    vertices.Add(sum / count);
                }

        void AddQuad(int c0, int c1, int c2, int c3, bool flip)
        {
            if (c0 < 0 || c1 < 0 || c2 < 0 || c3 < 0) return;
            if (flip)
            {
                indices.Add(c0); indices.Add(c3); indices.Add(c2);
                indices.Add(c0); indices.Add(c2); indices.Add(c1);
            }
            else
            {
                indices.Add(c0); indices.Add(c1); indices.Add(c2);
                indices.Add(c0); indices.Add(c2); indices.Add(c3);
            }
        }

        // X edges: normal +X, surrounding cells in Y and Z
        for (int z = 1; z < nz - 1; z++)
            for (int y = 1; y < ny - 1; y++)
                for (int x = 0; x < nx - 1; x++)
                {
                    float v0 = field[Corner(x, y, z)], v1 = field[Corner(x + 1, y, z)];
                    if ((v0 < 0f) == (v1 < 0f)) continue;
                    int c0 = cellVertex[CellIndex(x, y - 1, z - 1)];
                    int c1 = cellVertex[CellIndex(x, y, z - 1)];
                    int c2 = cellVertex[CellIndex(x, y, z)];
                    int c3 = cellVertex[CellIndex(x, y - 1, z)];
                    AddQuad(c0, c1, c2, c3, v0 >= 0f);
                }

        // Y edges: normal +Y, surrounding cells in Z and X
        for (int z = 1; z < nz - 1; z++)
            for (int y = 0; y < ny - 1; y++)
                for (int x = 1; x < nx - 1; x++)
                {
                    float v0 = field[Corner(x, y, z)], v1 = field[Corner(x, y + 1, z)];
                    if ((v0 < 0f) == (v1 < 0f)) continue;
                    int c0 = cellVertex[CellIndex(x - 1, y, z - 1)];
                    int c1 = cellVertex[CellIndex(x - 1, y, z)];
                    int c2 = cellVertex[CellIndex(x, y, z)];
                    int c3 = cellVertex[CellIndex(x, y, z - 1)];
                    AddQuad(c0, c1, c2, c3, v0 >= 0f);
                }

        // Z edges: normal +Z, surrounding cells in X and Y
        for (int z = 0; z < nz - 1; z++)
            for (int y = 1; y < ny - 1; y++)
                for (int x = 1; x < nx - 1; x++)
                {
                    float v0 = field[Corner(x, y, z)], v1 = field[Corner(x, y, z + 1)];
                    if ((v0 < 0f) == (v1 < 0f)) continue;
                    int c0 = cellVertex[CellIndex(x - 1, y - 1, z)];
                    int c1 = cellVertex[CellIndex(x, y - 1, z)];
                    int c2 = cellVertex[CellIndex(x, y, z)];
                    int c3 = cellVertex[CellIndex(x - 1, y, z)];
                    AddQuad(c0, c1, c2, c3, v0 >= 0f);
                }

        return new TriangleMesh(vertices, indices);
    }
}
