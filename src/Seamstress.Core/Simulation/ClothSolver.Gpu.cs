using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.GLFW;
using Silk.NET.OpenGL;

namespace Seamstress.Core.Simulation;

public sealed partial class ClothSolver : IDisposable
{
    /// <summary>
    /// Opt-in switch for the OpenGL compute path. The app enables it; tests and headless tools use the CPU path
    /// unless they ask for it, which keeps their results independent of the machine's graphics driver.
    /// </summary>
    public static bool UseGpu { get; set; }

    /// <summary>
    /// Allows the experimental GPU path to handle cloth-to-cloth contacts too. It is opt-in because the once-per-frame
    /// contact search is not accurate enough for tightly layered or folding cloth; without it, collision stays on the
    /// CPU while the GPU handles body collision and constraints.
    /// </summary>
    public static bool GpuWithSelfCollision { get; set; }

    private GpuBackend? _gpu;
    private bool _gpuTried;
    private bool _gpuUnavailable;

    /// <summary>Why the OpenGL path could not start, if it was tried and failed.</summary>
    public static string? GpuFailure { get; private set; }

    /// <summary>True when the last step ran on the OpenGL compute backend.</summary>
    public bool UsingGpu { get; private set; }

    /// <summary>Constraint color counts and renderer, for diagnostics.</summary>
    public string? GpuDetails { get; private set; }

    /// <summary>Time spent uploading, dispatching and reading back in the most recent GPU step.</summary>
    public double GpuUploadMilliseconds { get; private set; }
    public double GpuDispatchMilliseconds { get; private set; }
    public double GpuReadbackMilliseconds { get; private set; }

    /// <summary>Runs the interactive (post-sewing) part of a step on the GPU. Returns false when the CPU must step.</summary>
    /// <summary>True when the solver is still sewing and therefore has to use the CPU.</summary>
    public bool AnySewing => _anySewing;

    private bool TryStepGpu(float h, int substeps)
    {
        if (Settings.SelfCollision && !GpuWithSelfCollision)
        {
            UsingGpu = false;
            return false;
        }
        if (!UseGpu || _gpuUnavailable)
        {
            UsingGpu = false;
            return false;
        }
        if (_gpu == null && !_gpuTried)
        {
            _gpuTried = true;
            try
            {
                _gpu = GpuBackend.Create(this);
            }
            catch (Exception e)
            {
                GpuFailure = e.Message;
                _gpu = null;
                _gpuUnavailable = true;
            }
        }
        if (_gpu == null || _anySewing || _hasInflation || _collisionForms.Count > 0)
        {
            UsingGpu = false;
            return false;
        }
        return TryRunGpu(h, substeps);
    }

    private bool TryRunGpu(float h, int substeps)
    {
        if (_gpu == null)
        {
            UsingGpu = false;
            return false;
        }
        try
        {
            if (Settings.SelfCollision)
                FindContacts();
            _gpu.Step(h, substeps, PinchHandPath(h, substeps, out int handCount), handCount);
            UsingGpu = true;
            return true;
        }
        catch (Exception e)
        {
            GpuFailure = e.ToString();
            _gpu?.Dispose();
            _gpu = null;
            _gpuUnavailable = true;
            UsingGpu = false;
            Array.Copy(Positions, _previous, Positions.Length);
            Array.Clear(_velocity);
            return false;
        }
    }

    /// <summary>The hand positions for every substep, so the GPU moves the held patches exactly like ApplyPinch.</summary>
    private Vector3[] PinchHandPath(float h, int substeps, out int handCount)
    {
        var hands = _pinchHands;
        handCount = hands.Length;
        if (handCount == 0)
            return Array.Empty<Vector3>();
        Vector3 target;
        lock (_pinchGate)
            target = _pinchTarget;
        var path = new Vector3[handCount * substeps];
        float step = PinchMaxSpeed * h;
        for (int k = 0; k < handCount; k++)
        {
            var hand = hands[k];
            var handTarget = Reflect(target, hand.Mask, _pinchPlaneY);
            for (int i = 0; i < substeps; i++)
            {
                var toTarget = handTarget - hand.Hand;
                float distance = toTarget.Length();
                hand.Hand = distance <= step ? handTarget : hand.Hand + toTarget * (step / distance);
                path[k * substeps + i] = hand.Hand;
            }
        }
        return path;
    }

