using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

namespace VirtualPathVision.Vision3D;

/// <summary>
/// Triangle mesh exchange: Wavefront OBJ and STL (binary + ASCII) read/write.
/// Loaded meshes fan-triangulate polygons and de-duplicate shared vertices.
/// </summary>
public static class MeshIo
{
    public static TriangleMesh Load(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".obj" => LoadObj(path),
            ".stl" => LoadStl(path),
            _ => throw new NotSupportedException($"Unsupported mesh format: {ext}")
        };
    }

    public static PointCloud3D ToPointCloud(TriangleMesh mesh)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        return new PointCloud3D(new List<Vector3>(mesh.Vertices));
    }

    public static void SaveObj(TriangleMesh mesh, string path)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        if (path == null) throw new ArgumentNullException(nameof(path));
        var inv = CultureInfo.InvariantCulture;
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        writer.WriteLine("# VirtualPathVision mesh");
        foreach (var v in mesh.Vertices)
            writer.WriteLine("v " + v.X.ToString("0.######", inv) + " " + v.Y.ToString("0.######", inv) + " " + v.Z.ToString("0.######", inv));
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
            writer.WriteLine("f " + (mesh.Indices[i] + 1) + " " + (mesh.Indices[i + 1] + 1) + " " + (mesh.Indices[i + 2] + 1));
    }

    public static void SaveStlBinary(TriangleMesh mesh, string path)
    {
        if (mesh == null) throw new ArgumentNullException(nameof(mesh));
        if (path == null) throw new ArgumentNullException(nameof(path));
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: false);
        var header = new byte[80];
        var tag = Encoding.ASCII.GetBytes("VirtualPathVision binary STL");
        Array.Copy(tag, header, Math.Min(tag.Length, header.Length));
        bw.Write(header);
        int count = mesh.TriangleCount;
        bw.Write((uint)count);
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            if ((uint)a >= (uint)mesh.Vertices.Count || (uint)b >= (uint)mesh.Vertices.Count || (uint)c >= (uint)mesh.Vertices.Count)
            {
                for (int k = 0; k < 12; k++) bw.Write(0f);
                bw.Write((ushort)0);
                continue;
            }
            var va = mesh.Vertices[a];
            var vb = mesh.Vertices[b];
            var vc = mesh.Vertices[c];
            var n = Vector3.Cross(vb - va, vc - va);
            if (n.LengthSquared() > 1e-12f) n = Vector3.Normalize(n);
            bw.Write(n.X); bw.Write(n.Y); bw.Write(n.Z);
            bw.Write(va.X); bw.Write(va.Y); bw.Write(va.Z);
            bw.Write(vb.X); bw.Write(vb.Y); bw.Write(vb.Z);
            bw.Write(vc.X); bw.Write(vc.Y); bw.Write(vc.Z);
            bw.Write((ushort)0);
        }
    }

    public static TriangleMesh LoadObj(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("OBJ file not found", path);
        var vertices = new List<Vector3>();
        var indices = new List<int>();
        var inv = CultureInfo.InvariantCulture;

        foreach (string rawLine in File.ReadLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            if (parts[0] == "v" && parts.Length >= 4)
            {
                if (float.TryParse(parts[1], NumberStyles.Float, inv, out float x) &&
                    float.TryParse(parts[2], NumberStyles.Float, inv, out float y) &&
                    float.TryParse(parts[3], NumberStyles.Float, inv, out float z))
                    vertices.Add(new Vector3(x, y, z));
            }
            else if (parts[0] == "f" && parts.Length >= 4)
            {
                var face = new List<int>(parts.Length - 1);
                for (int i = 1; i < parts.Length; i++)
                {
                    string token = parts[i];
                    int slash = token.IndexOf('/');
                    if (slash >= 0) token = token[..slash];
                    if (!int.TryParse(token, NumberStyles.Integer, inv, out int idx)) { face.Clear(); break; }
                    if (idx < 0) idx = vertices.Count + idx;
                    else idx -= 1;
                    if (idx < 0 || idx >= vertices.Count) { face.Clear(); break; }
                    face.Add(idx);
                }
                if (face.Count < 3) continue;
                for (int i = 1; i + 1 < face.Count; i++)
                {
                    indices.Add(face[0]);
                    indices.Add(face[i]);
                    indices.Add(face[i + 1]);
                }
            }
        }

        return new TriangleMesh(vertices, indices);
    }

    public static TriangleMesh LoadStl(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("STL file not found", path);
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 84)
        {
            uint triCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(80, 4));
            long expected = 84L + 50L * triCount;
            bool asciiHint = bytes.Length >= 5 &&
                             Encoding.ASCII.GetString(bytes, 0, 5).Equals("solid", StringComparison.OrdinalIgnoreCase);
            if (expected == bytes.Length && (!asciiHint || triCount > 0 && !LooksLikeAsciiStl(bytes)))
                return ParseBinaryStl(bytes, triCount);
        }
        return ParseAsciiStl(Encoding.UTF8.GetString(bytes));
    }

    private static bool LooksLikeAsciiStl(byte[] bytes)
    {
        int probe = Math.Min(bytes.Length, 512);
        string head = Encoding.ASCII.GetString(bytes, 0, probe);
        return head.Contains("facet", StringComparison.OrdinalIgnoreCase) &&
               head.Contains("vertex", StringComparison.OrdinalIgnoreCase);
    }

    private static TriangleMesh ParseBinaryStl(byte[] bytes, uint triCount)
    {
        var builder = new MeshBuilder();
        int offset = 84;
        for (uint i = 0; i < triCount; i++)
        {
            if (offset + 50 > bytes.Length) break;
            offset += 12; // skip normal
            Vector3 a = ReadVec3(bytes, offset); offset += 12;
            Vector3 b = ReadVec3(bytes, offset); offset += 12;
            Vector3 c = ReadVec3(bytes, offset); offset += 12 + 2;
            builder.AddTriangle(a, b, c);
        }
        return builder.Build();
    }

    private static Vector3 ReadVec3(byte[] bytes, int offset)
        => new(
            BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset, 4)),
            BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset + 4, 4)),
            BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset + 8, 4)));

    private static TriangleMesh ParseAsciiStl(string text)
    {
        var builder = new MeshBuilder();
        var inv = CultureInfo.InvariantCulture;
        var pending = new List<Vector3>(3);
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith("vertex", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4) continue;
            if (float.TryParse(parts[1], NumberStyles.Float, inv, out float x) &&
                float.TryParse(parts[2], NumberStyles.Float, inv, out float y) &&
                float.TryParse(parts[3], NumberStyles.Float, inv, out float z))
            {
                pending.Add(new Vector3(x, y, z));
                if (pending.Count == 3)
                {
                    builder.AddTriangle(pending[0], pending[1], pending[2]);
                    pending.Clear();
                }
            }
        }
        return builder.Build();
    }

    private sealed class MeshBuilder
    {
        private readonly List<Vector3> _vertices = new();
        private readonly List<int> _indices = new();
        private readonly Dictionary<Vector3, int> _lookup = new();

        public void AddTriangle(Vector3 a, Vector3 b, Vector3 c)
        {
            _indices.Add(AddVertex(a));
            _indices.Add(AddVertex(b));
            _indices.Add(AddVertex(c));
        }

        private int AddVertex(Vector3 v)
        {
            if (_lookup.TryGetValue(v, out int index)) return index;
            index = _vertices.Count;
            _vertices.Add(v);
            _lookup[v] = index;
            return index;
        }

        public TriangleMesh Build() => new(_vertices, _indices);
    }
}
