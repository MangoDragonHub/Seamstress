using System.Numerics;
using System.Diagnostics;
using System.Globalization;
using Seamstress.Core.Editing;
using Seamstress.Core.Geometry;
using Seamstress.Core.Simulation;
using Xunit;
using Xunit.Abstractions;

namespace Seamstress.Tests;

/// <summary>
/// Wall-clock benchmark of the cloth solver on the built-in templates. It is skipped by the normal test run; set
/// SEAMSTRESS_BENCH=1 to run it, optionally with SEAMSTRESS_BENCH_FRAMES and SEAMSTRESS_BENCH_REPS.
/// </summary>
[Trait("Category", "Benchmark")]
public class SimulationBenchmarkTests
{
    private const int DefaultFrames = 360;
    private const int DefaultRepetitions = 3;
    private const int DefaultWarmupFrames = 120;
    private const float CalmSpeed = 0.05f;
    private const int CalmFrames = 30;

    // Built lazily so the normal test run does not pay for it.
    private static readonly Lazy<Avatar> Mannequin = new(Avatar.CreateMannequin);

    private readonly ITestOutputHelper _output;

    public SimulationBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public static IEnumerable<object[]> Cases => Templates.Names.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(Cases))]
    public void DrapeTime(string template)
    {
        if (Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH") != "1")
        {
            _output.WriteLine("Set SEAMSTRESS_BENCH=1 to run the simulation benchmark.");
            return;
        }
        int frames = int.TryParse(Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH_FRAMES"), out int f) && f > 0
            ? f : DefaultFrames;
        int repetitions = int.TryParse(Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH_REPS"), out int r) && r > 0
            ? r : DefaultRepetitions;
        int warmupFrames = int.TryParse(Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH_WARMUP"), out int w) && w >= 0
            ? w : DefaultWarmupFrames;
        ClothSolver.UseGpu = false;

        var workspace = new Workspace();
        workspace.AddTemplate(template);
        var garment = workspace.Document.Garments[0];
        var simulated = new[] { workspace.MeshFor(garment) };
        var settings = workspace.Document.Simulation.Clone();
        var colliders = workspace.Document.Colliders.Select(c => c.Clone()).ToList();

        // Warm up JIT, the code paths shared by Create and Step, and the CPU clock before timing anything.
        var warmup = ClothSolver.Create(simulated, Array.Empty<GarmentMesh>(), Mannequin.Value.Sdf, settings, colliders);
        for (int i = 0; i < warmupFrames; i++)
            warmup.Step();
        warmup.Dispose();

        var perFrame = new List<double>();
        var cpuPerFrame = new List<double>();
        for (int rep = 0; rep < repetitions; rep++)
        {
            var create = Stopwatch.StartNew();
            var solver = ClothSolver.Create(simulated, Array.Empty<GarmentMesh>(), Mannequin.Value.Sdf, settings, colliders);
            create.Stop();

            int calm = 0;
            int calmAt = -1;
            double calmMilliseconds = -1;
            var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
            var run = Stopwatch.StartNew();
            for (int frame = 0; frame < frames; frame++)
            {
                solver.Step();
                if (solver.PeakSpeed < CalmSpeed)
                {
                    if (++calm >= CalmFrames && calmAt < 0)
                    {
                        calmAt = frame + 1;
                        calmMilliseconds = run.Elapsed.TotalMilliseconds;
                    }
                }
                else
                {
                    calm = 0;
                }
            }
            run.Stop();
            solver.Dispose();
            var cpu = Process.GetCurrentProcess().TotalProcessorTime - cpuBefore;

            double msPerFrame = run.Elapsed.TotalMilliseconds / frames;
            double cpuMsPerFrame = cpu.TotalMilliseconds / frames;
            perFrame.Add(msPerFrame);
            cpuPerFrame.Add(cpuMsPerFrame);
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"BENCH {template,-8} rep {rep + 1}: {solver.ParticleCount,6} particles, {solver.ConstraintCount,6} constraints, "
                + $"create {create.Elapsed.TotalMilliseconds,8:0.0} ms, {frames} frames {run.Elapsed.TotalMilliseconds,9:0.0} ms, "
                + $"{msPerFrame,7:0.00} ms/frame wall, {cpuMsPerFrame,7:0.00} ms/frame CPU, {1000 / msPerFrame,6:0.0} steps/s, "
                + $"calm@{calmAt} ({calmMilliseconds,8:0.0} ms), gap end {solver.SeamGap * 100,6:0.00} cm, peak end {solver.PeakSpeed,6:0.000} m/s"));
        }

        perFrame.Sort();
        cpuPerFrame.Sort();
        double median = perFrame[perFrame.Count / 2];
        double cpuMedian = cpuPerFrame[cpuPerFrame.Count / 2];
        double stepsPerSecond = 1000 / median;
        double pacedStepsPerSecond = Math.Min(60, stepsPerSecond);
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"BENCH {template,-8} summary: median {median:0.00} ms/frame wall, {cpuMedian:0.00} ms/frame CPU, {stepsPerSecond:0.0} steps/s solver, "
            + $"{median * 60:0} ms per simulated second, app pacing {pacedStepsPerSecond:0.0} steps/s "
            + $"({pacedStepsPerSecond / 60:0.00}x real time, solver headroom {stepsPerSecond / 60:0.00}x)"));
    }

    /// <summary>Measures the viewport's per-frame shell work with and without cached topology.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void ViewportShellCost(string template)
    {
        if (Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH") != "1")
        {
            _output.WriteLine("Set SEAMSTRESS_BENCH=1 to run the simulation benchmark.");
            return;
        }
        int repetitions = 200;
        var workspace = new Workspace();
        workspace.AddTemplate(template);
        var garment = workspace.Document.Garments[0];
        var mesh = workspace.MeshFor(garment);
        var pieces = mesh.Pieces;
        var positions = new Vector3[pieces.Count][];
        var triangles = new int[pieces.Count][];
        var uvs = new Vector2[pieces.Count][];
        var normals = new Vector3[pieces.Count][];
        for (int i = 0; i < pieces.Count; i++)
        {
            var piece = garment.FindPiece(pieces[i].PieceId)!;
            positions[i] = Mesher.CurrentPositions(piece, pieces[i]);
            triangles[i] = pieces[i].ShownTriangles(piece.FlipNormals);
            uvs[i] = new Vector2[positions[i].Length];
            normals[i] = new Vector3[positions[i].Length];
        }

        var full = Stopwatch.StartNew();
        for (int r = 0; r < repetitions; r++)
            for (int i = 0; i < pieces.Count; i++)
            {
                var n = Mesher.ComputeNormals(positions[i], triangles[i]);
                Mesher.BuildShell(positions[i], n, uvs[i], triangles[i], 0.004f);
            }
        full.Stop();

        var topology = new Mesher.ShellTopology[pieces.Count];
        var shellPositions = new Vector3[pieces.Count][];
        var shellNormals = new Vector3[pieces.Count][];
        for (int i = 0; i < pieces.Count; i++)
        {
            topology[i] = Mesher.BuildShellTopology(uvs[i], triangles[i], 0.004f);
            shellPositions[i] = new Vector3[topology[i].VertexCount];
            shellNormals[i] = new Vector3[topology[i].VertexCount];
        }
        var cached = Stopwatch.StartNew();
        for (int r = 0; r < repetitions; r++)
            for (int i = 0; i < pieces.Count; i++)
            {
                Mesher.ComputeNormals(positions[i], triangles[i], normals[i]);
                Mesher.FillShell(topology[i], positions[i], normals[i], shellPositions[i], shellNormals[i], 0.004f);
            }
        cached.Stop();

        _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"BENCH SHELL {template,-8}: rebuild {full.Elapsed.TotalMilliseconds / repetitions:0.00} ms/tick, "
            + $"cached {cached.Elapsed.TotalMilliseconds / repetitions:0.00} ms/tick"));
    }

    /// <summary>Measures solver cost while a hand drags the cloth, which is how real-time interaction runs.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void PinchDrapeTime(string template)
    {
        if (Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH") != "1")
        {
            _output.WriteLine("Set SEAMSTRESS_BENCH=1 to run the simulation benchmark.");
            return;
        }
        int frames = int.TryParse(Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH_FRAMES"), out int f) && f > 0
            ? f : 240;
        int repetitions = int.TryParse(Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH_REPS"), out int r) && r > 0
            ? r : DefaultRepetitions;
        bool gpu = Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH_GPU") == "1";
        ClothSolver.UseGpu = gpu;
        ClothSolver.GpuWithSelfCollision = gpu;

        var workspace = new Workspace();
        workspace.AddTemplate(template);
        var garment = workspace.Document.Garments[0];
        var simulated = new[] { workspace.MeshFor(garment) };
        var settings = workspace.Document.Simulation.Clone();
        var colliders = workspace.Document.Colliders.Select(c => c.Clone()).ToList();

        var perFrame = new List<double>();
        for (int rep = 0; rep < repetitions; rep++)
        {
            var solver = ClothSolver.Create(simulated, Array.Empty<GarmentMesh>(), Mannequin.Value.Sdf, settings, colliders);
            for (int i = 0; i < 120; i++)
                solver.Step();

            int grab = solver.Pieces.First(p => p.Simulated).Offset + solver.Pieces.First(p => p.Simulated).Mesh.VertexCount / 2;
            var centre = solver.Positions[grab];
            solver.BeginPinch(centre, 0.05f);
            var times = new double[frames];
            var clock = new Stopwatch();
            for (int frame = 0; frame < frames; frame++)
            {
                float angle = frame * MathF.Tau / 90f;
                solver.MovePinch(centre + new Vector3(MathF.Cos(angle) * 0.04f, MathF.Sin(angle) * 0.02f, 0));
                clock.Restart();
                solver.Step();
                clock.Stop();
                times[frame] = clock.Elapsed.TotalMilliseconds;
            }
            solver.FlushGpu();
            solver.Dispose();
            Array.Sort(times);
            double median = times[times.Length / 2];
            double p95 = times[(int)(times.Length * 0.95)];
            perFrame.Add(median);
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"BENCH PINCH {template,-8} rep {rep + 1}: {solver.ParticleCount,6} particles, {solver.PinchedParticleCount,3} held, "
                + $"median {median,7:0.00} ms/frame, p95 {p95,7:0.00} ms, max {times[^1],7:0.00} ms, "
                + $"{1000 / median,6:0.0} steps/s"));
        }
        perFrame.Sort();
        double overall = perFrame[perFrame.Count / 2];
        _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"BENCH PINCH {template,-8} summary: median {overall:0.00} ms/frame, "
            + $"{1000 / overall:0.0} steps/s, {Math.Min(60, 1000 / overall) / 60:0.00}x real time"));
    }

    /// <summary>Measures the wall-clock time from starting a run until the runner leaves fast-forward mode.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void FastForwardDrapeTime(string template)
    {
        if (Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH") != "1")
        {
            _output.WriteLine("Set SEAMSTRESS_BENCH=1 to run the simulation benchmark.");
            return;
        }
        int repetitions = int.TryParse(Environment.GetEnvironmentVariable("SEAMSTRESS_BENCH_REPS"), out int r) && r > 0
            ? r : DefaultRepetitions;
        ClothSolver.UseGpu = false;

        var workspace = new Workspace();
        workspace.AddTemplate(template);
        var garment = workspace.Document.Garments[0];
        var simulated = new[] { workspace.MeshFor(garment) };
        var settings = workspace.Document.Simulation.Clone();
        var colliders = workspace.Document.Colliders.Select(c => c.Clone()).ToList();

        for (int rep = 0; rep < repetitions; rep++)
        {
            var solver = ClothSolver.Create(simulated, Array.Empty<GarmentMesh>(), Mannequin.Value.Sdf, settings, colliders);
            using var runner = new SimulationRunner(solver);
            var clock = Stopwatch.StartNew();
            runner.Start();
            runner.TakeFrame();
            while (runner.IsRunning && runner.FastForwarding && clock.Elapsed.TotalSeconds < 30)
                Thread.Sleep(2);
            clock.Stop();
            runner.Stop();
            solver.Dispose();

            long frames = runner.Frame;
            double fastForward = clock.Elapsed.TotalMilliseconds;
            double paced = frames / 60.0 * 1000.0;
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"BENCH RUNNER {template,-8} rep {rep + 1}: {solver.ParticleCount,6} particles, {frames,4} frames to calm, "
                + $"fast-forward {fastForward,8:0} ms, paced 60 Hz {paced,8:0} ms, speedup {paced / fastForward,5:0.00}x, "
                + $"peak {solver.PeakSpeed,5:0.000} m/s, gap {solver.SeamGap * 100,5:0.00} cm, error {runner.Error ?? "none"}"));
        }
    }
}
