using System.Numerics;
using Seamstress.Core.Editing;
using Seamstress.Core.Geometry;
using Seamstress.Core.IO;
using Seamstress.Core.Model;

namespace Seamstress.Tests;

public class InternalLineTests
{
    private static PatternPiece Rectangle(float width = 40, float height = 40)
    {
        var piece = new PatternPiece { Name = "Piece" };
        piece.Points.Add(new PatternPoint(0, 0));
        piece.Points.Add(new PatternPoint(width, 0));
        piece.Points.Add(new PatternPoint(width, height));
        piece.Points.Add(new PatternPoint(0, height));
        return piece;
    }

    private static HashSet<(int, int)> MeshEdges(PieceMesh mesh)
    {
        var edges = new HashSet<(int, int)>();
        for (int t = 0; t < mesh.Triangles.Length; t += 3)
        {
            int a = mesh.Triangles[t], b = mesh.Triangles[t + 1], c = mesh.Triangles[t + 2];
            edges.Add((Math.Min(a, b), Math.Max(a, b)));
            edges.Add((Math.Min(b, c), Math.Max(b, c)));
            edges.Add((Math.Min(c, a), Math.Max(c, a)));
        }
        return edges;
    }

    [Fact]
    public void AnInternalLineBecomesAMeshEdgeChain()
    {
        var piece = Rectangle();
        piece.InternalLines.Add(new InternalLine
        {
            Points =
            {
                new PatternPoint(10, 10),
                new PatternPoint(30, 30),
            },
        });
        var garment = new Garment { ParticleDistance = 2 };
        garment.Pieces.Add(piece);
        var mesh = Mesher.Build(garment).Pieces[0];

        var chain = Assert.Single(mesh.InternalChains).Value;
        Assert.True(chain.Length > 2);
        var edges = MeshEdges(mesh);
        for (int i = 1; i < chain.Length; i++)
            Assert.Contains((Math.Min(chain[i - 1], chain[i]), Math.Max(chain[i - 1], chain[i])), edges);
        double area = 0;
        for (int t = 0; t < mesh.Triangles.Length; t += 3)
        {
            var a = mesh.Points[mesh.Triangles[t]];
            var b = mesh.Points[mesh.Triangles[t + 1]];
            var c = mesh.Points[mesh.Triangles[t + 2]];
            area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) * 0.5;
        }
        Assert.InRange(area, 1590, 1610);
    }

    [Fact]
    public void AVShapedInternalLineKeepsItsCorner()
    {
        var piece = Rectangle();
        piece.InternalLines.Add(new InternalLine
        {
            Points =
            {
                new PatternPoint(15, 5),
                new PatternPoint(20, 18),
                new PatternPoint(25, 5),
            },
        });
        var garment = new Garment { ParticleDistance = 1.5f };
        garment.Pieces.Add(piece);
        var mesh = Mesher.Build(garment).Pieces[0];
        var chain = Assert.Single(mesh.InternalChains).Value;
        var edges = MeshEdges(mesh);
        for (int i = 1; i < chain.Length; i++)
            Assert.Contains((Math.Min(chain[i - 1], chain[i]), Math.Max(chain[i - 1], chain[i])), edges);
        Assert.Contains(chain, i => Vector2.Distance(mesh.Points[i], new Vector2(20, 18)) < 1e-4f);
    }

    [Fact]
    public void ALineNearTheEdgeMeshesCleanly()
    {
        var piece = Rectangle();
        piece.InternalLines.Add(new InternalLine
        {
            Points = { new PatternPoint(1.5f, 8), new PatternPoint(1.5f, 32) },
        });
        var garment = new Garment { ParticleDistance = 2 };
        garment.Pieces.Add(piece);
        var mesh = Mesher.Build(garment).Pieces[0];
        var chain = Assert.Single(mesh.InternalChains).Value;
        var edges = MeshEdges(mesh);
        for (int i = 1; i < chain.Length; i++)
            Assert.Contains((Math.Min(chain[i - 1], chain[i]), Math.Max(chain[i - 1], chain[i])), edges);
    }

    [Fact]
    public void ACurvedInternalLineMeshesCleanly()
    {
        var piece = Rectangle();
        piece.InternalLines.Add(new InternalLine
        {
            Points =
            {
                new PatternPoint(10, 10) { Curve = new Vector2(24, 20) },
                new PatternPoint(10, 30),
            },
        });
        var garment = new Garment { ParticleDistance = 1.5f };
        garment.Pieces.Add(piece);
        var mesh = Mesher.Build(garment).Pieces[0];
        var chain = Assert.Single(mesh.InternalChains).Value;
        var edges = MeshEdges(mesh);
        for (int i = 1; i < chain.Length; i++)
            Assert.Contains((Math.Min(chain[i - 1], chain[i]), Math.Max(chain[i - 1], chain[i])), edges);
        Assert.True(mesh.Points[chain[chain.Length / 2]].X > 14, "the curved line bows into the piece");
    }

    [Fact]
    public void SewingTwoInternalLinesMakesStitches()
    {
        var ws = new Workspace();
        var piece = ws.AddPiece(new[] { new Vector2(0, 0), new Vector2(50, 0), new Vector2(50, 40), new Vector2(0, 40) }, "Piece")!;
        var a = ws.AddInternalLine(piece.Id, new[]
        {
            new PatternPoint(10, 10),
            new PatternPoint(10, 30),
        }, out var problemA)!;
        var b = ws.AddInternalLine(piece.Id, new[]
        {
            new PatternPoint(20, 10),
            new PatternPoint(20, 30),
        }, out var problemB)!;
        Assert.Null(problemA);
        Assert.Null(problemB);
        var seam = ws.AddSeam(EdgeRef.InternalLine(piece.Id, a.Id), EdgeRef.InternalLine(piece.Id, b.Id));
        Assert.NotNull(seam);
        ws.ReverseSeam(seam.Id);
        var garment = ws.Document.Garments[0];
        var mesh = ws.MeshFor(garment);
        Assert.NotEmpty(mesh.Stitches);
    }

    [Fact]
    public void SewingAnInternalLineToAnEdgeMakesStitches()
    {
        var ws = new Workspace();
        var piece = ws.AddPiece(new[] { new Vector2(0, 0), new Vector2(50, 0), new Vector2(50, 40), new Vector2(0, 40) }, "Piece")!;
        var line = ws.AddInternalLine(piece.Id, new[]
        {
            new PatternPoint(10, 10),
            new PatternPoint(10, 30),
        }, out _)!;
        var seam = ws.AddSeam(EdgeRef.InternalLine(piece.Id, line.Id), new EdgeRef(piece.Id, 0));
        Assert.NotNull(seam);
        Assert.NotEmpty(ws.MeshFor(ws.Document.Garments[0]).Stitches);
    }
}

