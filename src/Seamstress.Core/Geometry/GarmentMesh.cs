using System.Numerics;
using Seamstress.Core.Model;

namespace Seamstress.Core.Geometry;

/// <summary>Triangle mesh of one pattern piece.</summary>
public sealed class PieceMesh
{
    public required string PieceId { get; init; }

    /// <summary>Vertices in the piece's local pattern space (cm). Boundary vertices come first.</summary>
    public required Vector2[] Points { get; init; }

    /// <summary>Counter-clockwise triangles.</summary>
    public required int[] Triangles { get; init; }

    /// <summary>For each outline edge, its vertices from the edge's start point to its end point.</summary>
    public required int[][] EdgeChains { get; init; }

    /// <summary>For each internal line, its vertices in order.</summary>
    public Dictionary<string, int[]> InternalChains { get; init; } = new();

    public required int BoundaryCount { get; init; }

    /// <summary>
    /// Faces as they are shown and exported: quads and triangles when the garment uses quad topology, otherwise null
    /// (the faces are simply <see cref="Triangles"/>). Each quad is two triangles of the simulation mesh, so
    /// both describe exactly the same surface.
    /// </summary>
    public int[][]? Polygons { get; init; }

    /// <summary>Fingerprint of the vertex layout; a stored drape is only valid for the same key.</summary>
    public required string Key { get; init; }

    public int VertexCount => Points.Length;
    public int TriangleCount => Triangles.Length / 3;

    /// <summary>Number of faces in the exported topology.</summary>
    public int FaceCount => Polygons?.Length ?? TriangleCount;
    public int QuadCount => Polygons?.Count(p => p.Length == 4) ?? 0;

    /// <summary>
    /// Every face of the exported topology as its vertex indices: counter-clockwise, or clockwise when the piece's
    /// normals are flipped.
    /// </summary>
    public IEnumerable<int[]> Faces(bool flipped = false)
    {
        if (Polygons != null)
        {
            foreach (var polygon in Polygons)
                yield return flipped ? polygon.Reverse().ToArray() : polygon;
            yield break;
        }
        for (int t = 0; t < Triangles.Length; t += 3)
            yield return flipped ? new[] { Triangles[t], Triangles[t + 2], Triangles[t + 1] } : new[] { Triangles[t], Triangles[t + 1], Triangles[t + 2] };
    }

    /// <summary>
    /// The triangles as they are shown and exported. The simulation always uses <see cref="Triangles"/>; a piece
    /// with flipped normals is drawn with each triangle wound the other way.
    /// </summary>
    public int[] ShownTriangles(bool flipped)
    {
        if (!flipped)
            return Triangles;
        var result = new int[Triangles.Length];
        for (int t = 0; t < Triangles.Length; t += 3)
        {
            result[t] = Triangles[t];
            result[t + 1] = Triangles[t + 2];
            result[t + 2] = Triangles[t + 1];
        }
        return result;
    }
}

/// <summary>A closed triangle surface: two offset copies of a sheet joined by walls along its boundary.</summary>
public sealed class SurfaceShell
{
    public required Vector3[] Positions { get; init; }
    public required Vector3[] Normals { get; init; }
    public required Vector2[] Uvs { get; init; }
    public required int[] Triangles { get; init; }
}

/// <summary>A pair of mesh vertices joined by a seam.</summary>
public readonly record struct Stitch(int PieceA, int VertexA, int PieceB, int VertexB);

/// <summary>Meshes of every piece in a garment plus the vertex pairs its seams join.</summary>
public sealed class GarmentMesh
{
    public required Garment Garment { get; init; }
    public required List<PieceMesh> Pieces { get; init; }
    public required List<Stitch> Stitches { get; init; }

    public int TriangleCount => Pieces.Sum(p => p.TriangleCount);
    public int FaceCount => Pieces.Sum(p => p.FaceCount);
    public int QuadCount => Pieces.Sum(p => p.QuadCount);
    public int VertexCount => Pieces.Sum(p => p.VertexCount);

    public PieceMesh? Find(string pieceId) => Pieces.FirstOrDefault(p => p.PieceId == pieceId);
}

