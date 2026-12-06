using System.Numerics;
using Seamstress.Core;
using Seamstress.Core.Editing;
using Seamstress.Core.Geometry;
using Seamstress.Core.IO;
using Seamstress.Core.Model;
using Seamstress.Core.Simulation;

namespace Seamstress.Tests;

/// <summary>Linked mirrored pieces: creation, live sync, topology edits, persistence and undo.</summary>
public class SymmetryTests
{
    private static (Workspace Workspace, PatternPiece Piece) Rect(float x = 10, float y = 0, float width = 20, float height = 30)
    {
        var ws = new Workspace();
        var piece = ws.AddPiece(new[]
        {
            new Vector2(x, y), new Vector2(x + width, y), new Vector2(x + width, y + height), new Vector2(x, y + height),
        }, "Rectangle")!;
        return (ws, ws.Document.FindPiece(piece.Id)!);
    }

    private static Vector2 World(PatternPiece piece, int index) => piece.PointAt(index).Position + piece.Origin;

    /// <summary>Every source point, curve and hole has a reflected counterpart on the mirror.</summary>
    private static void AssertMirrored(PatternPiece source, PatternPiece mirror, float axis)
    {
        Assert.NotEqual(source.Id, mirror.Id);
        Assert.Equal(source.PointCount, mirror.PointCount);
        Assert.Equal(source.Holes.Count, mirror.Holes.Count);
        Assert.True(Outline.SignedArea(Outline.Flatten(mirror)) > 0, "the mirror outline is counter-clockwise");
        foreach (var hole in Outline.FlattenHoles(mirror))
            Assert.True(Outline.SignedArea(hole) < 0, "the mirror holes are clockwise");

        var sourceLoops = source.Loops().ToList();
        var mirrorLoops = mirror.Loops().ToList();
        for (int l = 0; l < sourceLoops.Count; l++)
        {
            var (sourceLoop, sourceStart) = sourceLoops[l];
            var (mirrorLoop, mirrorStart) = mirrorLoops[l];
            Assert.Equal(sourceLoop.Count, mirrorLoop.Count);
            int count = sourceLoop.Count;
            for (int i = 0; i < count; i++)
            {
                var from = World(source, sourceStart + i);
                var to = World(mirror, mirrorStart + (count - i) % count);
                Assert.Equal(2 * axis - from.X, to.X, 0.01f);
                Assert.Equal(from.Y, to.Y, 0.01f);
            }
        }

        for (int edge = 0; edge < source.EdgeCount; edge++)
        {
            var (loop, start) = source.LoopOf(edge);
            int count = loop.Count;
            int mirrorEdge = start + (count - 1 - (edge - start) + count) % count;
            var curve = source.PointAt(edge).Curve;
            var mirrored = mirror.PointAt(mirrorEdge).Curve;
            Assert.Equal(curve is not null, mirrored is not null);
            if (curve is { } c)
            {
                var world = c + source.Origin;
                var mirrorWorld = mirrored!.Value + mirror.Origin;
                Assert.Equal(2 * axis - world.X, mirrorWorld.X, 0.01f);
                Assert.Equal(world.Y, mirrorWorld.Y, 0.01f);
            }
        }
    }

    [Fact]
    public void LinkingCreatesAReflectedCopyAndSelectsIt()
    {
        var (ws, source) = Rect();
        var mirror = Assert.Single(ws.LinkSymmetry(new[] { source.Id }, 0));
        var garment = Assert.Single(ws.Document.Garments);

        Assert.Single(garment.SymmetryLinks);
        Assert.Equal(source.Id, garment.SymmetryLinks[0].SourceId);
        Assert.Equal(mirror.Id, garment.SymmetryLinks[0].MirrorId);
        Assert.Equal(0f, garment.SymmetryAxisX!.Value);
        Assert.Equal(2, garment.Pieces.Count);
        Assert.Contains(mirror.Id, ws.SelectedPieces);
        Assert.Equal(source.Name + " mirror", mirror.Name);
        var (min, max) = Outline.Bounds(mirror);
        Assert.Equal(-30f, min.X + mirror.Origin.X, 0.01f);
        Assert.Equal(-10f, max.X + mirror.Origin.X, 0.01f);
        AssertMirrored(source, mirror, 0);
    }

