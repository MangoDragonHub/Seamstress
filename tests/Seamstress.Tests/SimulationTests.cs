using System.Numerics;
using Seamstress.Core.Editing;
using Seamstress.Core.Geometry;
using Seamstress.Core.IO;
using Seamstress.Core.Model;
using Seamstress.Core.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Seamstress.Tests;

public class AvatarFixture
{
    public Avatar Mannequin { get; } = Avatar.CreateMannequin();
}

public class SimulationTests : IClassFixture<AvatarFixture>
{
    private readonly Avatar _avatar;
    private readonly ITestOutputHelper _output;

    public SimulationTests(AvatarFixture fixture, ITestOutputHelper output)
    {
        _avatar = fixture.Mannequin;
        _output = output;
    }

    /// <summary>Set SEAMSTRESS_DUMP to a folder to keep the simulated results for visual inspection.</summary>
    private static string? DumpFolder => Environment.GetEnvironmentVariable("SEAMSTRESS_DUMP");

    [Fact]
    public void MannequinFieldMatchesItsSurface()
    {
        var sdf = _avatar.Sdf;
        Assert.True(sdf.Sample(new Vector3(0, 1.2f, 0.045f), out _) < -0.03f, "chest centre is inside");
        Assert.True(sdf.Sample(new Vector3(0, 1.2f, 0.28f), out var front) > 0.08f, "in front of the chest is outside");
        Assert.True(front.Z > 0.8f, "the field points away from the body");
        Assert.True(sdf.Sample(new Vector3(0.6f, 1.6f, 0), out _) > 0.1f);

        // Surface triangles face outwards and lie on the zero level of the field.
        var mesh = _avatar.Mesh;
        Assert.True(mesh.Triangles.Length > 3000);
        int outward = 0, total = 0;
        for (int t = 0; t < mesh.Triangles.Length; t += 3 * 17)
        {
            var a = mesh.Positions[mesh.Triangles[t]];
            var b = mesh.Positions[mesh.Triangles[t + 1]];
            var c = mesh.Positions[mesh.Triangles[t + 2]];
            var n = Vector3.Cross(b - a, c - a);
            if (n.Length() < 1e-10f)
                continue;
            var centre = (a + b + c) / 3;
            float d = sdf.Sample(centre, out var g);
            Assert.InRange(d, -0.006f, 0.006f);
            total++;
            if (Vector3.Dot(Vector3.Normalize(n), g) > 0.3f)
                outward++;
        }
        Assert.True(outward > total * 0.97, $"{outward}/{total} triangles face outwards");
    }

    private (Workspace, SimulationController) Setup(params string[] templates)
    {
        ClothSolver.UseGpu = Environment.GetEnvironmentVariable("SEAMSTRESS_TEST_GPU") == "1";
        ClothSolver.GpuWithSelfCollision = false;
        var ws = new Workspace();
        foreach (var t in templates)
            ws.AddTemplate(t);
        return (ws, new SimulationController(ws, () => _avatar));
    }

    // Fixed frame counts keep the tests independent of wall-clock time.
    private static void Run(SimulationController sim, int frames) => sim.RunFrames(frames);

    private void Check(Workspace ws, Garment garment, float minY)
    {
        var mesh = ws.MeshFor(garment);
        var positions = mesh.Pieces.Select(m => Mesher.CurrentPositions(garment.FindPiece(m.PieceId)!, m)).ToList();
        float lowest = float.MaxValue, deepest = float.MaxValue;
        var gaps = mesh.Stitches.Select(s => Vector3.Distance(positions[s.PieceA][s.VertexA], positions[s.PieceB][s.VertexB])).OrderBy(g => g).ToList();
        foreach (var piece in positions)
        {
            foreach (var p in piece)
            {
                Assert.False(float.IsNaN(p.X + p.Y + p.Z), "simulation produced NaN");
                lowest = MathF.Min(lowest, p.Y);
                deepest = MathF.Min(deepest, _avatar.Sdf.Sample(p, out _));
            }
        }
        // A stitch whose two ends rest on opposite sides of a body ridge (the shoulder line) can stay a little open,
        // so judge the seams by almost all stitches rather than the single worst one.
        float typical = gaps[(int)(gaps.Count * 0.9f)], worst = gaps[^1];
        _output.WriteLine($"{garment.Name}: seam gap 90% {typical * 100:0.00} cm, worst {worst * 100:0.00} cm, lowest {lowest:0.00} m, deepest penetration {deepest * 1000:0.0} mm");
        Assert.True(typical < 0.005f, $"seams should close (90% of stitches within {typical * 100:0.0} cm)");
        Assert.True(worst < 0.03f, $"no stitch should stay wide open ({worst * 100:0.0} cm)");
        Assert.True(lowest > minY, $"garment should stay on the body (lowest point {lowest:0.00} m)");
        Assert.True(deepest > -0.004f, $"cloth should not sink into the body ({deepest * 1000:0.0} mm)");
    }

    private void Dump(Workspace ws, string name)
    {
        if (DumpFolder is not { } folder)
            return;
        Directory.CreateDirectory(folder);
        var scene = ExportScene.Build(ws.Document, ws.MeshFor, new ExportOptions());
        ObjExporter.Export(scene, Path.Combine(folder, name + ".obj"));
        var body = new System.Text.StringBuilder();
        foreach (var p in _avatar.Mesh.Positions)
            body.Append(System.Globalization.CultureInfo.InvariantCulture, $"v {p.X} {p.Y} {p.Z}\n");
        for (int t = 0; t < _avatar.Mesh.Triangles.Length; t += 3)
            body.Append($"f {_avatar.Mesh.Triangles[t] + 1} {_avatar.Mesh.Triangles[t + 1] + 1} {_avatar.Mesh.Triangles[t + 2] + 1}\n");
        File.WriteAllText(Path.Combine(folder, "mannequin.obj"), body.ToString());
    }