    /// <summary>Waits for the last pipelined GPU frame, so the CPU positions and peak speed are current.</summary>
    public void FlushGpu() => _gpu?.FlushReadback();

    public void Dispose()
    {
        _gpu?.Dispose();
        _gpu = null;
    }

    private sealed unsafe class GpuBackend : IDisposable
    {
        private const uint PosBinding = 0, PrevBinding = 1, VelBinding = 2, StaticABinding = 3, StaticBBinding = 4;
        private const uint SewingBinding = 5, ConstraintBinding = 6, CorrectionBinding = 7, StartBinding = 8, IndexBinding = 9;
        private const uint ContactStartBinding = 10, ContactBinding = 11, TriangleBinding = 12, PinchBinding = 13;

        private readonly ClothSolver _solver;
        private readonly int _n;
        private readonly int _triCount;
        private readonly int _substeps;

        private readonly Glfw _glfw;
        private readonly WindowHandle* _window;
        private readonly GL _gl;

        private readonly uint _constraint, _contact, _body, _velocity;
        private readonly int _cH, _cInvH2, _cClosing, _cGravity, _cColorsD, _cColorsS, _cColorsH;
        private readonly int _cHandCount, _cPinchStride;
        private readonly int _contactPush;
        private readonly int _bodySdf, _bodyOrigin, _bodyCell, _bodyDim, _bodyHasSdf, _bodyGround;
        private readonly int _velocityInvH, _velocityLast;

        private readonly uint _positions, _previous, _velocityBuffer, _staticA, _staticB, _sewing, _pinch, _hands;
        private readonly ConstraintSet _distance, _seam, _hinge;
        private readonly uint _contactStart;
        private uint _contacts;
        private readonly uint _triangles, _peak;
        private readonly uint _readPosA, _readPosB, _peakRead;
        private readonly uint[] _peakData = new uint[1];
        private readonly uint _sdfTexture;
        private readonly bool _hasSdf;

        private readonly float[] _posData, _prevData, _velData, _staticAData, _staticBData, _sewingData, _pinchData;
        private readonly float[] _handsData = new float[MaxPinchHands * 4];
        private bool _stateUploaded;
        private int _readIndex;
        private IntPtr _readFence;
        private float[] _contactData;
        private readonly uint[] _contactStartData;
        private readonly Vector3 _gravity;