public class InternalLineIOTests
{
    [Fact]
    public void LinesAndLineSeamsSurviveSaveAndLoad()
    {
        var ws = new Workspace();
        var piece = ws.AddPiece(new[] { new Vector2(0, 0), new Vector2(40, 0), new Vector2(40, 40), new Vector2(0, 40) }, "Piece")!;
        var line = ws.AddInternalLine(piece.Id, new[]
        {
            new PatternPoint(10, 10),
            new PatternPoint(20, 20),
            new PatternPoint(30, 10),
        }, out _)!;
        var seam = ws.AddSeam(EdgeRef.InternalLine(piece.Id, line.Id), new EdgeRef(piece.Id, 0))!;
        string path = Path.Combine(Path.GetTempPath(), $"seamstress-line-{Guid.NewGuid():N}.garment.json");
        try
        {
            ws.Save(path);
            var loaded = GarmentFile.Load(path);
            var loadedPiece = loaded.Garments[0].Pieces[0];
            var loadedLine = Assert.Single(loadedPiece.InternalLines);
            Assert.Equal(line.Id, loadedLine.Id);
            Assert.Equal(3, loadedLine.Points.Count);
            var loadedSeam = Assert.Single(loaded.Garments[0].Seams);
            Assert.Equal(line.Id, loadedSeam.A.LineId);
            Assert.True(loadedSeam.B.Matches(piece.Id, 0));
            Assert.NotEmpty(Mesher.Build(loaded.Garments[0]).Stitches);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DeletingALineDeletesItsSeams()
    {
        var ws = new Workspace();
        var piece = ws.AddPiece(new[] { new Vector2(0, 0), new Vector2(40, 0), new Vector2(40, 40), new Vector2(0, 40) }, "Piece")!;
        var a = ws.AddInternalLine(piece.Id, new[] { new PatternPoint(10, 10), new PatternPoint(10, 30) }, out _)!;
        var b = ws.AddInternalLine(piece.Id, new[] { new PatternPoint(20, 10), new PatternPoint(20, 30) }, out _)!;
        ws.AddSeam(EdgeRef.InternalLine(piece.Id, a.Id), EdgeRef.InternalLine(piece.Id, b.Id));
        ws.DeleteInternalLine(piece.Id, a.Id);
        Assert.Null(ws.Document.Garments[0].Pieces[0].FindInternalLine(a.Id));
        Assert.Empty(ws.Document.Garments[0].Seams);
        Assert.True(ws.History.Undo());
        Assert.NotNull(ws.Document.Garments[0].Pieces[0].FindInternalLine(a.Id));
    }

    [Fact]
    public void CuttingAPieceDropsItsInternalLinesAndSeams()
    {
        var ws = new Workspace();
        var piece = ws.AddPiece(new[] { new Vector2(0, 0), new Vector2(60, 0), new Vector2(60, 40), new Vector2(0, 40) }, "Piece")!;
        var line = ws.AddInternalLine(piece.Id, new[] { new PatternPoint(10, 10), new PatternPoint(50, 10) }, out _)!;
        ws.AddSeam(EdgeRef.InternalLine(piece.Id, line.Id), new EdgeRef(piece.Id, 0));
        var outcome = ws.CutPieces(new Vector2(30, -10), new Vector2(30, 50));
        Assert.Null(outcome.Problem);
        Assert.All(ws.Document.Garments[0].Pieces, p => Assert.Empty(p.InternalLines));
        Assert.Empty(ws.Document.Garments[0].Seams);
    }

    [Fact]
    public void EditorDrawsAndSewsAnInternalLine()
    {
        var ws = new Workspace();
        var piece = ws.AddPiece(new[] { new Vector2(0, 0), new Vector2(50, 0), new Vector2(50, 40), new Vector2(0, 40) }, "Piece")!;
        var editor = new PatternEditor(ws) { Tool = PatternTool.InternalLine };
        editor.PointerDown(new Vector2(12, 12), 0.5f, false);
        editor.PointerDown(new Vector2(12, 28), 0.5f, false);
        editor.Confirm();
        var line = Assert.Single(ws.Document.Garments[0].Pieces[0].InternalLines);

        editor.Tool = PatternTool.Sew;
        editor.PointerDown(new Vector2(12, 12), 0.5f, false);
        editor.PointerDown(new Vector2(25, 0), 0.5f, false);
        Assert.Single(ws.Document.Garments[0].Seams);
    }
}

public class InternalLineSimulationTests
{
    [Fact]
    public void SewingAnInternalLineClosesItsStitches()
    {
        var ws = new Workspace();
        var piece = ws.AddPiece(new[] { new Vector2(0, 0), new Vector2(50, 0), new Vector2(50, 40), new Vector2(0, 40) }, "Piece")!;
        var a = ws.AddInternalLine(piece.Id, new[] { new PatternPoint(10, 8), new PatternPoint(10, 32) }, out _)!;
        var b = ws.AddInternalLine(piece.Id, new[] { new PatternPoint(20, 8), new PatternPoint(20, 32) }, out _)!;
        var seam = ws.AddSeam(EdgeRef.InternalLine(piece.Id, a.Id), EdgeRef.InternalLine(piece.Id, b.Id));
        Assert.NotNull(seam);
        ws.ReverseSeam(seam.Id);
        var garment = ws.Document.Garments[0];
        var mesh = ws.MeshFor(garment);
        Assert.NotEmpty(mesh.Stitches);
        var solver = Seamstress.Core.Simulation.ClothSolver.Create(
            new[] { mesh }, Array.Empty<GarmentMesh>(), null, ws.Document.Simulation);
        for (int i = 0; i < 120; i++)
            solver.Step();
        Assert.True(solver.SeamGap < 0.005f, $"internal seam should close (gap {solver.SeamGap * 100:0.00} cm)");
        Assert.All(solver.Positions, p => Assert.False(float.IsNaN(p.X + p.Y + p.Z)));
    }
}