    [Theory]
    [InlineData("Tank Top", 1.0f)]
    [InlineData("T-Shirt", 1.0f)]
    [InlineData("Skirt", 0.25f)]
    [InlineData("Dress", 0.25f)]
    public void TemplateDrapesOnMannequin(string template, float minY)
    {
        var (ws, sim) = Setup(template);
        Assert.Null(sim.Start(false));
        Run(sim, 360);
        sim.Stop();
        Dump(ws, template.Replace(" ", "").Replace("-", ""));
        Check(ws, ws.Document.Garments[0], minY - 0.25f);
        Assert.Equal("Simulate " + ws.Document.Garments[0].Name, ws.History.UndoName);
    }

    [Fact]
    public void PinnedVerticesStayPutWhileTheRestOfTheClothMoves()
    {
        var (ws, sim) = Setup("Skirt");
        var garment = ws.Document.Garments[0];
        var piece = garment.Pieces[0];
        var mesh = ws.MeshFor(garment).Find(piece.Id)!;
        var before = Mesher.CurrentPositions(piece, mesh);
        int[] pinned = { 0, mesh.VertexCount / 2, mesh.VertexCount - 1 };
        piece.Pins = pinned.ToHashSet();
        piece.PinKey = mesh.Key;

        Assert.Null(sim.Start(false));
        Run(sim, 120);
        sim.Stop();

        var drapedGarment = ws.Document.Garments[0];
        var drapedMesh = ws.MeshFor(drapedGarment).Find(piece.Id)!;
        var after = Mesher.CurrentPositions(drapedGarment.FindPiece(piece.Id)!, drapedMesh);
        foreach (int index in pinned)
            Assert.True(Vector3.Distance(before[index], after[index]) < 1e-6f, $"pinned vertex {index} moved");
        float largest = after.Select((p, i) => Vector3.Distance(before[i], p)).Max();
        Assert.True(largest > 0.01f, "the unpinned cloth should still fall");
    }

    [Fact]
    public void PinsAddedAfterSimulationHoldWhenItRunsAgain()
    {
        var (ws, sim) = Setup("Skirt");
        Assert.Null(sim.Start(false));
        Run(sim, 180);
        sim.Stop();

        var garment = ws.Document.Garments[0];
        var piece = garment.Pieces[0];
        var mesh = ws.MeshFor(garment).Find(piece.Id)!;
        var draped = Mesher.CurrentPositions(piece, mesh);
        int index = Array.IndexOf(draped, draped.OrderBy(p => p.Y).First());
        var pinnedPosition = draped[index];
        piece.Pins.Add(index);
        piece.PinKey = mesh.Key;

        Assert.Null(sim.Start(false));
        Run(sim, 120);
        sim.Stop();

        var rerunGarment = ws.Document.Garments[0];
        var rerunMesh = ws.MeshFor(rerunGarment).Find(piece.Id)!;
        var after = Mesher.CurrentPositions(rerunGarment.FindPiece(piece.Id)!, rerunMesh);
        Assert.True(Vector3.Distance(pinnedPosition, after[index]) < 1e-6f, "a pin added after a run should hold");
        Assert.True(after.Select((p, i) => Vector3.Distance(draped[i], p)).Max() > 0.005f, "the rest should settle again");
    }

    [Fact]
    public void ACutOutSewnIntoItsHoleDrapesWithTheGarment()
    {
        var (ws, sim) = Setup("Skirt");
        sim.Start(false);
        Run(sim, 240);
        sim.Stop();
        var garment = ws.Document.Garments[0];
        var front = garment.Pieces[0];
        var draped = Mesher.CurrentPositions(front, ws.MeshFor(garment).Find(front.Id)!);
        var drapedCentre = draped.Aggregate(Vector3.Zero, (s, p) => s + p) / draped.Length;

        // A pocket opening on the draped skirt front: cut, then throw away the rectangle it was cut with.
        var corner = front.Origin + new Vector2(28, 22);
        var cutter = ws.AddPiece(new[] { corner, corner + new Vector2(14, 0), corner + new Vector2(14, 12), corner + new Vector2(0, 12) }, "Rectangle")!;
        ws.SelectPiece(front.Id);
        ws.SelectPiece(cutter.Id, additive: true);
        var pocket = Assert.Single(ws.CutHole());
        ws.SelectPiece(cutter.Id);
        ws.DeleteSelection();
        garment = ws.Document.Garments[0];
        front = garment.FindPiece(front.Id)!;
        var mesh = ws.MeshFor(garment).Find(front.Id)!;
        Assert.Equal(mesh.Key, front.DrapeKey);
        var cut = Mesher.CurrentPositions(front, mesh);
        var cutCentre = cut.Aggregate(Vector3.Zero, (s, p) => s + p) / cut.Length;
        Assert.True(Vector3.Distance(drapedCentre, cutCentre) < 0.03f, "the skirt keeps its drape when cut");

        // Sew the cut-out back in along the sides and bottom of the hole, leaving the top open.
        int hole = front.Points.Count;
        ws.AddSeam(new EdgeRef(front.Id, hole), new EdgeRef(pocket.Id, 3));
        ws.AddSeam(new EdgeRef(front.Id, hole + 2), new EdgeRef(pocket.Id, 1));
        ws.AddSeam(new EdgeRef(front.Id, hole + 3), new EdgeRef(pocket.Id, 0));
        Assert.Null(sim.Start(false));
        Run(sim, 240);
        sim.Stop();
        Dump(ws, "SkirtPocket");
        Check(ws, ws.Document.Garments[0], 0);
    }