        private GpuBackend(ClothSolver solver)
        {
            _solver = solver;
            _n = solver.Positions.Length;
            _triCount = solver._tris.Length / 3;
            _substeps = Math.Clamp(solver.Settings.Substeps, 1, 64);
            _gravity = new Vector3(0, solver.Settings.Gravity, 0);

            _glfw = Glfw.GetApi();
            if (!_glfw.Init())
                throw new InvalidOperationException("GLFW could not start.");
            _glfw.WindowHint(WindowHintBool.Visible, false);
            _glfw.WindowHint(WindowHintClientApi.ClientApi, ClientApi.OpenGL);
            _glfw.WindowHint(WindowHintInt.ContextVersionMajor, 4);
            _glfw.WindowHint(WindowHintInt.ContextVersionMinor, 3);
            _glfw.WindowHint(WindowHintOpenGlProfile.OpenGlProfile, OpenGlProfile.Core);
            _window = _glfw.CreateWindow(1, 1, "Seamstress compute", null, null);
            if (_window == null)
                throw new InvalidOperationException("No OpenGL 4.3 context.");
            _glfw.MakeContextCurrent(_window);
            _gl = GL.GetApi(_glfw.GetProcAddress);
            string renderer = _gl.GetStringS(StringName.Renderer) ?? "";
            if (renderer.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase)
                || renderer.Contains("softpipe", StringComparison.OrdinalIgnoreCase)
                || renderer.Contains("swrast", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Software OpenGL is not used for cloth.");
            }
            _gl.GetInteger(GetPName.MaxShaderStorageBufferBindings, out int maxBindings);
            if (maxBindings < 14)
                throw new InvalidOperationException("Not enough shader storage buffer bindings.");

            _constraint = Compile(GpuConstraintShader);
            _contact = Compile(GpuContactShader);
            _body = Compile(GpuBodyShader);
            _velocity = Compile(GpuVelocityShader);
            _cH = Location(_constraint, "uH");
            _cInvH2 = Location(_constraint, "uInvH2");
            _cClosing = Location(_constraint, "uClosing");
            _cGravity = Location(_constraint, "uGravity");
            _cHandCount = Location(_constraint, "uHandCount");
            _cPinchStride = Location(_constraint, "uPinchStride");
            _cColorsD = Location(_constraint, "uColorsD");
            _cColorsS = Location(_constraint, "uColorsS");
            _cColorsH = Location(_constraint, "uColorsH");
            _contactPush = Location(_contact, "uPushScale");
            _bodySdf = Location(_body, "uSdf");
            _bodyOrigin = Location(_body, "uOrigin");
            _bodyCell = Location(_body, "uCell");
            _bodyDim = Location(_body, "uDim");
            _bodyHasSdf = Location(_body, "uHasSdf");
            _bodyGround = Location(_body, "uGround");
            _velocityInvH = Location(_velocity, "uInvH");
            _velocityLast = Location(_velocity, "uLast");

            _posData = new float[_n * 4];
            _prevData = new float[_n * 4];
            _velData = new float[_n * 4];
            _staticAData = new float[_n * 4];
            _staticBData = new float[_n * 4];
            _sewingData = new float[Math.Max(1, solver._sewing.Length)];
            _pinchData = new float[_n * 4 * MaxPinchHands];
            _contactStartData = new uint[_n + 4];
            int contactCapacity = Math.Max(4, _n * 32);
            _contactData = new float[contactCapacity];

            _positions = Dynamic(_posData.Length);
            _previous = Dynamic(_prevData.Length);
            _velocityBuffer = Dynamic(_velData.Length);
            _staticA = Dynamic(_staticAData.Length);
            _staticB = Dynamic(_staticBData.Length);
            _sewing = Dynamic(_sewingData.Length);
            _pinch = Dynamic(_pinchData.Length);
            _hands = Dynamic(_handsData.Length);

            _distance = Colored(solver._ca, solver._cb, solver._rest, solver._compliance);
            _seam = Colored(solver._sa, solver._sb, null, null);
            _hinge = Colored(solver._ha, solver._hb, solver._hrest, solver._hcompliance);
            _solver.GpuDetails = $"{renderer}; colors distance {_distance.Colors}, seam {_seam.Colors}, hinge {_hinge.Colors}";

            var triangles = new uint[Math.Max(1, _triCount) * 4];
            for (int t = 0; t < _triCount; t++)
            {
                triangles[4 * t] = (uint)solver._tris[3 * t];
                triangles[4 * t + 1] = (uint)solver._tris[3 * t + 1];
                triangles[4 * t + 2] = (uint)solver._tris[3 * t + 2];
            }
            _triangles = StaticBuffer(triangles);
            _contactStart = Dynamic(_contactStartData.Length);
            _contacts = Dynamic(_contactData.Length);
            _peak = Dynamic(1);
            _readPosA = Dynamic(_posData.Length);
            _readPosB = Dynamic(_posData.Length);
            _peakRead = Dynamic(1);
            Upload(_peak, _peakData);

            var collider = solver.Collider;
            if (collider != null)
            {
                _sdfTexture = _gl.GenTexture();
                _gl.BindTexture(TextureTarget.Texture3D, _sdfTexture);
                _gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMinFilter, (int)GLEnum.Nearest);
                _gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureMagFilter, (int)GLEnum.Nearest);
                _gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
                _gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
                _gl.TexParameter(TextureTarget.Texture3D, TextureParameterName.TextureWrapR, (int)GLEnum.ClampToEdge);
                var data = collider.Data;
                fixed (float* ptr = data)
                    _gl.TexImage3D(TextureTarget.Texture3D, 0, InternalFormat.R32f,
                        (uint)collider.Nx, (uint)collider.Ny, (uint)collider.Nz, 0,
                        PixelFormat.Red, PixelType.Float, ptr);
                var check = new float[data.Length];
                fixed (float* ptr = check)
                    _gl.GetTexImage(TextureTarget.Texture3D, 0, PixelFormat.Red, PixelType.Float, ptr);
                for (int i = 0; i < check.Length; i += 9973)
                {
                    if (check[i] != data[i])
                        throw new InvalidOperationException($"SDF texture mismatch at {i}: {check[i]} vs {data[i]}.");
                }
                _hasSdf = true;
            }
            else
            {
                _sdfTexture = 0;
                _hasSdf = false;
            }