public static class Mesher
{
    /// <summary>Builds simulation meshes for every piece of a garment at its current particle distance and subdivision setting.</summary>
    public static GarmentMesh Build(Garment garment)
    {
        var pieces = garment.Pieces.Where(p => p.Points.Count >= 3).ToList();
        var pieceIndex = new Dictionary<string, int>();
        for (int i = 0; i < pieces.Count; i++)
            pieceIndex[pieces[i].Id] = i;

        // Sewn edges must have the same number of segments so their vertices pair up one to one. Internal lines take
        // part in the same count so a line sewn to an edge can share its subdivision.
        var edgeOffset = new int[pieces.Count + 1];
        var lineOffset = new int[pieces.Count + 1];
        for (int i = 0; i < pieces.Count; i++)
        {
            edgeOffset[i + 1] = edgeOffset[i] + pieces[i].EdgeCount;
            lineOffset[i + 1] = lineOffset[i] + pieces[i].InternalLines.Count;
        }
        int edgeTotal = edgeOffset[^1];
        var segments = new int[edgeTotal + lineOffset[^1]];
        var parent = new int[segments.Length];
        for (int i = 0; i < pieces.Count; i++)
        {
            float distance = garment.EffectiveMeshDistance(pieces[i]);
            for (int e = 0; e < pieces[i].EdgeCount; e++)
            {
                int id = edgeOffset[i] + e;
                parent[id] = id;
                float length = Outline.EdgeLength(pieces[i], e);
                int n = Math.Max(1, (int)MathF.Ceiling(length / distance - 1e-3f));
                if (Outline.IsCurved(pieces[i], e))
                    n = Math.Max(n, 3);
                segments[id] = Math.Min(n, 2000);
            }
            for (int l = 0; l < pieces[i].InternalLines.Count; l++)
            {
                int id = edgeTotal + lineOffset[i] + l;
                parent[id] = id;
                var line = pieces[i].InternalLines[l];
                float length = Outline.InternalLineLength(line);
                int n = Math.Max(line.Points.Count - 1,
                    (int)MathF.Ceiling(length / distance - 1e-3f));
                segments[id] = Math.Min(n, 2000);
            }
        }

        int Find(int a)
        {
            while (parent[a] != a)
                a = parent[a] = parent[parent[a]];
            return a;
        }

        int Endpoint(int piece, EdgeRef end)
        {
            if (end.IsLine)
            {
                var line = pieces[piece].FindInternalLine(end.LineId);
                if (line == null)
                    return -1;
                int index = pieces[piece].InternalLines.IndexOf(line);
                return index < 0 ? -1 : edgeTotal + lineOffset[piece] + index;
            }
            return end.Edge >= 0 && end.Edge < pieces[piece].EdgeCount ? edgeOffset[piece] + end.Edge : -1;
        }

        var validSeams = new List<(Seam Seam, int A, int B)>();
        foreach (var seam in garment.Seams)
        {
            if (!pieceIndex.TryGetValue(seam.A.PieceId, out int pa) || !pieceIndex.TryGetValue(seam.B.PieceId, out int pb))
                continue;
            int a = Endpoint(pa, seam.A), b = Endpoint(pb, seam.B);
            if (a < 0 || b < 0 || a == b)
                continue;
            validSeams.Add((seam, a, b));
            int ra = Find(a), rb = Find(b);
            if (ra != rb)
            {
                parent[rb] = ra;
                segments[ra] = Math.Max(segments[ra], segments[rb]);
            }
        }
        for (int i = 0; i < segments.Length; i++)
            segments[i] = segments[Find(i)];

        var meshes = new List<PieceMesh>(pieces.Count);
        for (int i = 0; i < pieces.Count; i++)
        {
            var counts = new int[pieces[i].EdgeCount];
            Array.Copy(segments, edgeOffset[i], counts, 0, counts.Length);
            var lineCounts = new int[pieces[i].InternalLines.Count];
            Array.Copy(segments, edgeTotal + lineOffset[i], lineCounts, 0, lineCounts.Length);
            meshes.Add(BuildPiece(pieces[i], counts, garment.EffectiveMeshDistance(pieces[i]), garment.Topology, lineCounts));
        }

        var stitches = new List<Stitch>();
        foreach (var (seam, a, b) in validSeams)
        {
            int pa = pieceIndex[seam.A.PieceId], pb = pieceIndex[seam.B.PieceId];
            var chainA = Chain(meshes[pa], seam.A);
            var chainB = Chain(meshes[pb], seam.B);
            if (chainA == null || chainB == null)
                continue;
            int n = Math.Min(chainA.Length, chainB.Length);
            for (int k = 0; k < n; k++)
            {
                int va = chainA[k];
                int vb = seam.Reversed ? chainB[k] : chainB[chainB.Length - 1 - k];
                if (pa == pb && va == vb)
                    continue;
                stitches.Add(new Stitch(pa, va, pb, vb));
            }
        }

        return new GarmentMesh { Garment = garment, Pieces = meshes, Stitches = stitches };
    }