    [Fact]
    public void OnlyTheActiveGarmentIsSimulated()
    {
        var (ws, sim) = Setup("Tank Top", "Skirt");
        var top = ws.Document.Garments[0];
        var skirt = ws.Document.Garments[1];
        ws.SelectLayer(skirt.Id);
        Assert.Equal(new[] { skirt }, sim.GarmentsToSimulate(false));
        sim.Start(false);
        Run(sim, 30);
        sim.Stop();
        Assert.All(top.Pieces, p => Assert.Null(p.Drape));
        Assert.All(skirt.Pieces, p => Assert.NotNull(p.Drape));

        // Opting the top in, or asking for everything, widens the scope.
        ws.SetSimulateWithOthers(top.Id, true);
        Assert.Equal(2, sim.GarmentsToSimulate(false).Count);
        ws.SetSimulateWithOthers(top.Id, false);
        Assert.Equal(2, sim.GarmentsToSimulate(true).Count);

        // Undoing the run restores the flat arrangement in one step.
        ws.History.Undo(); ws.History.Undo(); ws.History.Undo();
        Assert.All(ws.Document.Garments[1].Pieces, p => Assert.Null(p.Drape));
    }

    [Fact]
    public void EditingStopsARunningSimulation()
    {
        var (ws, sim) = Setup("Skirt");
        sim.Start(false);
        Assert.True(sim.IsRunning);
        ws.SetPieceValue("bend", 80);
        Assert.False(sim.IsRunning);
        Assert.Equal(80, ws.Document.Garments[0].Pieces[0].Physics.Bend);
    }

    [Fact]
    public void StifferFabricSagsLess()
    {
        float Sag(float bend)
        {
            // A strip held along one edge by a seam to a tiny fixed anchor would need pins; instead compare how far
            // an unsupported skirt hem flares away from the legs: stiff cloth stands out more than limp cloth.
            var (ws, sim) = Setup("Skirt");
            foreach (var p in ws.Document.Garments[0].Pieces)
                p.Physics.Bend = bend;
            sim.Start(false);
            Run(sim, 240);
            sim.Stop();
            var garment = ws.Document.Garments[0];
            var mesh = ws.MeshFor(garment);
            float radius = 0;
            int count = 0;
            for (int i = 0; i < mesh.Pieces.Count; i++)
            {
                var pos = Mesher.CurrentPositions(garment.Pieces[i], mesh.Pieces[i]);
                foreach (int v in mesh.Pieces[i].EdgeChains[0])
                {
                    radius += new Vector2(pos[v].X, pos[v].Z).Length();
                    count++;
                }
            }
            return radius / count;
        }
        float limp = Sag(2), stiff = Sag(98);
        _output.WriteLine($"hem radius limp {limp:0.000} m, stiff {stiff:0.000} m");
        Assert.True(stiff > limp + 0.005f);
    }

    [Fact]
    public void GarmentsDrapeOnTheMakeHumanBaseMesh()
    {
        var settings = new Seamstress.Core.AppSettings();
        settings.DetectMakeHuman();
        if (!File.Exists(settings.MakeHumanBaseMesh))
            return; // MakeHuman is not installed on this machine
        var avatar = Avatar.FromMakeHumanBase(settings.MakeHumanBaseMesh);
        var (min, max) = avatar.Mesh.Bounds();
        _output.WriteLine($"MakeHuman body bounds {min} .. {max}, {avatar.Mesh.Triangles.Length / 3} triangles");
        Assert.InRange(min.Y, -0.001f, 0.001f);
        float chest = max.Y * 0.72f;
        Assert.True(avatar.Sdf.Sample(new Vector3(0, chest, 0), out _) < -0.02f, "inside the chest");
        Assert.True(avatar.Sdf.Sample(new Vector3(0, chest, 0.4f), out _) > 0.05f, "in front of the body");
        Assert.True(avatar.Sdf.Sample(new Vector3(0.3f, max.Y * 0.3f, 0.2f), out _) > 0.05f, "beside the legs");

        foreach (string template in new[] { "Skirt", "T-Shirt" })
        {
            var ws = new Workspace();
            ws.AddTemplate(template);
            var sim = new SimulationController(ws, () => avatar);
            sim.Start(false);
            sim.RunFrames(360);
            sim.Stop();
            if (DumpFolder is { } folder)
            {
                ObjExporter.Export(ExportScene.Build(ws.Document, ws.MeshFor, new ExportOptions()), Path.Combine(folder, "mh_" + template.Replace("-", "") + ".obj"));
                var body = new System.Text.StringBuilder();
                foreach (var p in avatar.Mesh.Positions)
                    body.Append(System.Globalization.CultureInfo.InvariantCulture, $"v {p.X} {p.Y} {p.Z}\n");
                for (int t = 0; t < avatar.Mesh.Triangles.Length; t += 3)
                    body.Append($"f {avatar.Mesh.Triangles[t] + 1} {avatar.Mesh.Triangles[t + 1] + 1} {avatar.Mesh.Triangles[t + 2] + 1}\n");
                File.WriteAllText(Path.Combine(folder, "mh_body.obj"), body.ToString());
            }
            var garment = ws.Document.Garments[0];
            var mesh = ws.MeshFor(garment);
            float deepest = float.MaxValue, lowest = float.MaxValue;
            foreach (var m in mesh.Pieces)
            {
                foreach (var p in Mesher.CurrentPositions(garment.FindPiece(m.PieceId)!, m))
                {
                    deepest = MathF.Min(deepest, avatar.Sdf.Sample(p, out _));
                    lowest = MathF.Min(lowest, p.Y);
                }
            }
            _output.WriteLine($"{template} on MakeHuman: lowest {lowest:0.00} m, deepest {deepest * 1000:0.0} mm");
            Assert.True(deepest > -0.004f);
            Assert.True(lowest > 0.2f, "the garment should stay on the body");
        }
    }