    [Fact]
    public void PointAndCurveEditsMirrorBothWays()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];

        // Edit the source, then mirror it to the copy.
        source.PointAt(1).Position += new Vector2(3, 4);
        source.PointAt(0).Curve = new Vector2(6, 8);
        ws.SyncSymmetry(new[] { source.Id });
        AssertMirrored(source, mirror, 0);

        // Edit the copy, then mirror it back to the original.
        mirror = ws.Document.FindPiece(mirror.Id)!;
        source = ws.Document.FindPiece(source.Id)!;
        mirror.PointAt(2).Position += new Vector2(-5, 2);
        ws.SyncSymmetry(new[] { mirror.Id });
        AssertMirrored(source, mirror, 0);
    }

    [Fact]
    public void DraggingAPointMirrorsItAsOneUndoStep()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        ws.SelectPiece(source.Id);
        var editor = new PatternEditor(ws) { Tool = PatternTool.EditPoints };

        var from = World(source, 1);
        editor.PointerDown(from, 0.9f, false);
        editor.PointerMove(from + new Vector2(4, 3), 0.9f);
        editor.PointerUp(from + new Vector2(4, 3));

        Assert.Equal("Move point", ws.History.UndoName);
        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        AssertMirrored(source, mirror, 0);

        ws.History.Undo();
        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.Equal(new Vector2(30, 0), World(source, 1));
        AssertMirrored(source, mirror, 0);
    }

    [Fact]
    public void MovingAWholePieceKeepsItsMirrorInSync()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        ws.SelectPiece(source.Id);
        var editor = new PatternEditor(ws) { Tool = PatternTool.Select };
        var start = source.Origin + new Vector2(5, 5);

        editor.PointerDown(start, 0.9f, false);
        editor.PointerMove(start + new Vector2(7, 2), 0.9f);
        editor.PointerUp(start + new Vector2(7, 2));

        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.Equal(new Vector2(17, 2), source.Origin);
        AssertMirrored(source, mirror, 0);
    }

    [Fact]
    public void InsertingAPointInsertsTheMirroredPointAndRenumbersSeams()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        // Another piece to sew the mirror to.
        var other = ws.AddPiece(new[]
        {
            new Vector2(60, 0), new Vector2(90, 0), new Vector2(90, 30), new Vector2(60, 30),
        }, "Rectangle")!;
        ws.AddSeam(new EdgeRef(mirror.Id, 2), new EdgeRef(other.Id, 1));

        ws.InsertPoint(source.Id, 0, new Vector2(5, 0));

        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.Equal(5, source.PointCount);
        Assert.Equal(5, mirror.PointCount);
        AssertMirrored(source, mirror, 0);
        var garment = ws.Document.Garments[0];
        // The mirrored insertion split edge 3, so the seam that was on edge 2 is still on edge 2.
        Assert.Contains(garment.Seams, s => s.A.PieceId == mirror.Id && s.A.Edge == 2);
    }

    [Fact]
    public void DeletingAPointRemovesTheMirroredPointAndKeepsSeamsValid()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        var other = ws.AddPiece(new[]
        {
            new Vector2(60, 0), new Vector2(90, 0), new Vector2(90, 30), new Vector2(60, 30),
        }, "Rectangle")!;
        ws.AddSeam(new EdgeRef(mirror.Id, 2), new EdgeRef(other.Id, 1));

        ws.DeletePoint(source.Id, 0);

        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.Equal(3, source.PointCount);
        Assert.Equal(3, mirror.PointCount);
        AssertMirrored(source, mirror, 0);
        var garment = ws.Document.Garments[0];
        Assert.Contains(garment.Seams, s => s.A.PieceId == mirror.Id && s.A.Edge == 1);
    }

    [Fact]
    public void StraighteningAnEdgeMirrorsTheCurveChange()
    {
        var (ws, source) = Rect();
        source.PointAt(0).Curve = new Vector2(10, 6);
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        Assert.NotNull(mirror.PointAt(3).Curve);

        ws.StraightenEdge(source.Id, 0);

        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.Null(source.PointAt(0).Curve);
        Assert.Null(mirror.PointAt(3).Curve);
    }

    [Fact]
    public void MovingTheAxisReflectsTheCopyAndCanBeUndone()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        string garmentId = ws.Document.Garments[0].Id;

        ws.SetSymmetryAxis(garmentId, 10);
        mirror = ws.Document.FindPiece(mirror.Id)!;
        var (min, max) = Outline.Bounds(mirror);
        Assert.Equal(-10f, min.X + mirror.Origin.X, 0.01f);
        Assert.Equal(10f, max.X + mirror.Origin.X, 0.01f);
        AssertMirrored(ws.Document.FindPiece(source.Id)!, mirror, 10);
        Assert.Equal("Move symmetry axis", ws.History.UndoName);

        ws.History.Undo();
        Assert.Equal(0f, ws.Document.Garments[0].SymmetryAxisX!.Value);
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.Equal(-30f, Outline.Bounds(mirror).Min.X + mirror.Origin.X, 0.01f);
    }

    [Fact]
    public void LinkingIsOneUndoStep()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        Assert.Equal(2, ws.Document.Garments[0].Pieces.Count);

        ws.History.Undo();
        Assert.Null(ws.Document.FindPiece(mirror.Id));
        Assert.Single(ws.Document.Garments[0].Pieces);
        Assert.Empty(ws.Document.Garments[0].SymmetryLinks);

        ws.History.Redo();
        Assert.NotNull(ws.Document.FindPiece(mirror.Id));
        Assert.Equal(2, ws.Document.Garments[0].Pieces.Count);
        Assert.Single(ws.Document.Garments[0].SymmetryLinks);
    }

    [Fact]
    public void DraggingTheAxisMovesTheLinkedCopiesAsOneUndoStep()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        ws.SelectPiece(source.Id);
        var editor = new PatternEditor(ws) { Tool = PatternTool.Symmetry };

        editor.PointerDown(new Vector2(0, 15), 0.9f, false);
        editor.PointerMove(new Vector2(5, 15), 0.9f);
        editor.PointerUp(new Vector2(5, 15));

        Assert.Equal(5f, ws.Document.Garments[0].SymmetryAxisX!.Value, 0.001f);
        Assert.Equal("Move symmetry axis", ws.History.UndoName);
        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        AssertMirrored(source, mirror, 5);

        ws.History.Undo();
        Assert.Equal(0f, ws.Document.Garments[0].SymmetryAxisX!.Value, 0.001f);
        AssertMirrored(ws.Document.FindPiece(source.Id)!, ws.Document.FindPiece(mirror.Id)!, 0);
    }

    [Fact]
    public void LinkingAndSymmetryStateSurviveSaveAndLoad()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        ws.SetSymmetryAxis(ws.Document.Garments[0].Id, 12);
        string json = GarmentFile.Serialize(ws.Document);

        var loaded = GarmentFile.Deserialize(json);
        var garment = Assert.Single(loaded.Garments);
        var link = Assert.Single(garment.SymmetryLinks);
        Assert.Equal(12f, garment.SymmetryAxisX!.Value);
        var reloadedSource = loaded.FindPiece(link.SourceId)!;
        var reloadedMirror = loaded.FindPiece(link.MirrorId)!;
        AssertMirrored(reloadedSource, reloadedMirror, 12);

        // The link still works after loading.
        var copy = new Workspace(loaded);
        reloadedSource = copy.Document.FindPiece(link.SourceId)!;
        reloadedMirror = copy.Document.FindPiece(link.MirrorId)!;
        reloadedMirror.PointAt(1).Position += new Vector2(-2, 3);
        copy.SyncSymmetry(new[] { reloadedMirror.Id });
        AssertMirrored(copy.Document.FindPiece(link.SourceId)!, copy.Document.FindPiece(link.MirrorId)!, 12);
    }

    [Fact]
    public void LoadingDropsLinksThatNameMissingPieces()
    {
        var (ws, source) = Rect();
        ws.LinkSymmetry(new[] { source.Id }, 0);
        var garment = ws.Document.Garments[0];
        garment.SymmetryLinks.Add(new SymmetryLink { SourceId = source.Id, MirrorId = "missing" });

        var loaded = GarmentFile.Deserialize(GarmentFile.Serialize(ws.Document));
        Assert.Single(loaded.Garments[0].SymmetryLinks);
        Assert.NotEqual("missing", loaded.Garments[0].SymmetryLinks[0].MirrorId);
    }

    [Fact]
    public void BreakingASymmetryLinkStopsSyncingAndDeletingAPiecePrunesTheLink()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        ws.SelectPiece(source.Id);
        ws.BreakSymmetry(new[] { source.Id });
        Assert.Empty(ws.Document.Garments[0].SymmetryLinks);

        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        source.PointAt(1).Position += new Vector2(3, 0);
        ws.SyncSymmetry(new[] { source.Id });
        Assert.True(MathF.Abs(0 - World(source, 1).X - World(mirror, 3).X) > 0.01f);

        // Linking again and deleting the copy leaves the original unlinked and intact.
        ws.LinkSymmetry(new[] { source.Id }, 0);
        var copy = ws.Document.Garments[0].SymmetryLinks[0].MirrorId;
        ws.SelectPiece(copy);
        ws.DeleteSelection();
        Assert.Equal(2, ws.Document.Garments[0].Pieces.Count);
        Assert.NotNull(ws.Document.FindPiece(source.Id));
        Assert.Empty(ws.Document.Garments[0].SymmetryLinks);
    }

    private static void Dress(Workspace ws, Garment garment, PatternPiece piece, float lift = 0)
    {
        var mesh = ws.MeshFor(garment).Find(piece.Id)!;
        var arranged = Mesher.Arrange(piece, mesh);
        piece.Drape = arranged.SelectMany(p => new[] { p.X, p.Y, p.Z + lift }).ToArray();
        piece.DrapeKey = mesh.Key;
    }

    [Fact]
    public void CreatingWithMirrorNewPiecesLinksACopy()
    {
        var ws = new Workspace();
        var source = ws.AddPiece(new[]
        {
            new Vector2(10, 0), new Vector2(30, 0), new Vector2(30, 30), new Vector2(10, 30),
        }, "Rectangle", mirror: true)!;
        var garment = Assert.Single(ws.Document.Garments);
        Assert.Equal(2, garment.Pieces.Count);
        var link = Assert.Single(garment.SymmetryLinks);
        Assert.Equal(source.Id, link.SourceId);
        Assert.Equal(source.Id, Assert.Single(ws.SelectedPieces));
        Assert.Equal(0f, garment.SymmetryAxisX!.Value);

        var mirror = garment.FindPiece(link.MirrorId)!;
        AssertMirrored(source, mirror, 0);
        var (min, max) = Outline.Bounds(mirror);
        Assert.Equal(-30f, min.X + mirror.Origin.X, 0.01f);
        Assert.Equal(-10f, max.X + mirror.Origin.X, 0.01f);

        ws.History.Undo();
        Assert.Empty(ws.Document.Garments);
    }

    [Fact]
    public void DrawingWithMirrorModePreviewsAndCreatesALinkedPair()
    {
        var ws = new Workspace();
        var editor = new PatternEditor(ws) { Tool = PatternTool.Rectangle, MirrorNewPieces = true };
        editor.PointerDown(new Vector2(10, 0), 1, false);
        editor.PointerMove(new Vector2(40, 20), 1);
        Assert.Contains("\"draftMirror\":", editor.SceneJson(2048));
        editor.PointerUp(new Vector2(40, 20));

        var garment = Assert.Single(ws.Document.Garments);
        Assert.Equal(2, garment.Pieces.Count);
        Assert.Single(garment.SymmetryLinks);
        Assert.Contains(garment.Pieces[0].Id, ws.SelectedPieces);
        AssertMirrored(garment.Pieces[0], garment.Pieces[1], 0);
    }

    [Fact]
    public void LinkingMirrorsTheThreeDPlacement()
    {
        var (ws, source) = Rect();
        source.Placement = new Placement
        {
            Position = new Vector3(0.34f, 1.2f, 0.1f),
            Rotation = new Vector3(10, 90, 45),
            Curvature = 150,
        };
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];

        Assert.Equal(-0.34f, mirror.Placement.Position.X, 1e-4f);
        Assert.Equal(1.2f, mirror.Placement.Position.Y, 1e-4f);
        Assert.Equal(0.1f, mirror.Placement.Position.Z, 1e-4f);
        var flip = Matrix4x4.CreateScale(-1, 1, 1);
        var expected = Workspace.ToEuler(flip * Workspace.EulerMatrix(source.Placement.Rotation) * flip);
        Assert.Equal(expected.X, mirror.Placement.Rotation.X, 0.01f);
        Assert.Equal(expected.Y, mirror.Placement.Rotation.Y, 0.01f);
        Assert.Equal(expected.Z, mirror.Placement.Rotation.Z, 0.01f);
        Assert.Equal(150f, mirror.Placement.Curvature);
    }

    [Fact]
    public void LinkingADrapedPieceMirrorsItsDrape()
    {
        var (ws, source) = Rect(0, 0, 40, 40);
        var garment = ws.Document.Garments[0];
        var sourceMesh = ws.MeshFor(garment).Find(source.Id)!;
        var arranged = Mesher.Arrange(source, sourceMesh);
        float baseZ = arranged[0].Z;
        source.Drape = arranged.SelectMany(p => new[] { p.X, p.Y, p.Z + 0.1f * p.X }).ToArray();
        source.DrapeKey = sourceMesh.Key;

        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        garment = ws.Document.Garments[0];
        var mirrorMesh = ws.MeshFor(garment).Find(mirror.Id)!;
        Assert.NotNull(mirror.Drape);
        Assert.Equal(mirrorMesh.Key, mirror.DrapeKey);
        Assert.Equal(mirrorMesh.VertexCount * 3, mirror.Drape!.Length);
        for (int i = 0; i < mirror.Drape.Length; i += 3)
            Assert.Equal(-0.1f * mirror.Drape[i], mirror.Drape[i + 2] - baseZ, 1e-2f);
    }

    [Fact]
    public void ThreeDMoveCarriesALinkedDrape()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        var garment = ws.Document.Garments[0];
        Dress(ws, garment, source, 0.02f);
        Dress(ws, garment, mirror, 0.02f);
        var before = mirror.Drape!.ToArray();
        ws.SelectPiece(source.Id);

        Assert.True(ws.BeginPlacementEdit());
        ws.ApplyPlacementEdit(new Vector3(0.1f, 0, 0), Quaternion.Identity);
        ws.EndPlacementEdit();

        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.Equal(-0.1f, mirror.Placement.Position.X, 1e-4f);
        Assert.NotNull(mirror.Drape);
        for (int i = 0; i < before.Length; i += 3)
        {
            Assert.Equal(before[i] - 0.1f, mirror.Drape![i], 1e-3f);
            Assert.Equal(before[i + 1], mirror.Drape[i + 1], 1e-3f);
            Assert.Equal(before[i + 2], mirror.Drape[i + 2], 1e-3f);
        }
        Assert.Equal("Move piece in 3D", ws.History.UndoName);
    }

    [Fact]
    public void PlacementEditsClearBothLinkedDrapes()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        var garment = ws.Document.Garments[0];
        Dress(ws, garment, source);
        Dress(ws, garment, mirror);
        ws.SelectPiece(source.Id);

        ws.SetPieceValue("posX", 0.5f);

        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.Null(source.Drape);
        Assert.Null(mirror.Drape);
        Assert.Equal(-0.5f, mirror.Placement.Position.X, 1e-4f);
    }

    [Fact]
    public void ShapeEditsClearBothLinkedDrapes()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        var garment = ws.Document.Garments[0];
        Dress(ws, garment, source);
        Dress(ws, garment, mirror);

        source.PointAt(1).Position += new Vector2(3, 1);
        ws.SyncSymmetry(new[] { source.Id });

        Assert.Null(ws.Document.FindPiece(source.Id)!.Drape);
        Assert.Null(ws.Document.FindPiece(mirror.Id)!.Drape);
    }

    [Fact]
    public void ThreeDScaleMirrorsThePatternAndClearsBothDrapes()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        var garment = ws.Document.Garments[0];
        Dress(ws, garment, source);
        Dress(ws, garment, mirror);
        ws.SelectPiece(source.Id);

        Assert.True(ws.BeginPlacementEdit("Scale piece"));
        ws.ApplyPlacementScale(Vector3.UnitX, 2);
        ws.EndPlacementEdit();

        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.Null(source.Drape);
        Assert.Null(mirror.Drape);
        AssertMirrored(source, mirror, 0);
        Assert.Equal(-source.Placement.Position.X, mirror.Placement.Position.X, 1e-4f);
    }

    [Fact]
    public void TwoDLayoutMovesKeepLinkedDrapes()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        var garment = ws.Document.Garments[0];
        Dress(ws, garment, source);
        Dress(ws, garment, mirror);

        source.Origin += new Vector2(5, 2);
        ws.SyncSymmetryLayout(new[] { source.Id });

        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.NotNull(source.Drape);
        Assert.NotNull(mirror.Drape);
        AssertMirrored(source, mirror, 0);
    }

    [Fact]
    public void ResettingTheArrangementClearsTheLinkedPartner()
    {
        var (ws, source) = Rect();
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];
        var garment = ws.Document.Garments[0];
        Dress(ws, garment, source);
        Dress(ws, garment, mirror);
        ws.SelectPiece(source.Id);

        ws.ResetDrape(false);

        Assert.Null(ws.Document.FindPiece(source.Id)!.Drape);
        Assert.Null(ws.Document.FindPiece(mirror.Id)!.Drape);
    }

    [Fact]
    public void ALinkedPairSimulatesBothPieces()
    {
        ClothSolver.UseGpu = false;
        ClothSolver.GpuWithSelfCollision = false;
        var ws = new Workspace();
        var garment = ws.AddGarment("Symmetry");
        var source = ws.AddPiece(new[]
        {
            new Vector2(0, 0), new Vector2(30, 0), new Vector2(30, 50), new Vector2(0, 50),
        }, "Panel")!;
        source.Placement.Position = new Vector3(0.15f, 1.2f, 0.2f);
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];

        var sim = new SimulationController(ws, () => null);
        Assert.Null(sim.Start(false));
        sim.RunFrames(5);
        sim.Stop();

        var mesh = ws.MeshFor(ws.Document.Garments[0]);
        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        Assert.NotNull(source.Drape);
        Assert.NotNull(mirror.Drape);
        Assert.Equal(mesh.Find(source.Id)!.Key, source.DrapeKey);
        Assert.Equal(mesh.Find(mirror.Id)!.Key, mirror.DrapeKey);
        Assert.Single(ws.Document.Garments[0].SymmetryLinks);
    }

    [Fact]
    public void HolesStayMirrored()
    {
        var (ws, source) = Rect(0, 0, 40, 40);
        source.Holes.Add(new List<PatternPoint>
        {
            new(10, 10), new(10, 25), new(25, 25), new(25, 10),
        });
        var mirror = ws.LinkSymmetry(new[] { source.Id }, 0)[0];

        Assert.Single(mirror.Holes);
        AssertMirrored(source, mirror, 0);
        source = ws.Document.FindPiece(source.Id)!;
        mirror = ws.Document.FindPiece(mirror.Id)!;
        // A hole point (numbered after the outline) still has a counterpart.
        int holePoint = source.Points.Count + 2;
        source.PointAt(holePoint).Position += new Vector2(4, 1);
        ws.SyncSymmetry(new[] { source.Id });
        AssertMirrored(ws.Document.FindPiece(source.Id)!, ws.Document.FindPiece(mirror.Id)!, 0);
    }
}