    private static int[]? Chain(PieceMesh mesh, EdgeRef end)
        => end.IsLine
            ? mesh.InternalChains.GetValueOrDefault(end.LineId ?? "")
            : end.Edge >= 0 && end.Edge < mesh.EdgeChains.Length ? mesh.EdgeChains[end.Edge] : null;

    /// <summary>Triangulates one piece with the given number of segments on each outline and hole edge.</summary>
    public static PieceMesh BuildPiece(PatternPiece piece, int[] edgeSegments, float particleDistance,
        MeshTopology topology = MeshTopology.Triangles, IReadOnlyList<int>? lineSegments = null)
    {
        bool quads = topology == MeshTopology.Quads;
        int edgeCount = piece.EdgeCount;
        var boundary = new List<Vector2>();
        var chains = new int[edgeCount][];
        var starts = new int[edgeCount];
        var samples = new Vector2[edgeCount][];
        for (int e = 0; e < edgeCount; e++)
        {
            starts[e] = boundary.Count;
            samples[e] = Outline.SampleEdge(piece, e, edgeSegments[e]);
            for (int k = 0; k < edgeSegments[e]; k++)
                boundary.Add(samples[e][k]);
        }
        int boundaryCount = boundary.Count;
        for (int e = 0; e < edgeCount; e++)
        {
            var chain = new int[edgeSegments[e] + 1];
            for (int k = 0; k < edgeSegments[e]; k++)
                chain[k] = starts[e] + k;
            chain[^1] = starts[piece.NextPoint(e)];
            chains[e] = chain;
        }

        // The boundary vertices of the outline and of each hole, as closed polygons.
        var loops = piece.Loops().Select(l => (First: starts[l.Start], End: l.Start + l.Loop.Count < edgeCount ? starts[l.Start + l.Loop.Count] : boundaryCount)).ToList();
        List<Vector2> LoopPolygon(IReadOnlyList<Vector2> all, int loop)
            => Enumerable.Range(loops[loop].First, loops[loop].End - loops[loop].First).Select(i => all[i]).ToList();
        var outer = LoopPolygon(boundary, 0);
        var holes = Enumerable.Range(1, loops.Count - 1).Select(l => LoopPolygon(boundary, l)).ToList();
        bool OnCloth(List<Vector2> outline, List<List<Vector2>> cutouts, Vector2 p)
            => Outline.Contains(outline, p) && !cutouts.Any(h => Outline.Contains(h, p));

        float h = particleDistance;
        // The side of each edge the cloth is on: the inside of the outline, the outside of a hole.
        var inwardSign = new float[edgeCount];
        int loopIndex = 0;
        foreach (var (loop, start) in piece.Loops())
        {
            float area = Outline.SignedArea(loopIndex == 0 ? outer : holes[loopIndex - 1]);
            float sign = (area >= 0 ? 1f : -1f) * (loopIndex == 0 ? 1f : -1f);
            for (int e = start; e < start + loop.Count; e++)
                inwardSign[e] = sign;
            loopIndex++;
        }

        // Lattice of interior points, kept clear of the outline so boundary edges survive triangulation: staggered
        // rows give near-equilateral triangles, a square grid gives cells that pair up into quads.
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var p in outer)
        {
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }
        var points = new List<Vector2>(boundary);
        var internalChains = new Dictionary<string, int[]>();
        var internalBow = new List<(int Index, Vector2 Normal)>();
        var constrainedEdges = new HashSet<long>();
        for (int li = 0; li < piece.InternalLines.Count; li++)
        {
            var line = piece.InternalLines[li];
            if (line.Points.Count < 2)
                continue;
            int requested = lineSegments != null && li < lineSegments.Count ? lineSegments[li] : 0;
            if (requested <= 0)
                requested = Math.Max(line.Points.Count - 1, (int)MathF.Ceiling(Outline.InternalLineLength(line) / h - 1e-3f));
            var counts = Outline.InternalLineSegments(line, requested);
            var sampled = Outline.SampleInternalLine(line, counts);
            var chain = new int[sampled.Length];
            for (int k = 0; k < sampled.Length; k++)
            {
                int existing = -1;
                for (int i = 0; i < points.Count; i++)
                {
                    if (Vector2.DistanceSquared(points[i], sampled[k]) <= 1e-8f)
                    {
                        existing = i;
                        break;
                    }
                }
                if (existing >= 0)
                {
                    chain[k] = existing;
                    continue;
                }
                chain[k] = points.Count;
                points.Add(sampled[k]);
                if (k > 0 && k + 1 < sampled.Length)
                {
                    var direction = sampled[k + 1] - sampled[k - 1];
                    var normal = direction.LengthSquared() > 1e-12f
                        ? Vector2.Normalize(new Vector2(-direction.Y, direction.X))
                        : Vector2.Zero;
                    internalBow.Add((chain[k], normal));
                }
            }
            internalChains[line.Id] = chain;
            for (int k = 0; k + 1 < chain.Length; k++)
            {
                int a = chain[k], b = chain[k + 1];
                constrainedEdges.Add(a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a);
            }
        }
        int fixedCount = points.Count;
        var centre = (min + max) / 2;
        float rowHeight = quads ? h : h * 0.8660254f;
        int rows = (int)MathF.Ceiling((max.Y - min.Y) / rowHeight / 2) + 1;
        int cols = (int)MathF.Ceiling((max.X - min.X) / h / 2) + 1;
        float clearance = h * 0.55f;
        if ((long)rows * cols < 4_000_000)
        {
            for (int r = -rows; r <= rows; r++)
            {
                float y = centre.Y + r * rowHeight;
                float shift = quads || (r & 1) == 0 ? 0 : h * 0.5f;
                for (int c = -cols; c <= cols; c++)
                {
                    var p = new Vector2(centre.X + c * h + shift, y);
                    if (p.X < min.X || p.X > max.X || p.Y < min.Y || p.Y > max.Y)
                        continue;
                    if (!OnCloth(outer, holes, p))
                        continue;
                    if (Outline.DistanceToPolyline(p, outer, true) < clearance || holes.Any(hole => Outline.DistanceToPolyline(p, hole, true) < clearance))
                        continue;
                    if (piece.InternalLines.Any(line => line.Points.Count >= 2 && Outline.DistanceToInternalLine(line, p) < clearance))
                        continue;
                    points.Add(p);
                }
            }
        }