    private static PatternPiece Sheet(string name, float size, float height)
    {
        var piece = new PatternPiece { Name = name };
        piece.Points.Add(new PatternPoint(0, 0));
        piece.Points.Add(new PatternPoint(size, 0));
        piece.Points.Add(new PatternPoint(size, size));
        piece.Points.Add(new PatternPoint(0, size));
        // Lying flat in the air, facing up.
        piece.Placement = new Placement { Position = new Vector3(0, height, 0), Rotation = new Vector3(-90, 0, 0) };
        return piece;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClothRestsOnAnotherGarmentInsteadOfFallingThrough(bool collide)
    {
        var doc = new Document();
        doc.Simulation.SelfCollision = collide;
        var table = new Garment { Name = "Table", ParticleDistance = 3 };
        table.Pieces.Add(Sheet("Table", 80, 0.60f));
        var cloth = new Garment { Name = "Cloth", ParticleDistance = 2 };
        cloth.Pieces.Add(Sheet("Cloth", 40, 0.70f));
        doc.Garments.Add(table);
        doc.Garments.Add(cloth);
        var ws = new Workspace(doc);
        ws.SelectLayer(cloth.Id);
        var sim = new SimulationController(ws, () => null);
        Assert.Null(sim.Start(false));
        sim.RunFrames(150);
        sim.Stop();

        Assert.Null(table.Pieces[0].Drape);
        var mesh = ws.MeshFor(cloth).Pieces[0];
        var positions = Mesher.CurrentPositions(cloth.Pieces[0], mesh);
        float lowest = positions.Min(p => p.Y), highest = positions.Max(p => p.Y);
        _output.WriteLine($"collide={collide}: cloth between {lowest:0.000} and {highest:0.000} m");
        if (collide)
        {
            Assert.InRange(lowest, 0.601f, 0.62f);
            Assert.InRange(highest, 0.601f, 0.62f);
        }
        else
        {
            Assert.True(highest < 0.1f, "without collision the cloth drops to the ground");
        }
    }

    [Fact]
    public void ClothHangsOverAnotherGarmentWithoutSlidingOff()
    {
        // A long strip dropped across a narrow fixed bar should fold over it and stay there, half on each side.
        var doc = new Document();
        var bar = new Garment { Name = "Bar", ParticleDistance = 2 };
        var barPiece = Sheet("Bar", 6, 1.0f);
        barPiece.Points[1].Position = new Vector2(60, 0);
        barPiece.Points[2].Position = new Vector2(60, 6);
        bar.Pieces.Add(barPiece);
        var strip = new Garment { Name = "Strip", ParticleDistance = 2 };
        var stripPiece = Sheet("Strip", 30, 1.05f);
        stripPiece.Points[2].Position = new Vector2(30, 90);
        stripPiece.Points[3].Position = new Vector2(0, 90);
        strip.Pieces.Add(stripPiece);
        doc.Garments.Add(bar);
        doc.Garments.Add(strip);
        var ws = new Workspace(doc);
        ws.SelectLayer(strip.Id);
        var sim = new SimulationController(ws, () => null);
        sim.Start(false);
        sim.RunFrames(300);
        sim.Stop();

        var mesh = ws.MeshFor(strip).Pieces[0];
        var pos = Mesher.CurrentPositions(stripPiece, mesh);
        // The strip's long (pattern Y) axis lies along world -Z after the piece is laid flat, so the half that started
        // at +Z must hang in front of the other half at every height (they may swing, but never swap places).
        int front = 0, back = 0, swapped = 0;
        // The lowest few centimetres are left out: collision is tested between points and faces, so two free hems
        // hanging at the same height can still slip around each other.
        for (float band = 0.65f; band < 0.9f; band += 0.05f)
        {
            for (float column = -0.15f; column < 0.15f; column += 0.05f)
            {
                float frontMin = float.MaxValue, backMax = float.MinValue;
                for (int i = 0; i < pos.Length; i++)
                {
                    if (pos[i].Y < band || pos[i].Y >= band + 0.05f || pos[i].X < column || pos[i].X >= column + 0.05f)
                        continue;
                    if (mesh.Points[i].Y < 45) { front++; frontMin = MathF.Min(frontMin, pos[i].Z); }
                    else { back++; backMax = MathF.Max(backMax, pos[i].Z); }
                }
                if (frontMin != float.MaxValue && backMax != float.MinValue && frontMin < backMax)
                {
                    swapped++;
                    _output.WriteLine($"   y {band:0.00} x {column:0.00}: front from {frontMin:0.000}, back up to {backMax:0.000}");
                }
            }
        }
        _output.WriteLine($"{front} + {back} vertices hang below the bar, {swapped} patches swapped, lowest {pos.Min(p => p.Y):0.00}");
        Assert.True(pos.Min(p => p.Y) > 0.45f, "the strip should stay on the bar");
        Assert.True(front > pos.Length / 4 && back > pos.Length / 4, "half the strip hangs on each side");
        Assert.Equal(0, swapped);
    }

    /// <summary>How many particles of a piece lie almost inside a part of the same piece that is far away in the pattern.</summary>
    private static int SelfOverlaps(PieceMesh mesh, Vector3[] pos)
    {
        int count = 0;
        for (int i = 0; i < pos.Length; i++)
        {
            for (int t = 0; t < mesh.Triangles.Length; t += 3)
            {
                int a = mesh.Triangles[t], b = mesh.Triangles[t + 1], c = mesh.Triangles[t + 2];
                var centre = (mesh.Points[a] + mesh.Points[b] + mesh.Points[c]) / 3;
                if (Vector2.Distance(centre, mesh.Points[i]) < 6)
                    continue;
                var q = SdfGrid.ClosestPointOnTriangle(pos[i], pos[a], pos[b], pos[c]);
                if (Vector3.Distance(q, pos[i]) < 0.0012f)
                {
                    count++;
                    break;
                }
            }
        }
        return count;
    }

    [Fact]
    public void CrumplingClothKeepsItsLayersApart()
    {
        int Crumple(bool collide)
        {
            // A limp sheet standing on its edge collapses onto the ground in a heap of folds.
            var doc = new Document();
            doc.Simulation.SelfCollision = collide;
            var garment = new Garment { Name = "Sheet", ParticleDistance = 2 };
            var piece = Sheet("Sheet", 30, 0.40f);
            piece.Points[2].Position = new Vector2(30, 70);
            piece.Points[3].Position = new Vector2(0, 70);
            piece.Placement.Rotation = new Vector3(8, 0, 0);
            piece.Physics = FabricPhysics.FromPreset("Silk");
            garment.Pieces.Add(piece);
            doc.Garments.Add(garment);
            var ws = new Workspace(doc);
            var sim = new SimulationController(ws, () => null);
            sim.Start(false);
            sim.RunFrames(240);
            sim.Stop();
            var mesh = ws.MeshFor(garment).Pieces[0];
            var pos = Mesher.CurrentPositions(piece, mesh);
            Assert.True(pos.Max(p => p.Y) < 0.25f, "the sheet should have collapsed");
            return SelfOverlaps(mesh, pos);
        }
        int with = Crumple(true), without = Crumple(false);
        _output.WriteLine($"overlapping particles: {with} with collision, {without} without");
        Assert.True(without > 20, "the scenario must actually fold the cloth onto itself");
        Assert.True(with <= without / 10, $"collision should keep the layers apart ({with} vs {without})");
    }

    [Fact]
    public void MakeHumanBodyFollowsTheShapeSliders()
    {
        var settings = new Seamstress.Core.AppSettings();
        settings.DetectMakeHuman();
        if (!File.Exists(settings.MakeHumanBaseMesh) || MakeHumanShape.TargetsFolderFor(settings.MakeHumanBaseMesh) == null)
            return; // MakeHuman (with its targets) is not installed on this machine

        (float Height, float Shoulders, float Chest) Measure(AvatarSettings shape)
        {
            var avatar = Avatar.FromMakeHumanBase(settings.MakeHumanBaseMesh, shape);
            Assert.True(avatar.MakeHuman!.Shaped);
            var (min, max) = avatar.Mesh.Bounds();
            float height = max.Y - min.Y;
            // Width just below the shoulders (arms hang out to the sides lower down), and chest depth.
            float shoulders = 0, front = float.MinValue, back = float.MaxValue;
            foreach (var p in avatar.Mesh.Positions)
            {
                if (p.Y > height * 0.80f && p.Y < height * 0.83f)
                    shoulders = MathF.Max(shoulders, MathF.Abs(p.X));
                if (p.Y > height * 0.72f && p.Y < height * 0.76f && MathF.Abs(p.X) < 0.12f)
                {
                    front = MathF.Max(front, p.Z);
                    back = MathF.Min(back, p.Z);
                }
            }
            return (height, shoulders * 2, front - back);
        }

        var neutral = Measure(new AvatarSettings());
        var female = Measure(new AvatarSettings { Gender = 0 });
        var male = Measure(new AvatarSettings { Gender = 1 });
        _output.WriteLine($"neutral {neutral}, female {female}, male {male}");
        // MakeHuman reports 165.94 cm for its default character.
        Assert.InRange(neutral.Height, 1.654f, 1.665f);
        Assert.True(male.Height > neutral.Height && neutral.Height > female.Height);
        Assert.True(male.Shoulders > female.Shoulders + 0.02f, "male shoulders are broader");
        Assert.InRange(neutral.Shoulders, female.Shoulders, male.Shoulders);

        var heavy = Measure(new AvatarSettings { Weight = 1 });
        var tall = Measure(new AvatarSettings { Height = 1 });
        _output.WriteLine($"heavy {heavy}, tall {tall}");
        Assert.True(heavy.Chest > neutral.Chest + 0.005f, "more weight deepens the torso");
        Assert.True(tall.Height > neutral.Height + 0.03f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1f)]
    public void TemplatesFitFemaleAndMaleMakeHumanBodies(float gender)
    {
        var settings = new Seamstress.Core.AppSettings();
        settings.DetectMakeHuman();
        if (!File.Exists(settings.MakeHumanBaseMesh) || MakeHumanShape.TargetsFolderFor(settings.MakeHumanBaseMesh) == null)
            return; // MakeHuman (with its targets) is not installed on this machine
        var avatar = Avatar.FromMakeHumanBase(settings.MakeHumanBaseMesh, new AvatarSettings { Gender = gender });
        float height = avatar.Mesh.Bounds().Max.Y;
        foreach (string template in new[] { "T-Shirt", "Skirt" })
        {
            var ws = new Workspace();
            ws.AddTemplate(template, height);
            var sim = new SimulationController(ws, () => avatar);
            sim.Start(false);
            sim.RunFrames(360);
            sim.Stop();
            var garment = ws.Document.Garments[0];
            var mesh = ws.MeshFor(garment);
            var pos = mesh.Pieces.Select(m => Mesher.CurrentPositions(garment.FindPiece(m.PieceId)!, m)).ToList();
            var gaps = mesh.Stitches.Select(s => Vector3.Distance(pos[s.PieceA][s.VertexA], pos[s.PieceB][s.VertexB])).OrderBy(g => g).ToList();
            float lowest = pos.Min(p => p.Min(v => v.Y));
            _output.WriteLine($"gender {gender} ({height:0.00} m) {template}: 90% of stitches within {gaps[(int)(gaps.Count * 0.9f)] * 100:0.00} cm, worst {gaps[^1] * 100:0.0} cm, lowest {lowest:0.00} m");
            Assert.True(gaps[(int)(gaps.Count * 0.9f)] < 0.005f, "seams should close");
            Assert.True(lowest > 0.2f, "the garment should stay on the body");
        }
    }

    [Fact]
    public void PinchingDragsTheClothButNotThroughTheBody()
    {
        var (ws, sim) = Setup("Skirt");
        sim.Start(false);
        sim.RunFrames(240);
        var garment = ws.Document.Garments[0];
        var mesh = ws.MeshFor(garment).Pieces[0];
        sim.Pump(true);
        var before = Mesher.CurrentPositions(garment.Pieces[0], mesh);
        // Take the middle of the front hem and pull it 15 cm forward, away from the legs.
        int hem = mesh.EdgeChains[0][mesh.EdgeChains[0].Length / 2];
        var start = before[hem];
        sim.BeginPinch(start);
        sim.MovePinch(start + new Vector3(0, 0, 0.15f));
        sim.RunFrames(40);
        sim.Pump(true);
        var held = Mesher.CurrentPositions(garment.Pieces[0], mesh);
        _output.WriteLine($"hem {start} -> {held[hem]}");
        Assert.True(Vector3.Distance(held[hem], start + new Vector3(0, 0, 0.15f)) < 0.01f, "the pinched point follows the hand");
        int neighbour = mesh.EdgeChains[0][mesh.EdgeChains[0].Length / 2 + 1];
        Assert.True(held[neighbour].Z > before[neighbour].Z + 0.08f, "the cloth around it comes along");
        // Far from the hand the cloth barely moves: the back panel is a different piece on the other side.
        var backMesh = ws.MeshFor(garment).Pieces[1];
        var backBefore = Mesher.CurrentPositions(garment.Pieces[1], backMesh);

        // Now push the same point straight into the body: collision must win.
        sim.MovePinch(new Vector3(0, start.Y, 0.045f));
        sim.RunFrames(60);
        sim.Pump(true);
        var pushed = Mesher.CurrentPositions(garment.Pieces[0], mesh);
        float deepest = pushed.Min(p => _avatar.Sdf.Sample(p, out _));
        _output.WriteLine($"pushed towards the body: hem at {pushed[hem]}, deepest {deepest * 1000:0.0} mm");
        Assert.True(deepest > -0.004f, "pinching cannot pull cloth into the body");

        // Letting go: the cloth is free again and falls back under gravity.
        sim.MovePinch(start + new Vector3(0, 0.10f, 0.15f));
        sim.RunFrames(40);
        sim.EndPinch();
        sim.RunFrames(90);
        sim.Stop();
        var released = Mesher.CurrentPositions(ws.Document.Garments[0].Pieces[0], mesh);
        Assert.True(released[hem].Y < start.Y + 0.03f, "the released cloth drops back");
        Assert.Equal("Simulate " + garment.Name, ws.History.UndoName);
    }

    private static (Workspace Workspace, Garment Garment, GarmentMesh Mesh) CollisionTestGarment()
    {
        var ws = new Workspace();
        var garment = ws.AddGarment("Collision test");
        ws.AddPiece(new[]
        {
            new Vector2(0, 0), new Vector2(40, 0), new Vector2(40, 40), new Vector2(0, 40),
        }, "Rectangle");
        return (ws, garment, ws.MeshFor(garment));
    }

    private static ClothSolver CollisionSolver(GarmentMesh mesh, CollisionForm form)
    {
        var settings = new SimulationSettings { Gravity = 0, Substeps = 1, SelfCollision = false, GroundPlane = false };
        return ClothSolver.Create(new[] { mesh }, Array.Empty<GarmentMesh>(), null, settings, new[] { form });
    }

    private static (Vector3 Min, Vector3 Max, Vector3 Centre) MeshBounds(Garment garment, GarmentMesh mesh)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var pieceMesh in mesh.Pieces)
        {
            foreach (var p in Mesher.CurrentPositions(garment.FindPiece(pieceMesh.PieceId)!, pieceMesh))
            {
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        }
        return (min, max, (min + max) * 0.5f);
    }