            UploadStatic();
        }

        public static GpuBackend? Create(ClothSolver solver)
        {
            try
            {
                return new GpuBackend(solver);
            }
            catch (Exception e)
            {
                GpuFailure = e.Message;
                return null;
            }
        }

        private uint Compile(string source)
        {
            uint shader = _gl.CreateShader(ShaderType.ComputeShader);
            _gl.ShaderSource(shader, source);
            _gl.CompileShader(shader);
            int ok = _gl.GetShader(shader, ShaderParameterName.CompileStatus);
            if (ok == 0)
            {
                string log = _gl.GetShaderInfoLog(shader);
                _gl.DeleteShader(shader);
                throw new InvalidOperationException("Compute shader did not compile: " + log);
            }
            uint program = _gl.CreateProgram();
            _gl.AttachShader(program, shader);
            _gl.LinkProgram(program);
            _gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linked);
            _gl.DeleteShader(shader);
            if (linked == 0)
            {
                string log = _gl.GetProgramInfoLog(program);
                _gl.DeleteProgram(program);
                throw new InvalidOperationException("Compute program did not link: " + log);
            }
            return program;
        }

        private int Location(uint program, string name) => _gl.GetUniformLocation(program, name);

        private uint Dynamic(int floats)
        {
            uint buffer = _gl.GenBuffer();
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, buffer);
            unsafe
            {
                _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, (nuint)(Math.Max(1, floats) * 4), null, BufferUsageARB.DynamicDraw);
            }
            return buffer;
        }

        private uint StaticBuffer(float[] data)
        {
            uint buffer = _gl.GenBuffer();
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, buffer);
            unsafe
            {
                fixed (float* ptr = data)
                    _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, (nuint)(data.Length * 4), ptr, BufferUsageARB.StaticDraw);
            }
            return buffer;
        }

        private uint StaticBuffer(uint[] data)
        {
            uint buffer = _gl.GenBuffer();
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, buffer);
            unsafe
            {
                fixed (uint* ptr = data)
                    _gl.BufferData(BufferTargetARB.ShaderStorageBuffer, (nuint)(data.Length * 4), ptr, BufferUsageARB.StaticDraw);
            }
            return buffer;
        }

        private sealed record ConstraintSet(uint Buffer, uint Starts, int Colors);

        private ConstraintSet Colored(int[] a, int[] b, float[]? rest, float[]? compliance)
        {
            int count = a.Length;
            var color = new int[count];
            var used = new ulong[_n];
            var degree = new int[_n];
            for (int i = 0; i < count; i++)
            {
                degree[a[i]]++;
                degree[b[i]]++;
            }
            var order = new int[count];
            for (int i = 0; i < count; i++)
                order[i] = i;
            Array.Sort(order, (i, j) =>
            {
                int di = degree[a[i]] + degree[b[i]];
                int dj = degree[a[j]] + degree[b[j]];
                return di != dj ? dj.CompareTo(di) : i.CompareTo(j);
            });
            int colors = 0;
            foreach (int i in order)
            {
                ulong taken = used[a[i]] | used[b[i]];
                int c = 0;
                while (c < 64 && (taken & (1UL << c)) != 0)
                    c++;
                if (c >= 64)
                    throw new InvalidOperationException("Too many constraint colors.");
                color[i] = c;
                used[a[i]] |= 1UL << c;
                used[b[i]] |= 1UL << c;
                colors = Math.Max(colors, c + 1);
            }
            var starts = new int[colors + 1];
            for (int i = 0; i < count; i++)
                starts[color[i] + 1]++;
            for (int i = 0; i < colors; i++)
                starts[i + 1] += starts[i];
            var fill = new int[colors];
            var data = new float[Math.Max(1, count) * 4];
            for (int i = 0; i < count; i++)
            {
                int c = color[i];
                int slot = starts[c] + fill[c]++;
                data[4 * slot] = a[i];
                data[4 * slot + 1] = b[i];
                data[4 * slot + 2] = rest?[i] ?? 0;
                data[4 * slot + 3] = compliance?[i] ?? 0;
            }
            var startData = new uint[starts.Length];
            for (int i = 0; i < starts.Length; i++)
                startData[i] = (uint)starts[i];
            return new ConstraintSet(StaticBuffer(data), StaticBuffer(startData), colors);
        }

        private void UploadStatic()
        {
            for (int i = 0; i < _n; i++)
            {
                _staticAData[4 * i] = _solver._invMass[i];
                _staticAData[4 * i + 1] = _solver._thickness[i];
                _staticAData[4 * i + 2] = _solver._friction[i];
                _staticAData[4 * i + 3] = _solver._drag[i];
                _staticBData[4 * i] = _solver._clothThickness[i];
                _staticBData[4 * i + 1] = _solver._openStitch[i] ? 1 : 0;
                _staticBData[4 * i + 2] = _solver._pieceOf[i];
                _staticBData[4 * i + 3] = _solver._garmentOfPiece[_solver._pieceOf[i]];
            }
            Upload(_staticA, _staticAData);
            Upload(_staticB, _staticBData);
        }

        private void Upload(uint buffer, float[] data)
        {
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, buffer);
            unsafe
            {
                fixed (float* ptr = data)
                    _gl.BufferSubData(BufferTargetARB.ShaderStorageBuffer, IntPtr.Zero, (nuint)(data.Length * 4), ptr);
            }
        }

        private void Upload(uint buffer, ReadOnlySpan<float> data)
        {
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, buffer);
            unsafe
            {
                fixed (float* ptr = data)
                    _gl.BufferSubData(BufferTargetARB.ShaderStorageBuffer, IntPtr.Zero, (nuint)(data.Length * 4), ptr);
            }
        }

        private void Upload(uint buffer, uint[] data)
        {
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, buffer);
            unsafe
            {
                fixed (uint* ptr = data)
                    _gl.BufferSubData(BufferTargetARB.ShaderStorageBuffer, IntPtr.Zero, (nuint)(data.Length * 4), ptr);
            }
        }

        public void Step(float h, int substeps, Vector3[] hands, int handCount)
        {
            var timing = System.Diagnostics.Stopwatch.StartNew();
            UploadFrame();
            _solver.GpuUploadMilliseconds = timing.Elapsed.TotalMilliseconds;
            timing.Restart();

            float invH = 1f / h;
            float invH2 = 1f / (h * h);
            float closing = SeamClosingSpeed * h;
            int groups = (_n + 127) / 128;
            for (int step = 0; step < substeps; step++)
            {
                _gl.UseProgram(_constraint);
                _gl.Uniform1(_cH, h);
                _gl.Uniform1(_cInvH2, invH2);
                _gl.Uniform1(_cClosing, closing);
                _gl.Uniform3(_cGravity, _gravity);
                _gl.Uniform1(_cHandCount, handCount);
                _gl.Uniform1(_cPinchStride, _n);
                if (handCount > 0)
                {
                    for (int hand = 0; hand < handCount; hand++)
                    {
                        var position = hands[hand * substeps + step];
                        _handsData[4 * hand] = position.X;
                        _handsData[4 * hand + 1] = position.Y;
                        _handsData[4 * hand + 2] = position.Z;
                        _handsData[4 * hand + 3] = 0;
                    }
                    Upload(_hands, _handsData.AsSpan(0, handCount * 4));
                }
                _gl.Uniform1(_cColorsD, _distance.Colors);
                _gl.Uniform1(_cColorsS, _seam.Colors);
                _gl.Uniform1(_cColorsH, _hinge.Colors);
                Bind(0, _positions);
                Bind(1, _previous);
                Bind(2, _velocityBuffer);
                Bind(3, _staticA);
                Bind(4, _staticB);
                Bind(5, _sewing);
                Bind(6, _pinch);
                Bind(7, _distance.Buffer);
                Bind(8, _distance.Starts);
                Bind(9, _seam.Buffer);
                Bind(10, _seam.Starts);
                Bind(11, _hinge.Buffer);
                Bind(12, _hinge.Starts);
                Bind(13, _hands);
                _gl.DispatchCompute(1, 1, 1);
                _gl.MemoryBarrier(MemoryBarrierMask.ShaderStorageBarrierBit);

                if (_solver._contactCount > 0)
                {
                    _gl.UseProgram(_contact);
                    _gl.Uniform1(_contactPush, 1.0f);
                    Bind(0, _positions);
                    Bind(1, _previous);
                    Bind(3, _staticA);
                    Bind(13, _contactStart);
                    Bind(14, _contacts);
                    Bind(15, _triangles);
                    _gl.DispatchCompute((uint)groups, 1, 1);
                    _gl.MemoryBarrier(MemoryBarrierMask.ShaderStorageBarrierBit);
                }

                _gl.UseProgram(_body);
                _gl.Uniform1(_bodyHasSdf, _hasSdf ? 1 : 0);
                _gl.Uniform1(_bodyGround, _solver.Settings.GroundPlane ? 1 : 0);
                if (_hasSdf)
                {
                    var sdf = _solver.Collider!;
                    _gl.Uniform3(_bodyOrigin, sdf.Origin);
                    _gl.Uniform1(_bodyCell, sdf.Cell);
                    _gl.Uniform3(_bodyDim, sdf.Nx, sdf.Ny, sdf.Nz);
                    _gl.ActiveTexture(TextureUnit.Texture0);
                    _gl.BindTexture(TextureTarget.Texture3D, _sdfTexture);
                    _gl.Uniform1(_bodySdf, 0);
                }
                Bind(0, _positions);
                Bind(1, _previous);
                Bind(3, _staticA);
                Bind(4, _staticB);
                _gl.DispatchCompute((uint)groups, 1, 1);
                _gl.MemoryBarrier(MemoryBarrierMask.ShaderStorageBarrierBit);

                _gl.UseProgram(_velocity);
                _gl.Uniform1(_velocityInvH, invH);
                _gl.Uniform1(_velocityLast, step == substeps - 1 ? 1 : 0);
                Bind(0, _positions);
                Bind(1, _previous);
                Bind(2, _velocityBuffer);
                Bind(3, _staticA);
                Bind(13, _peak);
                _gl.DispatchCompute((uint)groups, 1, 1);
                _gl.MemoryBarrier(MemoryBarrierMask.ShaderStorageBarrierBit);
            }
            _gl.MemoryBarrier(MemoryBarrierMask.AllBarrierBits);
            _solver.GpuDispatchMilliseconds = timing.Elapsed.TotalMilliseconds;
            timing.Restart();
            ScheduleReadback();
            _solver.GpuReadbackMilliseconds = timing.Elapsed.TotalMilliseconds;
        }

        private void Bind(uint binding, uint buffer) => _gl.BindBufferBase(BufferTargetARB.ShaderStorageBuffer, binding, buffer);

        private void UploadFrame()
        {
            var positions = _solver.Positions;
            var previous = _solver._previous;
            var velocity = _solver._velocity;
            for (int i = 0; i < _n; i++)
            {
                _posData[4 * i] = positions[i].X;
                _posData[4 * i + 1] = positions[i].Y;
                _posData[4 * i + 2] = positions[i].Z;
                _prevData[4 * i] = previous[i].X;
                _prevData[4 * i + 1] = previous[i].Y;
                _prevData[4 * i + 2] = previous[i].Z;
                _velData[4 * i] = velocity[i].X;
                _velData[4 * i + 1] = velocity[i].Y;
                _velData[4 * i + 2] = velocity[i].Z;
                _staticBData[4 * i + 1] = _solver._openStitch[i] ? 1 : 0;
            }
            int handCount = _solver._pinchHands.Length;
            int pinchStride = _n * 4;
            if (handCount > 0)
                Array.Clear(_pinchData, 0, handCount * pinchStride);
            for (int h = 0; h < handCount; h++)
            {
                var hand = _solver._pinchHands[h];
                int handStart = h * pinchStride;
                for (int k = 0; k < hand.Particles.Length; k++)
                {
                    int i = hand.Particles[k];
                    var offset = hand.Offset[k];
                    _pinchData[handStart + 4 * i] = hand.Strength[k];
                    _pinchData[handStart + 4 * i + 1] = offset.X;
                    _pinchData[handStart + 4 * i + 2] = offset.Y;
                    _pinchData[handStart + 4 * i + 3] = offset.Z;
                }
            }
            Array.Clear(_sewingData);
            for (int g = 0; g < _solver._sewing.Length; g++)
                _sewingData[g] = _solver._sewing[g];

            BuildContacts();

            if (!_stateUploaded)
            {
                Upload(_positions, _posData);
                Upload(_previous, _prevData);
                Upload(_velocityBuffer, _velData);
                _stateUploaded = true;
            }
            Upload(_staticB, _staticBData);
            Upload(_sewing, _sewingData);
            if (handCount > 0)
                Upload(_pinch, _pinchData.AsSpan(0, handCount * pinchStride));
            Upload(_contactStart, _contactStartData);
            int contactFloats = Math.Max(4, _solver._contactCount * 4);
            Upload(_contacts, _contactData.AsSpan(0, contactFloats));
            _peakData[0] = 0;
            Upload(_peak, _peakData);
        }

        private void BuildContacts()
        {
            Array.Clear(_contactStartData);
            var contacts = _solver._contacts;
            int count = _solver._contactCount;
            if (_contactData.Length < count * 4)
            {
                _contactData = new float[Math.Max(count * 4, _contactData.Length * 2)];
                DeleteBuffer(_contacts);
                _contacts = Dynamic(_contactData.Length);
            }
            for (int i = 0; i < count; i++)
                _contactStartData[contacts[i].Particle + 1]++;
            for (int i = 0; i < _n; i++)
                _contactStartData[i + 1] += _contactStartData[i];
            _contactStartData[_n + 1] = 0;
            for (int i = 0; i < count; i++)
            {
                var contact = contacts[i];
                _contactData[4 * i] = contact.Triangle;
                _contactData[4 * i + 1] = contact.Side;
                _contactData[4 * i + 2] = contact.Separation;
                _contactData[4 * i + 3] = 0;
            }
        }

        private void ReadBuffer(uint buffer, float[] data)
        {
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, buffer);
            unsafe
            {
                fixed (float* ptr = data)
                    _gl.GetBufferSubData(BufferTargetARB.ShaderStorageBuffer, IntPtr.Zero, (nuint)(data.Length * 4), ptr);
            }
        }

        public void CompleteReadback()
        {
            if (_readFence == 0)
                return;
            var status = _gl.ClientWaitSync(_readFence, SyncObjectMask.Bit, 0);
            if (status != GLEnum.AlreadySignaled && status != GLEnum.ConditionSatisfied)
                return;
            _gl.DeleteSync(_readFence);
            _readFence = 0;
            uint read = _readIndex == 0 ? _readPosA : _readPosB;
            ReadBuffer(read, _posData);
            var positions = _solver.Positions;
            for (int i = 0; i < _n; i++)
                positions[i] = new Vector3(_posData[4 * i], _posData[4 * i + 1], _posData[4 * i + 2]);
            var peak = new uint[1];
            ReadBuffer(_peakRead, peak);
            _solver.PeakSpeed = MathF.Sqrt(BitConverter.UInt32BitsToSingle(peak[0]));
        }

        public void FlushReadback()
        {
            if (_readFence == 0)
                return;
            _gl.ClientWaitSync(_readFence, SyncObjectMask.Bit, 1_000_000_000UL);
            CompleteReadback();
        }

        private void ScheduleReadback()
        {
            if (_readFence != 0)
                return;
            int next = _readIndex ^ 1;
            uint target = next == 0 ? _readPosA : _readPosB;
            _gl.BindBuffer(BufferTargetARB.CopyReadBuffer, _positions);
            _gl.BindBuffer(BufferTargetARB.CopyWriteBuffer, target);
            _gl.CopyBufferSubData(CopyBufferSubDataTarget.CopyReadBuffer, CopyBufferSubDataTarget.CopyWriteBuffer,
                IntPtr.Zero, IntPtr.Zero, (nuint)(_n * 4 * 4));
            _gl.BindBuffer(BufferTargetARB.CopyReadBuffer, _peak);
            _gl.BindBuffer(BufferTargetARB.CopyWriteBuffer, _peakRead);
            _gl.CopyBufferSubData(CopyBufferSubDataTarget.CopyReadBuffer, CopyBufferSubDataTarget.CopyWriteBuffer,
                IntPtr.Zero, IntPtr.Zero, 4);
            _readFence = _gl.FenceSync(SyncCondition.SyncGpuCommandsComplete, 0u);
            _readIndex = next;
        }

        private void ReadBuffer(uint buffer, uint[] data)
        {
            _gl.BindBuffer(BufferTargetARB.ShaderStorageBuffer, buffer);
            unsafe
            {
                fixed (uint* ptr = data)
                    _gl.GetBufferSubData(BufferTargetARB.ShaderStorageBuffer, IntPtr.Zero, (nuint)(data.Length * 4), ptr);
            }
        }

        public void Dispose()
        {
            try
            {
                if (_window != null)
                {
                    _glfw.MakeContextCurrent(_window);
                    DeletePrograms();
                    DeleteBuffer(_positions);
                    DeleteBuffer(_previous);
                    DeleteBuffer(_velocityBuffer);
                    DeleteBuffer(_staticA);
                    DeleteBuffer(_staticB);
                    DeleteBuffer(_sewing);
                    DeleteBuffer(_pinch);
                    DeleteBuffer(_hands);
                    DeleteBuffer(_distance.Buffer);
                    DeleteBuffer(_distance.Starts);
                    DeleteBuffer(_seam.Buffer);
                    DeleteBuffer(_seam.Starts);
                    DeleteBuffer(_hinge.Buffer);
                    DeleteBuffer(_hinge.Starts);
                    DeleteBuffer(_contactStart);
                    DeleteBuffer(_contacts);
                    DeleteBuffer(_triangles);
                    if (_hasSdf)
                        _gl.DeleteTexture(_sdfTexture);
                    _glfw.DestroyWindow(_window);
                }
                _glfw.Terminate();
            }
            catch
            {
                // A lost context during shutdown must not take the application down.
            }
        }

        private void DeletePrograms()
        {
            _gl.DeleteProgram(_constraint);
            _gl.DeleteProgram(_contact);
            _gl.DeleteProgram(_body);
            _gl.DeleteProgram(_velocity);
        }

        private void DeleteBuffer(uint buffer)
        {
            if (buffer != 0)
                _gl.DeleteBuffer(buffer);
        }
    }
}
