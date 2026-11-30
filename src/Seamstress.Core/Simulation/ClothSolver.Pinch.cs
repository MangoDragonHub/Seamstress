using System.Numerics;

namespace Seamstress.Core.Simulation;

/// <summary>Axes mirrored while Pinch symmetry is on. X is left/right, Y up/down and Z front/back.</summary>
[Flags]
public enum PinchSymmetryAxes
{
    None = 0,
    X = 1,
    Y = 2,
    Z = 4,
}

// Pinching: the user takes hold of the cloth at a point and drags it. The particles around that point follow the
// hand, most strongly at its centre, while the rest of the simulation (seams, stretch, collisions) keeps running,
// so the cloth can be tugged into place but not pulled through the body. With symmetry on, the same hold is
// repeated on the mirrored patches.
public sealed partial class ClothSolver
{
    private const float PinchMaxSpeed = 1.5f;
    private const float PinchPickDistance = 0.10f;
    private const int MaxPinchHands = 8;

    private sealed class PinchHand
    {
        public PinchSymmetryAxes Mask;
        public Vector3 Hand;
        public int[] Particles = Array.Empty<int>();
        public float[] Strength = Array.Empty<float>();
        public Vector3[] Offset = Array.Empty<Vector3>();
    }

    private readonly object _pinchGate = new();
    private Vector3? _pinchRequest;
    private float _pinchRadius;
    private Vector3 _pinchTarget;
    private bool _pinchRelease;
    private bool _pinchRecapture;
    private int _pinchGarment = -1;
    private PinchSymmetryAxes _pinchSymmetry;
    private float _pinchPlaneY;

    private PinchHand[] _pinchHands = Array.Empty<PinchHand>();
    private int _pinchedCount;

    /// <summary>True while a patch of cloth is being held. Safe to call from any thread.</summary>
    public bool IsPinching
    {
        get
        {
            lock (_pinchGate)
                return _pinchedCount > 0 || _pinchRequest != null;
        }
    }

    public int PinchedParticleCount => Volatile.Read(ref _pinchedCount);

    /// <summary>The number of hands holding cloth, including mirrored hands.</summary>
    public int PinchHandCount => _pinchHands.Length;

    /// <summary>Takes hold of the simulated cloth nearest to <paramref name="point"/>. Safe to call from any thread.</summary>
    public void BeginPinch(Vector3 point, float radius = 0.05f)
    {
        lock (_pinchGate)
        {
            _pinchRequest = point;
            _pinchRadius = Math.Clamp(radius, 0.005f, 0.2f);
            _pinchTarget = point;
            _pinchRelease = false;
            _pinchRecapture = false;
        }
    }

    public void SetPinchRadius(float radius)
    {
        lock (_pinchGate)
        {
            _pinchRadius = Math.Clamp(radius, 0.005f, 0.2f);
            _pinchRecapture = true;
        }
    }

    /// <summary>Chooses which axes mirrored hands are added on. Safe to call from any thread.</summary>
    public void SetPinchSymmetry(PinchSymmetryAxes axes)
    {
        lock (_pinchGate)
        {
            if (_pinchSymmetry == axes)
                return;
            _pinchSymmetry = axes;
            if (_pinchedCount > 0)
                _pinchRecapture = true;
        }
    }

    /// <summary>Moves the hand; the held cloth follows at a limited speed.</summary>
    public void MovePinch(Vector3 target)
    {
        lock (_pinchGate)
            _pinchTarget = target;
    }

    public void EndPinch()
    {
        lock (_pinchGate)
        {
            _pinchRelease = true;
            _pinchRequest = null;
        }
    }

    /// <summary>Start of a frame: act on what the user did since the last one.</summary>
    private void UpdatePinch()
    {
        Vector3? request;
        float radius;
        bool recapture;
        PinchSymmetryAxes symmetry;
        lock (_pinchGate)
        {
            if (_pinchRelease)
            {
                _pinchHands = Array.Empty<PinchHand>();
                _pinchedCount = 0;
                _pinchRelease = false;
                _pinchRecapture = false;
                _pinchGarment = -1;
            }
            request = _pinchRequest;
            radius = _pinchRadius;
            recapture = _pinchRecapture;
            symmetry = _pinchSymmetry;
            _pinchRequest = null;
            _pinchRecapture = false;
        }
        if (request is { } point)
        {
            CapturePinch(point, radius, snapToCloth: true, symmetry);
            return;
        }
        if (recapture && _pinchHands.Length > 0)
            CapturePinch(_pinchHands[0].Hand, radius, snapToCloth: false, symmetry);
    }