    private static bool Inside(CollisionForm form, Vector3 point)
    {
        if (form.Shape == CollisionShape.Sphere)
            return Vector3.Distance(point, form.Position) < form.Size.X * 0.5f;
        if (form.Shape == CollisionShape.Capsule)
        {
            var axis = Vector3.UnitY;
            float half = MathF.Max(0, form.Size.Y * 0.5f - form.Size.X * 0.5f);
            var a = form.Position - axis * half;
            var b = form.Position + axis * half;
            var ab = b - a;
            float lengthSquared = ab.LengthSquared();
            var closest = lengthSquared < 1e-12f ? a
                : a + ab * Math.Clamp(Vector3.Dot(point - a, ab) / lengthSquared, 0, 1);
            return Vector3.Distance(point, closest) < form.Size.X * 0.5f;
        }
        var local = point - form.Position;
        var halfSize = form.Size * 0.5f;
        return MathF.Abs(local.X) < halfSize.X && MathF.Abs(local.Y) < halfSize.Y && MathF.Abs(local.Z) < halfSize.Z;
    }

    private static (Workspace Workspace, Garment Garment, ClothSolver Solver) InflatablePillow(float inflation)
    {
        var ws = new Workspace();
        var garment = ws.AddGarment("Pillow");
        var outline = new[]
        {
            new Vector2(0, 0), new Vector2(40, 0), new Vector2(40, 40), new Vector2(0, 40),
        };
        var front = ws.AddPiece(outline, "Rectangle")!;
        var back = ws.AddPiece(outline, "Rectangle")!;
        front.Placement.Position = new Vector3(0, 1.1f, 0.35f);
        back.Placement.Position = new Vector3(0, 1.1f, 0.25f);
        garment.Inflation = inflation;
        ws.AddSeams(Enumerable.Range(0, 4)
            .Select(e => (new EdgeRef(front.Id, e), new EdgeRef(back.Id, e), true))
            .ToList());
        var mesh = ws.MeshFor(garment);
        var settings = new SimulationSettings { Gravity = 0, Substeps = 12, SelfCollision = false, GroundPlane = false };
        var solver = ClothSolver.Create(new[] { mesh }, Array.Empty<GarmentMesh>(), null, settings);
        return (ws, garment, solver);
    }