        // Triangulate slightly perturbed copies of the points: collinear boundary samples are bowed inwards so they
        // never form zero-area triangles inside the piece, and lattice points are jittered out of exact alignment.
        int total = points.Count;
        var xs = new double[total];
        var ys = new double[total];
        for (int e = 0; e < edgeCount; e++)
        {
            int n = edgeSegments[e];
            var a = samples[e][0];
            var b = samples[e][n];
            var dir = b - a;
            float len = dir.Length();
            var inward = len > 1e-9f ? new Vector2(-dir.Y, dir.X) / len * inwardSign[e] : Vector2.Zero;
            for (int k = 0; k < n; k++)
            {
                double t = k / (double)n;
                double bow = 4 * t * (1 - t) * h * 1e-5;
                xs[starts[e] + k] = samples[e][k].X + inward.X * bow;
                ys[starts[e] + k] = samples[e][k].Y + inward.Y * bow;
            }
        }
        uint seed = 0x9E3779B9;
        for (int i = boundaryCount; i < fixedCount; i++)
        {
            xs[i] = points[i].X;
            ys[i] = points[i].Y;
        }
        foreach (var (index, normal) in internalBow)
        {
            xs[index] = points[index].X + normal.X * h * 1e-5;
            ys[index] = points[index].Y + normal.Y * h * 1e-5;
        }
        for (int i = fixedCount; i < total; i++)
        {
            seed = seed * 1664525 + 1013904223;
            double jx = ((seed >> 8) & 0xFFFF) / 65535.0 - 0.5;
            seed = seed * 1664525 + 1013904223;
            double jy = ((seed >> 8) & 0xFFFF) / 65535.0 - 0.5;
            xs[i] = points[i].X + jx * h * 2e-3;
            ys[i] = points[i].Y + jy * h * 2e-3;
        }