    private void CapturePinch(Vector3 point, float radius, bool snapToCloth, PinchSymmetryAxes symmetry)
    {
        var x = Positions;
        var taken = new bool[x.Length];
        int garment = snapToCloth ? -1 : _pinchGarment;
        int nearest = FindNearest(x, point, garment, taken);
        if (nearest < 0)
        {
            if (snapToCloth)
            {
                lock (_pinchGate)
                {
                    _pinchHands = Array.Empty<PinchHand>();
                    _pinchedCount = 0;
                    _pinchGarment = -1;
                }
            }
            return;
        }
        if (garment < 0)
            garment = _pinchGarment = _garmentOfPiece[_pieceOf[nearest]];
        float planeY = snapToCloth || _pinchHands.Length == 0 ? GarmentMidHeight(garment) : _pinchPlaneY;
        _pinchPlaneY = planeY;

        var hands = new List<PinchHand>();
        var primary = x[nearest];
        AddHand(x, nearest, radius, PinchSymmetryAxes.None, taken, hands);

        // Every combination of the enabled axes gets its own mirrored hand. The primary grab comes first, so a
        // particle that lies on a mirror plane is held once rather than by several hands.
        for (int mask = 1; mask < 8; mask++)
        {
            var axes = (PinchSymmetryAxes)mask;
            if ((symmetry & axes) != axes)
                continue;
            var mirrored = Reflect(primary, axes, planeY);
            int mirrorNearest = FindNearest(x, mirrored, garment, taken);
            if (mirrorNearest >= 0)
                AddHand(x, mirrorNearest, radius, axes, taken, hands);
        }

        int total = 0;
        foreach (var hand in hands)
            total += hand.Particles.Length;
        lock (_pinchGate)
        {
            _pinchHands = hands.ToArray();
            _pinchedCount = total;
        }
    }

    private int FindNearest(Vector3[] x, Vector3 point, int garment, bool[] taken)
    {
        int nearest = -1;
        float best = PinchPickDistance * PinchPickDistance;
        for (int i = 0; i < x.Length; i++)
        {
            if (taken[i] || _invMass[i] == 0)
                continue;
            if (garment >= 0 && _garmentOfPiece[_pieceOf[i]] != garment)
                continue;
            float d = Vector3.DistanceSquared(x[i], point);
            if (d < best)
            {
                best = d;
                nearest = i;
            }
        }
        return nearest;
    }

    private void AddHand(Vector3[] x, int nearest, float radius, PinchSymmetryAxes axes, bool[] taken, List<PinchHand> hands)
    {
        var centre = x[nearest];
        var particles = new List<int>();
        var strength = new List<float>();
        var offsets = new List<Vector3>();

        // Everything within the radius comes along, fading out towards the rim so the cloth is not creased there.
        for (int i = 0; i < x.Length; i++)
        {
            if (taken[i] || _invMass[i] == 0 || _garmentOfPiece[_pieceOf[i]] != _pinchGarment)
                continue;
            float d = Vector3.Distance(x[i], centre);
            if (d >= radius && i != nearest)
                continue;
            float falloff = MathF.Max(0f, 1f - d / radius);
            particles.Add(i);
            strength.Add(i == nearest ? 1f : falloff * falloff);
            offsets.Add(x[i] - centre);
            taken[i] = true;
        }
        hands.Add(new PinchHand
        {
            Mask = axes,
            Hand = centre,
            Particles = particles.ToArray(),
            Strength = strength.ToArray(),
            Offset = offsets.ToArray(),
        });
    }

    /// <summary>The garment's vertical middle, used as the Y mirror plane while this pinch is held.</summary>
    private float GarmentMidHeight(int garment)
    {
        float min = float.MaxValue;
        float max = float.MinValue;
        for (int i = 0; i < Positions.Length; i++)
        {
            if (_garmentOfPiece[_pieceOf[i]] != garment)
                continue;
            float y = Positions[i].Y;
            if (y < min)
                min = y;
            if (y > max)
                max = y;
        }
        return min <= max ? (min + max) * 0.5f : 0f;
    }

    private static Vector3 Reflect(Vector3 point, PinchSymmetryAxes axes, float planeY)
        => new(
            (axes & PinchSymmetryAxes.X) != 0 ? -point.X : point.X,
            (axes & PinchSymmetryAxes.Y) != 0 ? 2f * planeY - point.Y : point.Y,
            (axes & PinchSymmetryAxes.Z) != 0 ? -point.Z : point.Z);

    /// <summary>Every substep: draw the held particles towards their hands.</summary>
    private void ApplyPinch(float h)
    {
        var hands = _pinchHands;
        if (hands.Length == 0)
            return;
        Vector3 target;
        lock (_pinchGate)
            target = _pinchTarget;

        var x = Positions;
        float step = PinchMaxSpeed * h;
        foreach (var hand in hands)
        {
            var handTarget = Reflect(target, hand.Mask, _pinchPlaneY);
            var toTarget = handTarget - hand.Hand;
            float distance = toTarget.Length();
            hand.Hand = distance <= step ? handTarget : hand.Hand + toTarget * (step / distance);
            for (int k = 0; k < hand.Particles.Length; k++)
            {
                int i = hand.Particles[k];
                x[i] += (hand.Hand + hand.Offset[k] - x[i]) * hand.Strength[k];
            }
        }
    }
}