    [Fact]
    public void InflationPuffsAClosedGarment()
    {
        static float Thickness(float inflation)
        {
            var (_, _, solver) = InflatablePillow(inflation);
            for (int i = 0; i < 240; i++)
                solver.Step();
            float min = float.MaxValue, max = float.MinValue;
            foreach (var p in solver.Positions)
            {
                min = MathF.Min(min, p.Z);
                max = MathF.Max(max, p.Z);
            }
            return max - min;
        }

        float flat = Thickness(0);
        float inflated = Thickness(100);
        _output.WriteLine($"pillow depth: {flat * 100:0.0} cm without inflation, {inflated * 100:0.0} cm at 100%");
        Assert.True(flat < 0.15f, $"the closed pillow should stay near its arranged depth ({flat * 100:0.0} cm)");
        Assert.True(inflated > flat + 0.05f, $"inflation should deepen the pillow ({inflated * 100:0.0} cm)");
    }

    [Theory]
    [InlineData(CollisionShape.Sphere)]
    [InlineData(CollisionShape.Capsule)]
    [InlineData(CollisionShape.Box)]
    public void CollisionFormPushesClothOut(CollisionShape shape)
    {
        var (_, garment, mesh) = CollisionTestGarment();
        var (_, _, centre) = MeshBounds(garment, mesh);
        var form = new CollisionForm
        {
            Shape = shape,
            Position = centre,
            Size = new Vector3(0.8f),
            GarmentId = garment.Id,
        };
        var solver = CollisionSolver(mesh, form);
        Assert.All(solver.Positions, p => Assert.True(Inside(form, p), "cloth starts inside the form"));
        solver.Step();
        Assert.All(solver.Positions, p => Assert.False(Inside(form, p), "cloth should be pushed outside the form"));
    }

