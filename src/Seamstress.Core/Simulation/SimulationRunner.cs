using System.Diagnostics;
using System.Numerics;

namespace Seamstress.Core.Simulation;

/// <summary>Runs a <see cref="ClothSolver"/> on a background thread and hands finished frames to the UI thread.</summary>
public sealed class SimulationRunner : IDisposable
{
    // Drape runs at full speed until the cloth has settled, then drops to real-time pacing. Every Step still advances
    // exactly 1/60 s of simulated time, so the result is the same as running at 60 Hz; only the wall-clock time changes.
    private const double FramePeriod = 1000.0 / 60.0;
    private const long MinimumFastForwardSteps = 60;
    private const long MaximumFastForwardSteps = 1200;
    private const int CalmStepsToSettle = 30;
    private const float CalmPeakSpeed = 0.05f;
    private const float CalmSeamGap = 0.02f;

    private readonly ClothSolver _solver;
    private readonly object _gate = new();
    private readonly object _startGate = new();
    private readonly Vector3[] _front;
    private bool _startRequested;
    private Thread? _thread;
    private volatile bool _running;
    private long _frame;
    private long _taken;
    private long _steps;
    private int _calmSteps;
    private bool _fastForward = true;

    public SimulationRunner(ClothSolver solver)
    {
        _solver = solver;
        _front = (Vector3[])solver.Positions.Clone();
    }

    public ClothSolver Solver => _solver;
    public bool IsRunning => _running;

    /// <summary>True while the runner is stepping as fast as it can instead of pacing at 60 Hz.</summary>
    public bool FastForwarding => _fastForward;

    /// <summary>Simulation frames completed so far.</summary>
    public long Frame => Interlocked.Read(ref _frame);

    /// <summary>Milliseconds the most recent solver step took.</summary>
    public double StepMilliseconds { get; private set; }

    public string? Error { get; private set; }

    public void Start()
    {
        if (_running)
            return;
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Seamstress simulation" };
        _thread.Start();
    }

    /// <summary>Lets the simulation thread take its first step. Also used to wake it for shutdown.</summary>
    private void RequestStart()
    {
        lock (_startGate)
        {
            _startRequested = true;
            Monitor.PulseAll(_startGate);
        }
    }

    private void Loop()
    {
        var clock = Stopwatch.StartNew();
        try
        {
            // Do not advance at all until the caller actually asks for a frame. This keeps RunFrames deterministic on
            // the calling thread even though a real-time run never sleeps once it starts.
            lock (_startGate)
            {
                while (!_startRequested && _running)
                    Monitor.Wait(_startGate);
            }
            while (_running)
            {
                double started = clock.Elapsed.TotalMilliseconds;
                _solver.Step();
                _steps++;
                UpdateFastForward();
                lock (_gate)
                {
                    Array.Copy(_solver.Positions, _front, _front.Length);
                    _frame++;
                }
                double elapsed = clock.Elapsed.TotalMilliseconds - started;
                StepMilliseconds = elapsed;
                if (!_fastForward && elapsed < FramePeriod)
                    Thread.Sleep((int)(FramePeriod - elapsed));
            }
        }
        catch (Exception e)
        {
            Error = e.Message;
            _running = false;
        }
    }

    /// <summary>Leaves full-speed draping once the cloth has been calm for a moment, or as soon as the user pinches.</summary>
    private void UpdateFastForward()
    {
        if (!_fastForward)
            return;
        if (_solver.IsPinching)
        {
            _fastForward = false;
            return;
        }
        if (_steps < MinimumFastForwardSteps)
            return;
        bool calm = _solver.PeakSpeed < CalmPeakSpeed && _solver.SeamGap < CalmSeamGap;
        _calmSteps = calm ? _calmSteps + 1 : 0;
        if (_calmSteps >= CalmStepsToSettle || _steps >= MaximumFastForwardSteps)
            _fastForward = false;
    }

    /// <summary>Runs a fixed number of frames on the calling thread (headless use and tests). Stops the thread first.</summary>
    public void RunFrames(int frames)
    {
        Stop();
        for (int i = 0; i < frames; i++)
            _solver.Step();
        _solver.FlushGpu();
        lock (_gate)
        {
            Array.Copy(_solver.Positions, _front, _front.Length);
            _frame += frames;
        }
    }

    /// <summary>Stops the simulation thread and waits for it to finish its current step.</summary>
    public void Stop()
    {
        _running = false;
        RequestStart();
        _thread?.Join();
        _thread = null;
        _solver.FlushGpu();
    }

    /// <summary>
    /// Returns per-piece drape arrays for the newest frame, or null when nothing changed since the last call.
    /// Pass <paramref name="force"/> to get the current state regardless.
    /// </summary>
    public Dictionary<string, float[]>? TakeFrame(bool force = false)
    {
        RequestStart();
        lock (_gate)
        {
            if (!force && _taken == _frame)
                return null;
            _taken = _frame;
            var result = new Dictionary<string, float[]>();
            foreach (var piece in _solver.Pieces)
            {
                if (!piece.Simulated)
                    continue;
                var drape = new float[piece.Mesh.VertexCount * 3];
                for (int i = 0; i < piece.Mesh.VertexCount; i++)
                {
                    var p = _front[piece.Offset + i];
                    drape[3 * i] = p.X;
                    drape[3 * i + 1] = p.Y;
                    drape[3 * i + 2] = p.Z;
                }
                result[piece.Piece.Id] = drape;
            }
            return result;
        }
    }

    public void Dispose() => Stop();
}