        var constraints = new List<(int A, int B)>(constrainedEdges.Count);
        foreach (var line in piece.InternalLines)
        {
            if (!internalChains.TryGetValue(line.Id, out var chain))
                continue;
            for (int k = 0; k + 1 < chain.Length; k++)
                constraints.Add((chain[k], chain[k + 1]));
        }
        var raw = Delaunay.Triangulate(xs, ys, constraints);
        var displaced = new Vector2[boundaryCount];
        for (int i = 0; i < boundaryCount; i++)
            displaced[i] = new Vector2((float)xs[i], (float)ys[i]);
        var displacedOuter = LoopPolygon(displaced, 0);
        var displacedHoles = Enumerable.Range(1, loops.Count - 1).Select(l => LoopPolygon(displaced, l)).ToList();

        var triangles = new List<int>(raw.Length);
        double minArea = (double)h * h * 1e-3;
        for (int t = 0; t < raw.Length; t += 3)
        {
            int a = raw[t], b = raw[t + 1], c = raw[t + 2];
            double area = ((xs[b] - xs[a]) * (ys[c] - ys[a]) - (ys[b] - ys[a]) * (xs[c] - xs[a])) * 0.5;
            if (area < minArea)
                continue;
            var centroid = new Vector2((float)((xs[a] + xs[b] + xs[c]) / 3), (float)((ys[a] + ys[b] + ys[c]) / 3));
            if (!OnCloth(displacedOuter, displacedHoles, centroid))
                continue;
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }

        var pointArray = points.ToArray();
        return new PieceMesh
        {
            PieceId = piece.Id,
            Points = pointArray,
            Triangles = triangles.ToArray(),
            EdgeChains = chains,
            InternalChains = internalChains,
            BoundaryCount = boundaryCount,
            Polygons = quads ? PairIntoQuads(pointArray, triangles, constrainedEdges) : null,
            Key = Fingerprint(pointArray, triangles.Count),
        };
    }

    /// <summary>
    /// Merges pairs of triangles into quads, best-shaped pairs first. Grid cells in the interior always pair up;
    /// along curved or slanted outlines some triangles are left over.
    /// </summary>
    private static int[][] PairIntoQuads(Vector2[] points, List<int> triangles, HashSet<long>? blockedEdges = null)
    {
        int count = triangles.Count / 3;
        var owner = new Dictionary<long, int>();
        var candidates = new List<(float Score, int A, int B, int[] Quad)>();
        for (int t = 0; t < count; t++)
        {
            for (int k = 0; k < 3; k++)
            {
                int a = triangles[3 * t + k], b = triangles[3 * t + (k + 1) % 3], c = triangles[3 * t + (k + 2) % 3];
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (blockedEdges != null && blockedEdges.Contains(key))
                    continue;
                if (!owner.TryGetValue(key, out int other))
                {
                    owner[key] = t * 3 + k;
                    continue;
                }
                // The neighbour holds this edge as (b, a); its third corner completes the quad a, d, b, c.
                int otherTri = other / 3, otherK = other % 3;
                int d = triangles[3 * otherTri + (otherK + 2) % 3];
                var quad = new[] { a, d, b, c };
                float worst = 0;
                bool convex = true;
                for (int i = 0; i < 4 && convex; i++)
                {
                    var p0 = points[quad[(i + 3) % 4]];
                    var p1 = points[quad[i]];
                    var p2 = points[quad[(i + 1) % 4]];
                    var u = p0 - p1;
                    var v = p2 - p1;
                    float cross = v.X * u.Y - v.Y * u.X;
                    convex = cross > 0;
                    float angle = MathF.Atan2(cross, Vector2.Dot(u, v)) * 180f / MathF.PI;
                    worst = MathF.Max(worst, MathF.Abs(angle - 90f));
                }
                if (convex && worst < 50f)
                    candidates.Add((worst, otherTri, t, quad));
            }
        }

        candidates.Sort((x, y) => x.Score.CompareTo(y.Score));
        var used = new bool[count];
        var polygons = new List<int[]>(count);
        foreach (var (_, a, b, quad) in candidates)
        {
            if (used[a] || used[b])
                continue;
            used[a] = used[b] = true;
            polygons.Add(quad);
        }
        for (int t = 0; t < count; t++)
        {
            if (!used[t])
                polygons.Add(new[] { triangles[3 * t], triangles[3 * t + 1], triangles[3 * t + 2] });
        }
        return polygons.ToArray();
    }

    private static string Fingerprint(Vector2[] points, int indexCount)
    {
        ulong hash = 14695981039346656037UL;
        void Mix(int value)
        {
            hash ^= (uint)value;
            hash *= 1099511628211UL;
        }
        foreach (var p in points)
        {
            Mix((int)MathF.Round(p.X * 100));
            Mix((int)MathF.Round(p.Y * 100));
        }
        Mix(indexCount);
        return $"{points.Length}-{hash:x}";
    }

    /// <summary>Positions of a flat piece mesh placed in 3D (metres) according to the piece's placement.</summary>
    public static Vector3[] Arrange(PatternPiece piece, PieceMesh mesh)
    {
        var (min, max) = Outline.Bounds(piece);
        var centre = (min + max) / 2;
        float width = MathF.Max((max.X - min.X) * 0.01f, 1e-4f);
        var placement = piece.Placement;
        float arc = placement.Curvature * MathF.PI / 180f;
        var rotation = Editing.Workspace.EulerMatrix(placement.Rotation);
        var result = new Vector3[mesh.Points.Length];
        for (int i = 0; i < result.Length; i++)
        {
            float x = (mesh.Points[i].X - centre.X) * 0.01f;
            float y = (mesh.Points[i].Y - centre.Y) * 0.01f;
            Vector3 local;
            if (MathF.Abs(arc) > 1e-3f)
            {
                float radius = width / arc;
                float angle = x / radius;
                local = new Vector3(radius * MathF.Sin(angle), y, -radius * (1 - MathF.Cos(angle)));
            }
            else
            {
                local = new Vector3(x, y, 0);
            }
            result[i] = Vector3.Transform(local, rotation) + placement.Position;
        }
        return result;
    }

    /// <summary>
    /// Where a local pattern point of a piece is when the piece is arranged (as <see cref="Arrange"/> does), and the
    /// rotation of the piece's surface there: on a wrapped piece each point faces a little further round the wrap.
    /// </summary>
    public static (Vector3 Position, Matrix4x4 Rotation) ArrangedFrame(PatternPiece piece, Vector2 local)
    {
        var (min, max) = Outline.Bounds(piece);
        var centre = (min + max) / 2;
        float width = MathF.Max((max.X - min.X) * 0.01f, 1e-4f);
        var placement = piece.Placement;
        float arc = placement.Curvature * MathF.PI / 180f;
        var rotation = Editing.Workspace.EulerMatrix(placement.Rotation);
        float x = (local.X - centre.X) * 0.01f;
        float y = (local.Y - centre.Y) * 0.01f;
        if (MathF.Abs(arc) <= 1e-3f)
            return (Vector3.Transform(new Vector3(x, y, 0), rotation) + placement.Position, rotation);
        float radius = width / arc;
        float angle = x / radius;
        var position = new Vector3(radius * MathF.Sin(angle), y, -radius * (1 - MathF.Cos(angle)));
        return (Vector3.Transform(position, rotation) + placement.Position, Matrix4x4.CreateRotationY(angle) * rotation);
    }

    /// <summary>Current 3D positions of a piece: its stored drape if still valid, otherwise the flat arrangement.</summary>
    public static Vector3[] CurrentPositions(PatternPiece piece, PieceMesh mesh)
    {
        if (piece.Drape != null && piece.DrapeKey == mesh.Key && piece.Drape.Length == mesh.Points.Length * 3)
        {
            var result = new Vector3[mesh.Points.Length];
            for (int i = 0; i < result.Length; i++)
                result[i] = new Vector3(piece.Drape[3 * i], piece.Drape[3 * i + 1], piece.Drape[3 * i + 2]);
            return result;
        }
        return Arrange(piece, mesh);
    }

    /// <summary>
    /// Extrudes a triangle surface by <paramref name="thickness"/> metres (half to each side) and closes it with walls
    /// along every boundary edge, so the garment renders as a solid shell rather than an infinitely thin sheet. A
    /// thickness of 0 gives a flat two-sided sheet: both surfaces, a hair apart so they do not flicker, and no walls.
    /// </summary>
    public static SurfaceShell BuildShell(Vector3[] positions, Vector3[] normals, Vector2[] uvs, int[] triangles, float thickness)
        => BuildShell(positions, normals, uvs, triangles, thickness, null);

    /// <summary>Topology of a cloth shell: the parts that only change when the piece's shape or UVs change.</summary>
    public sealed class ShellTopology
    {
        public required int Count { get; init; }
        public required int[] WallA { get; init; }
        public required int[] WallB { get; init; }
        public required int[] WallC { get; init; }
        public required int[] Triangles { get; init; }
        public required Vector2[] Uvs { get; init; }
        public int VertexCount => Uvs.Length;
    }

    /// <summary>Builds the static part of a cloth shell, so a moving drape only has to rewrite positions and normals.</summary>
    public static ShellTopology BuildShellTopology(Vector2[] uvs, int[] triangles, float thickness, HashSet<long>? skipBoundaryEdges = null)
    {
        int count = uvs.Length;
        bool flat = thickness <= 0;
        var edges = new Dictionary<long, (int Count, int Opposite)>(triangles.Length);
        for (int t = 0; t < triangles.Length; t += 3)
        {
            int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
            Add(a, b, c);
            Add(b, c, a);
            Add(c, a, b);
        }
        void Add(int a, int b, int c)
        {
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            edges[key] = edges.TryGetValue(key, out var edge) ? (edge.Count + 1, edge.Opposite) : (1, c);
        }

        var wallA = new List<int>();
        var wallB = new List<int>();
        var wallC = new List<int>();
        if (!flat)
        {
            foreach (var (edge, value) in edges)
            {
                if (value.Count != 1 || (skipBoundaryEdges != null && skipBoundaryEdges.Contains(edge)))
                    continue;
                wallA.Add((int)(edge >> 32));
                wallB.Add((int)(edge & 0xFFFFFFFF));
                wallC.Add(value.Opposite);
            }
        }

        int wallStart = count * 2;
        var shellUvs = new Vector2[wallStart + wallA.Count * 4];
        var shellTriangles = new int[triangles.Length * 2 + wallA.Count * 6];
        for (int i = 0; i < count; i++)
        {
            shellUvs[i] = uvs[i];
            shellUvs[count + i] = uvs[i];
        }
        int at = 0;
        for (int t = 0; t < triangles.Length; t += 3)
        {
            int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
            shellTriangles[at++] = a;
            shellTriangles[at++] = b;
            shellTriangles[at++] = c;
            shellTriangles[at++] = count + a;
            shellTriangles[at++] = count + c;
            shellTriangles[at++] = count + b;
        }
        for (int w = 0; w < wallA.Count; w++)
        {
            int a = wallA[w], b = wallB[w];
            int v = wallStart + w * 4;
            shellUvs[v] = shellUvs[v + 2] = uvs[a];
            shellUvs[v + 1] = shellUvs[v + 3] = uvs[b];
            shellTriangles[at++] = v;
            shellTriangles[at++] = v + 2;
            shellTriangles[at++] = v + 3;
            shellTriangles[at++] = v;
            shellTriangles[at++] = v + 3;
            shellTriangles[at++] = v + 1;
        }
        return new ShellTopology
        {
            Count = count,
            WallA = wallA.ToArray(),
            WallB = wallB.ToArray(),
            WallC = wallC.ToArray(),
            Triangles = shellTriangles,
            Uvs = shellUvs,
        };
    }

    /// <summary>Writes a drape into an existing shell, reusing the topology's precomputed indices and UVs.</summary>
    public static void FillShell(ShellTopology topology, Vector3[] positions, Vector3[] normals, Vector3[] shellPositions, Vector3[] shellNormals, float thickness)
    {
        int count = topology.Count;
        float half = MathF.Max(thickness, 0.0001f) * 0.5f;
        int wallStart = count * 2;
        for (int i = 0; i < count; i++)
        {
            shellPositions[i] = positions[i] + normals[i] * half;
            shellNormals[i] = normals[i];
            shellPositions[count + i] = positions[i] - normals[i] * half;
            shellNormals[count + i] = -normals[i];
        }
        var wallA = topology.WallA;
        var wallB = topology.WallB;
        var wallC = topology.WallC;
        for (int w = 0; w < wallA.Length; w++)
        {
            int a = wallA[w], b = wallB[w], c = wallC[w];
            var tangent = positions[b] - positions[a];
            if (tangent.LengthSquared() < 1e-12f)
                continue;
            tangent = Vector3.Normalize(tangent);
            var face = Vector3.Cross(tangent, positions[c] - positions[a]);
            var side = face.LengthSquared() > 1e-12f ? Vector3.Normalize(Vector3.Cross(tangent, Vector3.Normalize(face))) : Vector3.UnitY;
            if (Vector3.Dot(side, (positions[a] + positions[b]) * 0.5f - positions[c]) < 0)
                side = -side;
            int v = wallStart + w * 4;
            shellPositions[v] = positions[a] + normals[a] * half;
            shellPositions[v + 1] = positions[b] + normals[b] * half;
            shellPositions[v + 2] = positions[a] - normals[a] * half;
            shellPositions[v + 3] = positions[b] - normals[b] * half;
            shellNormals[v] = shellNormals[v + 1] = shellNormals[v + 2] = shellNormals[v + 3] = side;
        }
    }

    /// <param name="skipBoundaryEdges">Optional vertex-pair keys whose boundary walls should be omitted, such as sewn seams.</param>
    public static SurfaceShell BuildShell(Vector3[] positions, Vector3[] normals, Vector2[] uvs, int[] triangles, float thickness,
        HashSet<long>? skipBoundaryEdges)
    {
        var topology = BuildShellTopology(uvs, triangles, thickness, skipBoundaryEdges);
        var shellPositions = new Vector3[topology.VertexCount];
        var shellNormals = new Vector3[topology.VertexCount];
        FillShell(topology, positions, normals, shellPositions, shellNormals, thickness);
        return new SurfaceShell
        {
            Positions = shellPositions,
            Normals = shellNormals,
            Uvs = topology.Uvs,
            Triangles = topology.Triangles,
        };
    }

    public static Vector3[] ComputeNormals(Vector3[] positions, int[] triangles)
    {
        var normals = new Vector3[positions.Length];
        ComputeNormals(positions, triangles, normals);
        return normals;
    }

    public static void ComputeNormals(Vector3[] positions, int[] triangles, Vector3[] normals)
    {
        Array.Clear(normals);
        for (int t = 0; t < triangles.Length; t += 3)
        {
            int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
            var n = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            normals[a] += n;
            normals[b] += n;
            normals[c] += n;
        }
        for (int i = 0; i < normals.Length; i++)
        {
            float len = normals[i].Length();
            normals[i] = len > 1e-12f ? normals[i] / len : Vector3.UnitZ;
        }
    }
}