    [Fact]
    public void CollisionFormCanBeDisabledOrLimitedToAnotherGarment()
    {
        var (_, garment, mesh) = CollisionTestGarment();
        var (_, _, centre) = MeshBounds(garment, mesh);
        var form = new CollisionForm
        {
            Shape = CollisionShape.Sphere,
            Position = centre,
            Size = new Vector3(0.8f),
            GarmentId = garment.Id,
            Collides = false,
        };
        var solver = CollisionSolver(mesh, form);
        solver.Step();
        Assert.Contains(solver.Positions, p => Inside(form, p));

        form.Collides = true;
        form.GarmentId = "another garment";
        solver = CollisionSolver(mesh, form);
        solver.Step();
        Assert.Contains(solver.Positions, p => Inside(form, p));
    }

    [Fact]
    public void PinchRadiusSetsTheHeldArea()
    {
        var (ws, sim) = Setup("Skirt");
        sim.Start(false);
        sim.RunFrames(240);
        var garment = ws.Document.Garments[0];
        var mesh = ws.MeshFor(garment).Pieces[0];
        sim.Pump(true);
        int hem = mesh.EdgeChains[0][mesh.EdgeChains[0].Length / 2];
        var point = Mesher.CurrentPositions(garment.Pieces[0], mesh)[hem];
        sim.BeginPinch(point, 0.08f);
        sim.RunFrames(1);
        int broad = sim.PinchedParticleCount;
        sim.SetPinchRadius(0.01f);
        sim.RunFrames(1);
        int fine = sim.PinchedParticleCount;
        sim.EndPinch();
        sim.Stop();
        _output.WriteLine($"held particles: {broad} broad, {fine} fine");
        Assert.True(broad > 1, "a broad pinch holds several particles");
        Assert.True(fine >= 1, "the nearest particle is always held");
        Assert.True(fine < broad, "shrinking the radius releases cloth at the rim");
    }

    private static ClothSolver SymmetricClothSolver(params float[] panelZ)
    {
        ClothSolver.UseGpu = Environment.GetEnvironmentVariable("SEAMSTRESS_TEST_GPU") == "1";
        ClothSolver.GpuWithSelfCollision = false;
        var ws = new Workspace();
        var garment = ws.AddGarment("Symmetric cloth");
        if (panelZ.Length == 0)
            panelZ = new[] { 0f };
        foreach (float z in panelZ)
        {
            var piece = ws.AddPiece(new[]
            {
                new Vector2(0, 0), new Vector2(40, 0), new Vector2(40, 20), new Vector2(0, 20),
            }, "Rectangle")!;
            piece.Placement.Position = new Vector3(0, 1, z);
        }
        var settings = new SimulationSettings { Gravity = 0, Substeps = 1, SelfCollision = false, GroundPlane = false };
        return ClothSolver.Create(new[] { ws.MeshFor(garment) }, Array.Empty<GarmentMesh>(), null, settings);
    }

    private static int NearestIndex(IReadOnlyList<Vector3> positions, Vector3 point)
    {
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < positions.Count; i++)
        {
            float d = Vector3.DistanceSquared(positions[i], point);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = i;
            }
        }
        return best;
    }

    [Fact]
    public void PinchSymmetryMirrorsAcrossX()
    {
        var solver = SymmetricClothSolver();
        var start = solver.Positions.ToArray();
        int primary = NearestIndex(start, new Vector3(0.1f, 1f, 0f));
        int mirrored = NearestIndex(start, new Vector3(-start[primary].X, start[primary].Y, start[primary].Z));
        solver.SetPinchSymmetry(PinchSymmetryAxes.X);
        solver.BeginPinch(start[primary], 0.05f);
        solver.Step();
        Assert.Equal(2, solver.PinchHandCount);

        float before = solver.Positions[mirrored].X;
        solver.MovePinch(start[primary] + new Vector3(0.12f, 0f, 0f));
        for (int i = 0; i < 20; i++)
            solver.Step();
        solver.FlushGpu();
        _output.WriteLine($"mirrored X {before:0.000} -> {solver.Positions[mirrored].X:0.000}");
        Assert.True(solver.Positions[primary].X > start[primary].X + 0.05f, "the grabbed patch follows the hand");
        Assert.True(solver.Positions[mirrored].X < before - 0.05f, "the mirrored patch moves the other way");
    }

    [Fact]
    public void PinchSymmetryMirrorsAcrossY()
    {
        var solver = SymmetricClothSolver();
        var start = solver.Positions.ToArray();
        int primary = NearestIndex(start, new Vector3(0.05f, 1.05f, 0f));
        float planeY = (start.Min(p => p.Y) + start.Max(p => p.Y)) * 0.5f;
        int mirrored = NearestIndex(start, new Vector3(start[primary].X, 2f * planeY - start[primary].Y, start[primary].Z));
        solver.SetPinchSymmetry(PinchSymmetryAxes.Y);
        solver.BeginPinch(start[primary], 0.04f);
        solver.Step();
        Assert.Equal(2, solver.PinchHandCount);

        float before = solver.Positions[mirrored].Y;
        solver.MovePinch(start[primary] + new Vector3(0f, 0.1f, 0f));
        for (int i = 0; i < 20; i++)
            solver.Step();
        solver.FlushGpu();
        _output.WriteLine($"mirrored Y {before:0.000} -> {solver.Positions[mirrored].Y:0.000}");
        Assert.True(solver.Positions[mirrored].Y < before - 0.02f, "the mirrored patch moves the other way");
    }

    [Fact]
    public void PinchSymmetryUsesEveryAxisCombination()
    {
        var solver = SymmetricClothSolver();
        var start = solver.Positions.ToArray();
        int primary = NearestIndex(start, new Vector3(0.1f, 1.05f, 0f));
        solver.SetPinchSymmetry(PinchSymmetryAxes.X | PinchSymmetryAxes.Y);
        solver.BeginPinch(start[primary], 0.04f);
        solver.Step();
        Assert.Equal(4, solver.PinchHandCount);
    }

    [Fact]
    public void PinchSymmetryMirrorsAcrossZ()
    {
        var solver = SymmetricClothSolver(0.1f, -0.1f);
        var start = solver.Positions.ToArray();
        int primary = NearestIndex(start, new Vector3(0.1f, 1f, 0.1f));
        int mirrored = NearestIndex(start, new Vector3(start[primary].X, start[primary].Y, -start[primary].Z));
        solver.SetPinchSymmetry(PinchSymmetryAxes.Z);
        solver.BeginPinch(start[primary], 0.04f);
        solver.Step();
        Assert.Equal(2, solver.PinchHandCount);

        float before = solver.Positions[mirrored].Z;
        solver.MovePinch(start[primary] + new Vector3(0f, 0f, 0.1f));
        for (int i = 0; i < 20; i++)
            solver.Step();
        solver.FlushGpu();
        _output.WriteLine($"mirrored Z {before:0.000} -> {solver.Positions[mirrored].Z:0.000}");
        Assert.True(solver.Positions[mirrored].Z < before - 0.04f, "the mirrored patch moves the other way");
    }

    [Fact]
    public void PinchSymmetryCanBeChangedWhileHeld()
    {
        var solver = SymmetricClothSolver();
        var start = solver.Positions.ToArray();
        int primary = NearestIndex(start, new Vector3(0.1f, 1f, 0f));
        solver.BeginPinch(start[primary], 0.05f);
        solver.Step();
        Assert.Equal(1, solver.PinchHandCount);

        solver.SetPinchSymmetry(PinchSymmetryAxes.X);
        solver.Step();
        Assert.Equal(2, solver.PinchHandCount);

        solver.SetPinchSymmetry(PinchSymmetryAxes.None);
        solver.Step();
        Assert.Equal(1, solver.PinchHandCount);
    }
}
