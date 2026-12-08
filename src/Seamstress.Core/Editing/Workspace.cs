using System.Numerics;
using Seamstress.Core.Geometry;
using Seamstress.Core.IO;
using Seamstress.Core.Model;

namespace Seamstress.Core.Editing;

/// <summary>
/// The open project together with everything the UI needs around it: selection, undo history, the current file and a
/// cache of generated meshes. Every change to the document goes through here so it is undoable.
/// </summary>
public sealed class Workspace
{
    private readonly Dictionary<string, (string Key, GarmentMesh Mesh)> _meshes = new();

    public History History { get; }
    public Document Document => History.Current;
    public string? FilePath { get; private set; }

    public HashSet<string> SelectedPieces { get; } = new();
    public string? SelectedSeamId { get; private set; }
    public (string PieceId, int Index)? SelectedPoint { get; private set; }

    /// <summary>The internal line selected in the 2D view, if any.</summary>
    public (string PieceId, string LineId)? SelectedInternalLine { get; private set; }

    /// <summary>Mesh vertices selected with the 3D pin brush, by piece id; not part of the document.</summary>
    public Dictionary<string, HashSet<int>> PinSelection { get; } = new();
    private readonly Dictionary<string, string> _pinSelectionKeys = new();
    public int PinSelectionCount => PinSelection.Sum(p => p.Value.Count);

    /// <summary>The mesh fingerprint a brush selection was made on, so a rebuilt mesh does not reuse its indices.</summary>
    public string? PinSelectionKey(string pieceId) => _pinSelectionKeys.GetValueOrDefault(pieceId);

    /// <summary>The garment or group row highlighted in the layers panel, if any.</summary>
    public string? SelectedLayerId { get; private set; }

    /// <summary>The 2D reference image selected in the pattern view, if any.</summary>
    public string? SelectedReferenceId { get; private set; }

    public string? SelectedColliderId { get; private set; }

    public string? ActiveGarmentId { get; private set; }

    public event Action? SelectionChanged;

    public Workspace(Document? document = null)
    {
        History = new History(document ?? new Document());
        History.Changed += Sanitize;
        ActiveGarmentId = Document.Garments.FirstOrDefault()?.Id;
    }

    public Garment? ActiveGarment => Document.FindGarment(ActiveGarmentId) ?? Document.Garments.FirstOrDefault();

    public IEnumerable<PatternPiece> SelectedPieceObjects()
        => Document.AllPieces().Where(p => SelectedPieces.Contains(p.Id));

    public PatternPiece? PrimaryPiece => SelectedPieceObjects().FirstOrDefault();

    // ---------------------------------------------------------------- meshes

    /// <summary>Simulation mesh of a garment, rebuilt only when its outlines, seams, particle distances or subdivision setting change.</summary>
    public GarmentMesh MeshFor(Garment garment)
    {
        string key = MeshKey(garment);
        if (_meshes.TryGetValue(garment.Id, out var cached) && cached.Key == key)
        {
            if (!ReferenceEquals(cached.Mesh.Garment, garment))
            {
                // Undo/redo swaps in a different Garment instance with identical geometry; keep the mesh, update the owner.
                cached = (key, new GarmentMesh { Garment = garment, Pieces = cached.Mesh.Pieces, Stitches = cached.Mesh.Stitches });
                _meshes[garment.Id] = cached;
            }
            return cached.Mesh;
        }
        var mesh = Mesher.Build(garment);
        _meshes[garment.Id] = (key, mesh);
        PrunePins(garment, mesh);
        return mesh;
    }

    /// <summary>Pins and brush selections only make sense on the mesh they were placed on; drop them when it is rebuilt.</summary>
    private void PrunePins(Garment garment, GarmentMesh mesh)
    {
        foreach (var pieceMesh in mesh.Pieces)
        {
            if (PinSelectionKey(pieceMesh.PieceId) is { } selectionKey && selectionKey != pieceMesh.Key)
            {
                PinSelection.Remove(pieceMesh.PieceId);
                _pinSelectionKeys.Remove(pieceMesh.PieceId);
            }
            var piece = garment.FindPiece(pieceMesh.PieceId);
            if (piece == null || piece.Pins.Count == 0)
                continue;
            if (piece.PinKey != pieceMesh.Key)
                piece.ClearPins();
            else
            {
                piece.Pins.RemoveWhere(index => index < 0 || index >= pieceMesh.VertexCount);
                if (piece.Pins.Count == 0)
                    piece.PinKey = null;
            }
        }
    }

    private static string MeshKey(Garment garment)
    {
        var hash = new HashCode();
        hash.Add(garment.ParticleDistance);
        hash.Add(garment.Subdivided);
        hash.Add(garment.Topology);
        foreach (var piece in garment.Pieces)
        {
            hash.Add(piece.Id);
            hash.Add(piece.ParticleDistance);
            foreach (var (loop, start) in piece.Loops())
                hash.Add(loop.Count);
            foreach (var point in piece.AllPoints())
            {
                hash.Add(point.Position);
                hash.Add(point.Curve);
            }
            foreach (var line in piece.InternalLines)
            {
                hash.Add(line.Id);
                foreach (var point in line.Points)
                {
                    hash.Add(point.Position);
                    hash.Add(point.Curve);
                }
            }
        }
        foreach (var seam in garment.Seams)
        {
            hash.Add(seam.A.PieceId);
            hash.Add(seam.A.Edge);
            hash.Add(seam.A.LineId);
            hash.Add(seam.B.PieceId);
            hash.Add(seam.B.Edge);
            hash.Add(seam.B.LineId);
            hash.Add(seam.Reversed);
        }
        return $"{garment.Pieces.Count}:{garment.Seams.Count}:{hash.ToHashCode()}";
    }

    // ---------------------------------------------------------------- files

    public void New()
    {
        FilePath = null;
        _meshes.Clear();
        ClearSelectionState();
        History.Reset(new Document());
        ActiveGarmentId = null;
        SelectionChanged?.Invoke();
    }

    public void Open(string path)
    {
        var document = GarmentFile.Load(path);
        FilePath = path;
        _meshes.Clear();
        ClearSelectionState();
        History.Reset(document);
        ActiveGarmentId = document.Garments.FirstOrDefault()?.Id;
        SelectionChanged?.Invoke();
    }

    public void Save(string path)
    {
        if (Document.Name == "Untitled" || FilePath == null)
        {
            string name = Path.GetFileName(path);
            if (name.EndsWith(GarmentFile.Extension, StringComparison.OrdinalIgnoreCase))
                name = name[..^GarmentFile.Extension.Length];
            else
                name = Path.GetFileNameWithoutExtension(name);
            Document.Name = name;
        }
        GarmentFile.Save(Document, path);
        FilePath = path;
        History.MarkSaved();
    }

    // ---------------------------------------------------------------- selection

    private void ClearSelectionState()
    {
        SelectedPieces.Clear();
        SelectedSeamId = null;
        SelectedPoint = null;
        SelectedInternalLine = null;
        SelectedLayerId = null;
        SelectedReferenceId = null;
        SelectedColliderId = null;
        PinSelection.Clear();
        _pinSelectionKeys.Clear();
    }

    public void ClearSelection()
    {
        ClearSelectionState();
        SelectionChanged?.Invoke();
    }

    public void SelectPiece(string pieceId, bool additive = false)
    {
        if (Document.FindPiece(pieceId) == null)
            return;
        SelectedSeamId = null;
        SelectedPoint = null;
        SelectedInternalLine = null;
        SelectedLayerId = null;
        SelectedReferenceId = null;
        SelectedColliderId = null;
        if (additive)
        {
            if (!SelectedPieces.Remove(pieceId))
                SelectedPieces.Add(pieceId);
        }
        else
        {
            SelectedPieces.Clear();
            SelectedPieces.Add(pieceId);
        }
        ActiveGarmentId = Document.GarmentOfPiece(pieceId)?.Id ?? ActiveGarmentId;
        SelectionChanged?.Invoke();
    }

    /// <summary>Makes a garment the one Simulate works on, without touching the selection.</summary>
    public void SetActiveGarment(string garmentId)
    {
        if (ActiveGarmentId == garmentId || Document.FindGarment(garmentId) == null)
            return;
        ActiveGarmentId = garmentId;
        SelectionChanged?.Invoke();
    }

    public void SelectSeam(string seamId)
    {
        ClearSelectionState();
        SelectedSeamId = seamId;
        var owner = Document.Garments.FirstOrDefault(g => g.Seams.Any(s => s.Id == seamId));
        ActiveGarmentId = owner?.Id ?? ActiveGarmentId;
        SelectionChanged?.Invoke();
    }

    /// <summary>Selects an internal line, highlighting the piece it belongs to.</summary>
    public void SelectInternalLine(string pieceId, string lineId)
    {
        var garment = Document.GarmentOfPiece(pieceId);
        if (garment?.FindPiece(pieceId)?.FindInternalLine(lineId) == null)
            return;
        ClearSelectionState();
        SelectedPieces.Add(pieceId);
        SelectedInternalLine = (pieceId, lineId);
        ActiveGarmentId = garment.Id;
        SelectionChanged?.Invoke();
    }

    public void SelectPoint(string pieceId, int index)
    {
        ClearSelectionState();
        SelectedPieces.Add(pieceId);
        SelectedPoint = (pieceId, index);
        ActiveGarmentId = Document.GarmentOfPiece(pieceId)?.Id ?? ActiveGarmentId;
        SelectionChanged?.Invoke();
    }

    /// <summary>Selects a reference image in the 2D view, clearing any piece or seam selection.</summary>
    public void SelectReference(string referenceId)
    {
        if (!Document.References.Any(r => r.Id == referenceId))
            return;
        ClearSelectionState();
        SelectedReferenceId = referenceId;
        SelectionChanged?.Invoke();
    }

    public void SelectCollider(string colliderId)
    {
        if (Document.FindCollider(colliderId) == null)
            return;
        ClearSelectionState();
        SelectedColliderId = colliderId;
        SelectionChanged?.Invoke();
    }

    // ---------------------------------------------------------------- pinning

    public void ClearPinSelection()
    {
        if (PinSelection.Count == 0 && _pinSelectionKeys.Count == 0)
            return;
        PinSelection.Clear();
        _pinSelectionKeys.Clear();
        SelectionChanged?.Invoke();
    }

    private string? CurrentMeshKey(string pieceId)
    {
        var garment = Document.GarmentOfPiece(pieceId);
        return garment == null ? null : MeshFor(garment).Find(pieceId)?.Key;
    }

    public void TogglePinVertex(string pieceId, int vertex)
    {
        if (vertex < 0 || Document.FindPiece(pieceId) == null || CurrentMeshKey(pieceId) is not { } key)
            return;
        if (!PinSelection.TryGetValue(pieceId, out var vertices))
            PinSelection[pieceId] = vertices = new HashSet<int>();
        _pinSelectionKeys[pieceId] = key;
        if (!vertices.Remove(vertex))
            vertices.Add(vertex);
        if (vertices.Count == 0)
        {
            PinSelection.Remove(pieceId);
            _pinSelectionKeys.Remove(pieceId);
        }
        SelectionChanged?.Invoke();
    }

    /// <summary>Adds (or replaces) the brush selection on one piece with mesh vertex indices.</summary>
    public void SelectPinVertices(string pieceId, IEnumerable<int> vertices, bool additive)
    {
        if (Document.FindPiece(pieceId) == null || CurrentMeshKey(pieceId) is not { } key)
            return;
        if (!additive)
        {
            PinSelection.Clear();
            _pinSelectionKeys.Clear();
        }
        if (!PinSelection.TryGetValue(pieceId, out var selected))
            PinSelection[pieceId] = selected = new HashSet<int>();
        _pinSelectionKeys[pieceId] = key;
        foreach (int vertex in vertices)
        {
            if (vertex >= 0)
                selected.Add(vertex);
        }
        if (selected.Count == 0)
        {
            PinSelection.Remove(pieceId);
            _pinSelectionKeys.Remove(pieceId);
        }
        SelectionChanged?.Invoke();
    }

    /// <summary>Relates every selected mesh vertex to the current mesh of its piece.</summary>
    private List<(string PieceId, string Key, int[] Vertices)> PinTargets()
    {
        var targets = new List<(string PieceId, string Key, int[] Vertices)>();
        foreach (var (pieceId, selection) in PinSelection.ToArray())
        {
            var garment = Document.GarmentOfPiece(pieceId);
            var mesh = garment == null ? null : MeshFor(garment).Find(pieceId);
            if (mesh == null || PinSelectionKey(pieceId) != mesh.Key)
            {
                PinSelection.Remove(pieceId);
                _pinSelectionKeys.Remove(pieceId);
                continue;
            }
            var vertices = selection.Where(index => index >= 0 && index < mesh.VertexCount).Distinct().OrderBy(i => i).ToArray();
            if (vertices.Length > 0)
                targets.Add((pieceId, mesh.Key, vertices));
        }
        return targets;
    }

    /// <summary>Pins every vertex chosen with the brush. Returns how many were pinned.</summary>
    public int PinSelectedVertices()
    {
        var targets = PinTargets();
        if (targets.Count == 0)
        {
            ClearPinSelection();
            return 0;
        }
        int count = targets.Sum(t => t.Vertices.Length);
        History.Execute(count == 1 ? Lang.T("Pin vertex") : Lang.F("Pin {0} vertices", count), doc =>
        {
            foreach (var (pieceId, key, vertices) in targets)
            {
                var piece = doc.FindPiece(pieceId);
                if (piece == null)
                    continue;
                if (piece.PinKey != key)
                    piece.ClearPins();
                piece.PinKey = key;
                foreach (int vertex in vertices)
                    piece.Pins.Add(vertex);
            }
        });
        PinSelection.Clear();
        SelectionChanged?.Invoke();
        return count;
    }

    /// <summary>Unpins every vertex chosen with the brush. Returns how many were unpinned.</summary>
    public int UnpinSelectedVertices()
    {
        var targets = PinTargets();
        int count = targets.Sum(t =>
        {
            var piece = Document.FindPiece(t.PieceId);
            return piece != null && piece.PinKey == t.Key ? t.Vertices.Count(piece.Pins.Contains) : 0;
        });
        if (count == 0)
        {
            ClearPinSelection();
            return 0;
        }
        History.Execute(count == 1 ? Lang.T("Unpin vertex") : Lang.F("Unpin {0} vertices", count), doc =>
        {
            foreach (var (pieceId, key, vertices) in targets)
            {
                var piece = doc.FindPiece(pieceId);
                if (piece == null)
                    continue;
                if (piece.PinKey != key)
                {
                    piece.ClearPins();
                    continue;
                }
                foreach (int vertex in vertices)
                    piece.Pins.Remove(vertex);
                if (piece.Pins.Count == 0)
                    piece.PinKey = null;
            }
        });
        PinSelection.Clear();
        SelectionChanged?.Invoke();
        return count;
    }

    /// <summary>Garments that Unpin All acts on: those with selected pieces, else the brushed ones, else the active one.</summary>
    public List<Garment> PinTargetGarments()
    {
        var targetIds = SelectedPieceObjects()
            .Select(p => Document.GarmentOfPiece(p.Id)?.Id)
            .OfType<string>()
            .ToHashSet();
        if (targetIds.Count == 0)
        {
            foreach (string pieceId in PinSelection.Keys)
            {
                if (Document.GarmentOfPiece(pieceId) is { } garment)
                    targetIds.Add(garment.Id);
            }
        }
        if (targetIds.Count == 0 && ActiveGarment is { } active)
            targetIds.Add(active.Id);
        return Document.Garments.Where(g => targetIds.Contains(g.Id)).ToList();
    }

    public int PinnedVertexCount(IEnumerable<Garment> garments)
        => garments.Sum(g => g.Pieces.Sum(p => p.Pins.Count));

    /// <summary>Removes every pin from the garments Unpin All acts on. Returns how many were removed.</summary>
    public int UnpinAll()
    {
        var garments = PinTargetGarments();
        var ids = garments.Select(g => g.Id).ToHashSet();
        int count = PinnedVertexCount(garments);
        if (count == 0)
            return 0;
        History.Execute(count == 1 ? Lang.T("Unpin vertex") : Lang.F("Unpin {0} vertices", count), doc =>
        {
            foreach (var garment in doc.Garments.Where(g => ids.Contains(g.Id)))
            {
                foreach (var piece in garment.Pieces)
                    piece.ClearPins();
            }
        });
        foreach (string pieceId in PinSelection.Keys.Where(id => Document.GarmentOfPiece(id) is { } g && ids.Contains(g.Id)).ToList())
        {
            PinSelection.Remove(pieceId);
            _pinSelectionKeys.Remove(pieceId);
        }
        SelectionChanged?.Invoke();
        return count;
    }

    /// <summary>Selects a row of the layers panel: a garment, a group (with everything inside) or a piece.</summary>
    public void SelectLayer(string id, bool additive = false)
    {
        if (Document.FindCollider(id) != null)
        {
            SelectCollider(id);
            return;
        }
        if (Document.FindPiece(id) != null)
        {
            SelectPiece(id, additive);
            return;
        }
        var garment = Document.FindGarment(id);
        if (garment != null)
        {
            ClearSelectionState();
            SelectedLayerId = id;
            ActiveGarmentId = id;
            foreach (var piece in garment.Pieces)
                SelectedPieces.Add(piece.Id);
            SelectionChanged?.Invoke();
            return;
        }
        foreach (var g in Document.Garments)
        {
            if (g.FindGroup(id) == null)
                continue;
            ClearSelectionState();
            SelectedLayerId = id;
            ActiveGarmentId = g.Id;
            foreach (var piece in g.Pieces.Where(p => p.GroupId != null && g.IsGroupWithin(p.GroupId, id)))
                SelectedPieces.Add(piece.Id);
            SelectionChanged?.Invoke();
            return;
        }
    }

    /// <summary>Drops selection entries that no longer exist (after undo, delete, open...).</summary>
    private void Sanitize()
    {
        bool changed = SelectedPieces.RemoveWhere(id => Document.FindPiece(id) == null) > 0;
        if (SelectedSeamId != null && !Document.Garments.Any(g => g.Seams.Any(s => s.Id == SelectedSeamId)))
        {
            SelectedSeamId = null;
            changed = true;
        }
        if (SelectedPoint is { } point)
        {
            var piece = Document.FindPiece(point.PieceId);
            if (piece == null || point.Index >= piece.PointCount)
            {
                SelectedPoint = null;
                changed = true;
            }
        }
        if (SelectedInternalLine is { } selectedLine
            && Document.FindPiece(selectedLine.PieceId)?.FindInternalLine(selectedLine.LineId) == null)
        {
            SelectedInternalLine = null;
            changed = true;
        }
        if (SelectedLayerId != null && Document.FindGarment(SelectedLayerId) == null
            && !Document.Garments.Any(g => g.FindGroup(SelectedLayerId) != null))
        {
            SelectedLayerId = null;
            changed = true;
        }
        if (SelectedReferenceId != null && !Document.References.Any(r => r.Id == SelectedReferenceId))
        {
            SelectedReferenceId = null;
            changed = true;
        }
        if (SelectedColliderId != null && Document.FindCollider(SelectedColliderId) == null)
        {
            SelectedColliderId = null;
            changed = true;
        }
        foreach (var form in Document.Colliders)
        {
            if (form.GarmentId != null && Document.FindGarment(form.GarmentId) == null)
            {
                form.GarmentId = null;
                changed = true;
            }
        }
        if (Document.FindGarment(ActiveGarmentId) == null)
        {
            ActiveGarmentId = Document.Garments.FirstOrDefault()?.Id;
            changed = true;
        }
        foreach (var id in _meshes.Keys.Where(id => Document.FindGarment(id) == null).ToList())
            _meshes.Remove(id);
        foreach (var garment in Document.Garments)
        {
            int before = garment.SymmetryLinks.Count;
            var linked = new HashSet<string>();
            garment.SymmetryLinks.RemoveAll(l =>
                l.SourceId == l.MirrorId
                || garment.FindPiece(l.SourceId) == null
                || garment.FindPiece(l.MirrorId) == null
                || !linked.Add(l.SourceId)
                || !linked.Add(l.MirrorId));
            if (garment.SymmetryLinks.Count > 0 && garment.SymmetryAxisX is null)
            {
                garment.SymmetryAxisX = 0;
                changed = true;
            }
            if (garment.SymmetryLinks.Count != before)
                changed = true;
        }
        foreach (string id in PinSelection.Keys.Where(id => Document.FindPiece(id) == null).ToList())
        {
            PinSelection.Remove(id);
            _pinSelectionKeys.Remove(id);
            changed = true;
        }
        if (changed)
            SelectionChanged?.Invoke();
    }

    // ---------------------------------------------------------------- garments and pieces

    public Garment AddGarment(string? name = null)
    {
        Garment? added = null;
        History.Execute(Lang.T("Add garment"), doc =>
        {
            added = new Garment { Name = doc.UniqueName(name ?? Lang.T("Garment")) };
            doc.Garments.Add(added);
        });
        SelectLayer(added!.Id);
        return added;
    }

    private static string CollisionShapeName(CollisionShape shape) => shape switch
    {
        CollisionShape.Capsule => Lang.T("Capsule"),
        CollisionShape.Box => Lang.T("Box"),
        _ => Lang.T("Sphere"),
    };

    private bool TryCollisionBounds(Garment garment, out Vector3 min, out Vector3 max)
    {
        min = new Vector3(float.MaxValue);
        max = new Vector3(float.MinValue);
        bool any = false;
        var mesh = MeshFor(garment);
        foreach (var pieceMesh in mesh.Pieces)
        {
            var piece = garment.FindPiece(pieceMesh.PieceId);
            if (piece == null)
                continue;
            foreach (var point in Mesher.CurrentPositions(piece, pieceMesh))
            {
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
                any = true;
            }
        }
        return any;
    }

    private static void FitCollisionForm(CollisionForm form, Vector3 min, Vector3 max, string garmentId)
    {
        const float clearance = 0.005f;
        var extent = max - min;
        form.Position = (min + max) * 0.5f;
        form.Rotation = Vector3.Zero;
        form.GarmentId = garmentId;
        switch (form.Shape)
        {
            case CollisionShape.Sphere:
                form.Size = new Vector3(MathF.Max(0.01f, MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) - 2 * clearance));
                break;
            case CollisionShape.Capsule:
                {
                    float diameter = MathF.Max(0.01f, MathF.Min(extent.X, extent.Z) - 2 * clearance);
                    float height = MathF.Max(diameter, extent.Y - 2 * clearance);
                    form.Size = new Vector3(diameter, height, diameter);
                    break;
                }
            default:
                form.Size = new Vector3(
                    MathF.Max(0.01f, extent.X - 2 * clearance),
                    MathF.Max(0.01f, extent.Y - 2 * clearance),
                    MathF.Max(0.01f, extent.Z - 2 * clearance));
                break;
        }
    }

    public CollisionForm AddCollisionForm(CollisionShape shape)
    {
        CollisionForm? added = null;
        var garment = ActiveGarment;
        Vector3 min = default, max = default;
        bool fitted = garment != null && TryCollisionBounds(garment, out min, out max);
        History.Execute(Lang.T("Add collision form"), doc =>
        {
            var form = new CollisionForm { Shape = shape, Name = doc.UniqueName(CollisionShapeName(shape)) };
            if (fitted)
                FitCollisionForm(form, min, max, garment!.Id);
            doc.Colliders.Add(form);
            added = form;
        });
        SelectCollider(added!.Id);
        return added;
    }

    public bool FitCollisionForm(string id)
    {
        var form = Document.FindCollider(id);
        var garment = ActiveGarment;
        if (form == null || garment == null || !TryCollisionBounds(garment, out var min, out var max))
            return false;
        History.Execute(Lang.T("Fit collision form"), doc =>
        {
            var target = doc.FindCollider(id);
            if (target != null)
                FitCollisionForm(target, min, max, garment.Id);
        });
        return true;
    }

    public void UpdateCollisionForm(string id, string name, Vector3 position, Vector3 rotation, Vector3 size,
        float friction, string? garmentId, bool visible, bool collides)
    {
        History.Execute(Lang.T("Edit collision form"), doc =>
        {
            var form = doc.FindCollider(id);
            if (form == null)
                return;
            string trimmed = name.Trim();
            if (trimmed.Length > 0)
                form.Name = trimmed;
            form.Position = position;
            form.Rotation = rotation;
            form.Size = new Vector3(
                Math.Clamp(size.X, 0.001f, 20f),
                Math.Clamp(size.Y, 0.001f, 20f),
                Math.Clamp(size.Z, 0.001f, 20f));
            form.Friction = Math.Clamp(friction, 0, 100);
            form.GarmentId = string.IsNullOrEmpty(garmentId) || doc.FindGarment(garmentId) == null ? null : garmentId;
            form.Visible = visible;
            form.Collides = collides;
        });
    }

    public void DeleteCollisionForm(string id)
        => History.Execute(Lang.T("Delete collision form"), doc => doc.Colliders.RemoveAll(c => c.Id == id));

    /// <param name="bodyHeight">Height of the current avatar in metres, so the pieces start at the right level.</param>
    public Garment AddTemplate(string template, float bodyHeight = Templates.ReferenceBodyHeight)
    {
        Garment? added = null;
        History.Execute(Lang.F("Add {0}", Lang.T(template)), doc =>
        {
            added = Templates.Create(template, doc, bodyHeight);
            doc.Garments.Add(added);
        });
        SelectLayer(added!.Id);
        return added;
    }

    /// <summary>Creates a piece from an outline given in pattern space (cm) and adds it to the active garment.</summary>
    /// <param name="mirror">Whether the new piece gets a linked mirrored copy as well.</param>
    public PatternPiece? AddPiece(IReadOnlyList<Vector2> outline, string baseName, bool mirror = false)
    {
        if (outline.Count < 3 || MathF.Abs(Outline.SignedArea(outline)) < 1f)
            return null;
        PatternPiece? piece = null;
        History.Execute(baseName switch { "Rectangle" => Lang.T("Add rectangle"), "Ellipse" => Lang.T("Add ellipse"), _ => Lang.T("Add piece") }, doc =>
        {
            var garment = doc.FindGarment(ActiveGarmentId);
            if (garment == null)
            {
                garment = new Garment { Name = doc.UniqueName(Lang.T("Garment")) };
                doc.Garments.Add(garment);
                ActiveGarmentId = garment.Id;
            }
            var min = outline.Aggregate(new Vector2(float.MaxValue), Vector2.Min);
            piece = new PatternPiece { Name = doc.UniqueName(Lang.T(baseName)), Origin = min };
            foreach (var p in outline)
                piece.Points.Add(new PatternPoint { Position = p - min });
            Outline.EnsureCounterClockwise(piece);
            var existing = garment.Pieces.FirstOrDefault();
            piece.MaterialId = existing?.MaterialId;
            if (existing != null)
                piece.Physics = existing.Physics.Clone();
            if (piece.MaterialId == null)
            {
                var material = new FabricMaterial { Name = doc.UniqueName(Lang.T("Fabric")) };
                doc.Materials.Add(material);
                piece.MaterialId = material.Id;
            }
            // New pieces start in front of the avatar at chest height.
            piece.Placement = new Placement { Position = new Vector3(0, 1.10f, 0.30f + 0.02f * garment.Pieces.Count) };
            garment.Pieces.Add(piece);
            if (mirror)
            {
                float axis = garment.SymmetryAxisX ?? 0;
                garment.SymmetryAxisX = axis;
                AddMirroredCopy(doc, garment, piece, axis);
            }
        });
        if (piece != null)
            SelectPiece(piece.Id);
        return piece;
    }

    /// <summary>
    /// Adds an open internal line in a piece's local centimetres. Returns null and a reason when the line is outside
    /// the cloth, crosses itself or crosses an existing internal line.
    /// </summary>
    public InternalLine? AddInternalLine(string pieceId, IReadOnlyList<PatternPoint> points, out string? problem)
    {
        problem = null;
        var garment = Document.GarmentOfPiece(pieceId);
        var piece = garment?.FindPiece(pieceId);
        if (garment == null || piece == null)
        {
            problem = Lang.T("Choose a piece to draw the internal line on.");
            return null;
        }
        if (points.Count < 2)
        {
            problem = Lang.T("Draw the internal line inside a piece.");
            return null;
        }
        for (int i = 0; i + 1 < points.Count; i++)
        {
            if (Vector2.Distance(points[i].Position, points[i + 1].Position) < 0.02f)
            {
                problem = Lang.T("The internal line has a segment that is too short.");
                return null;
            }
        }
        var lineShape = new InternalLine { Points = points.Select(p => p.Clone()).ToList() };
        var polyline = Outline.FlattenInternalLine(lineShape);
        var outer = Outline.Flatten(piece);
        var holes = Outline.FlattenHoles(piece);
        bool OnCloth(Vector2 p)
        {
            if (Outline.Contains(piece, p))
                return true;
            if (holes.Any(h => Outline.Contains(h, p)))
                return false;
            if (Outline.DistanceToPolyline(p, outer, true) <= 0.05f)
                return true;
            return holes.Any(h => Outline.DistanceToPolyline(p, h, true) <= 0.05f);
        }
        if (polyline.Count < 2 || polyline.Any(p => !OnCloth(p)))
        {
            problem = Lang.T("Draw the internal line inside the cloth of one piece.");
            return null;
        }
        for (int i = 0; i + 1 < polyline.Count; i++)
        {
            var mid = (polyline[i] + polyline[i + 1]) / 2;
            if (!OnCloth(mid))
            {
                problem = Lang.T("Draw the internal line inside the cloth of one piece.");
                return null;
            }
        }
        for (int i = 0; i < polyline.Count - 1; i++)
        {
            for (int j = i + 2; j < polyline.Count - 1; j++)
            {
                if (SegmentsCross(polyline[i], polyline[i + 1], polyline[j], polyline[j + 1]))
                {
                    problem = Lang.T("The internal line must not cross itself.");
                    return null;
                }
            }
            foreach (var existing in piece.InternalLines)
            {
                var other = Outline.FlattenInternalLine(existing);
                for (int j = 0; j + 1 < other.Count; j++)
                {
                    if (SegmentsCross(polyline[i], polyline[i + 1], other[j], other[j + 1]))
                    {
                        problem = Lang.T("Internal lines must not cross each other.");
                        return null;
                    }
                }
            }
        }
        InternalLine? line = null;
        History.Execute(Lang.T("Add internal line"), doc =>
        {
            var targetPiece = doc.FindPiece(pieceId);
            if (targetPiece == null)
                return;
            line = new InternalLine
            {
                Points = points.Select(p => p.Clone()).ToList(),
            };
            targetPiece.InternalLines.Add(line);
        });
        if (line != null)
            SelectInternalLine(pieceId, line.Id);
        return line;
    }

    public void DeleteInternalLine(string pieceId, string lineId)
    {
        var piece = Document.FindPiece(pieceId);
        if (piece?.FindInternalLine(lineId) == null)
            return;
        History.Execute(Lang.T("Delete internal line"), doc =>
        {
            var target = doc.FindPiece(pieceId);
            if (target == null)
                return;
            target.InternalLines.RemoveAll(l => l.Id == lineId);
            foreach (var garment in doc.Garments)
            {
                garment.Seams.RemoveAll(s =>
                    (s.A.PieceId == pieceId && s.A.LineId == lineId)
                    || (s.B.PieceId == pieceId && s.B.LineId == lineId));
            }
        });
        SelectedInternalLine = null;
        SelectionChanged?.Invoke();
    }

    public void DeleteSelection()
    {
        if (SelectedColliderId is { } colliderId)
        {
            DeleteCollisionForm(colliderId);
            return;
        }
        if (SelectedReferenceId != null)
        {
            string id = SelectedReferenceId;
            // Locked pictures must be unlocked before they can be removed.
            if (Document.References.FirstOrDefault(r => r.Id == id) is { Locked: true })
                return;
            History.Execute(Lang.T("Delete reference image"), doc => doc.References.RemoveAll(r => r.Id == id));
            return;
        }
        if (SelectedSeamId != null)
        {
            string id = SelectedSeamId;
            History.Execute(Lang.T("Delete seam"), doc =>
            {
                foreach (var g in doc.Garments)
                    g.Seams.RemoveAll(s => s.Id == id);
            });
            return;
        }
        if (SelectedInternalLine is { } selectedLine)
        {
            DeleteInternalLine(selectedLine.PieceId, selectedLine.LineId);
            return;
        }
        if (SelectedPoint is { } point)
        {
            DeletePoint(point.PieceId, point.Index);
            return;
        }
        if (SelectedLayerId != null)
        {
            DeleteLayer(SelectedLayerId);
            return;
        }
        if (SelectedPieces.Count == 0)
            return;
        var ids = SelectedPieces.ToHashSet();
        History.Execute(ids.Count == 1 ? Lang.T("Delete piece") : Lang.T("Delete pieces"), doc =>
        {
            foreach (var g in doc.Garments)
                RemovePieces(g, ids);
        });
    }

    private static void RemovePieces(Garment garment, HashSet<string> ids)
    {
        garment.Pieces.RemoveAll(p => ids.Contains(p.Id));
        garment.Seams.RemoveAll(s => ids.Contains(s.A.PieceId) || ids.Contains(s.B.PieceId));
        BreakLinks(garment, ids);
    }

    /// <summary>Deletes a garment, a group (its contents move to the parent) or a piece by id.</summary>
    public void DeleteLayer(string id)
    {
        if (Document.FindGarment(id) != null)
        {
            History.Execute(Lang.T("Delete garment"), doc => doc.Garments.RemoveAll(g => g.Id == id));
            return;
        }
        if (Document.FindPiece(id) != null)
        {
            History.Execute(Lang.T("Delete piece"), doc =>
            {
                foreach (var g in doc.Garments)
                    RemovePieces(g, new HashSet<string> { id });
            });
            return;
        }
        Ungroup(id);
    }

    public void Rename(string id, string name)
    {
        name = name.Trim();
        if (name.Length == 0)
            return;
        History.Execute(Lang.T("Rename"), doc =>
        {
            if (doc.FindGarment(id) is { } garment)
                garment.Name = name;
            else if (doc.FindPiece(id) is { } piece)
                piece.Name = name;
            else
            {
                foreach (var g in doc.Garments)
                {
                    if (g.FindGroup(id) is { } group)
                        group.Name = name;
                }
            }
        });
    }

    public void SetVisible(string id, bool visible)
    {
        History.Execute(visible ? Lang.T("Show") : Lang.T("Hide"), doc =>
        {
            if (doc.FindGarment(id) is { } garment)
                garment.Visible = visible;
            else if (doc.FindPiece(id) is { } piece)
                piece.Visible = visible;
            else
            {
                foreach (var g in doc.Garments)
                {
                    if (g.FindGroup(id) is { } group)
                        group.Visible = visible;
                }
            }
        });
    }

    /// <summary>Folding a row open or shut is view state, so it is not recorded as an undo step.</summary>
    public void SetExpanded(string id, bool expanded)
    {
        if (Document.FindGarment(id) is { } garment)
            garment.Expanded = expanded;
        foreach (var g in Document.Garments)
        {
            if (g.FindGroup(id) is { } group)
                group.Expanded = expanded;
        }
        History.NotifyLiveChange();
    }

    /// <summary>True when the piece and all layers above it are visible.</summary>
    public static bool IsEffectivelyVisible(Garment garment, PatternPiece piece)
    {
        if (!garment.Visible || !piece.Visible)
            return false;
        string? groupId = piece.GroupId;
        for (int guard = 0; groupId != null && guard < 64; guard++)
        {
            var group = garment.FindGroup(groupId);
            if (group == null)
                break;
            if (!group.Visible)
                return false;
            groupId = group.ParentId;
        }
        return true;
    }

    // ---------------------------------------------------------------- grouping

    public LayerGroup? AddGroup(string? garmentId = null)
    {
        LayerGroup? group = null;
        string? target = garmentId ?? ActiveGarment?.Id;
        if (target == null)
            return null;
        History.Execute(Lang.T("Add group"), doc =>
        {
            var garment = doc.FindGarment(target);
            if (garment == null)
                return;
            group = new LayerGroup { Name = doc.UniqueName(Lang.T("Group")) };
            garment.Groups.Add(group);
        });
        return group;
    }

    /// <summary>Puts the selected pieces (which must share a garment) into a new group.</summary>
    public LayerGroup? GroupSelection()
    {
        var ids = SelectedPieces.ToHashSet();
        if (ids.Count == 0)
            return null;
        var owner = Document.GarmentOfPiece(ids.First());
        if (owner == null || !ids.All(id => owner.FindPiece(id) != null))
            return null;
        LayerGroup? group = null;
        string ownerId = owner.Id;
        History.Execute(Lang.T("Group pieces"), doc =>
        {
            var garment = doc.FindGarment(ownerId)!;
            var members = garment.Pieces.Where(p => ids.Contains(p.Id)).ToList();
            // If everything selected already shares a parent group, nest the new group inside it.
            var parents = members.Select(p => p.GroupId).Distinct().ToList();
            group = new LayerGroup { Name = doc.UniqueName(Lang.T("Group")), ParentId = parents.Count == 1 ? parents[0] : null };
            garment.Groups.Add(group);
            foreach (var piece in members)
                piece.GroupId = group.Id;
        });
        return group;
    }

    /// <summary>Removes a group; its pieces and sub-groups move up to the group's parent.</summary>
    public void Ungroup(string groupId)
    {
        if (!Document.Garments.Any(g => g.FindGroup(groupId) != null))
            return;
        History.Execute(Lang.T("Ungroup"), doc =>
        {
            foreach (var garment in doc.Garments)
            {
                var group = garment.FindGroup(groupId);
                if (group == null)
                    continue;
                foreach (var piece in garment.Pieces.Where(p => p.GroupId == groupId))
                    piece.GroupId = group.ParentId;
                foreach (var child in garment.Groups.Where(g => g.ParentId == groupId))
                    child.ParentId = group.ParentId;
                garment.Groups.Remove(group);
            }
        });
    }

    /// <summary>Moves a piece or group into a group of the same garment, or to the garment's top level when null.</summary>
    public void MoveToGroup(string id, string? groupId) => MoveLayers(new[] { id }, null, groupId);

    /// <summary>Moves one piece or group; see <see cref="MoveLayers"/>.</summary>
    public void MoveLayer(string id, string? garmentId, string? groupId, string? beforeId = null)
        => MoveLayers(new[] { id }, garmentId, groupId, beforeId);

    /// <summary>
    /// The layers that go along when <paramref name="id"/> is dragged or moved from its menu: every selected piece
    /// when it is one of several, otherwise just itself. <paramref name="id"/> comes first.
    /// </summary>
    public List<string> LayersToMove(string id)
        => SelectedLayerId == null && SelectedPieces.Count > 1 && SelectedPieces.Contains(id)
            ? SelectedPieces.Prepend(id).Distinct().ToList()
            : new List<string> { id };

    /// <summary>
    /// Moves pieces and groups, from any garments, into a group or to the top level of a garment (the first layer's
    /// own garment when neither is given), as one undo step. They are placed just before <paramref name="beforeId"/>
    /// when that is one of the destination's children, otherwise after them all, in the order the layers panel showed
    /// them. A group brings its pieces and sub-groups along. Seams between pieces that move together come along; seams
    /// to pieces left behind are dropped. The destination garment becomes the active one.
    /// </summary>
    public void MoveLayers(IReadOnlyList<string> ids, string? garmentId, string? groupId, string? beforeId = null)
    {
        var doc = Document;
        Garment? OwnerOf(string id) => doc.Garments.FirstOrDefault(g => g.FindPiece(id) != null || g.FindGroup(id) != null);
        var requested = ids.Where(id => OwnerOf(id) != null).ToHashSet();
        if (requested.Count == 0)
            return;

        // The group's owner wins over the garment id, so callers only need to pass the group they dropped onto.
        var target = groupId != null
            ? doc.Garments.FirstOrDefault(g => g.FindGroup(groupId) != null)
            : garmentId != null ? doc.FindGarment(garmentId) : OwnerOf(ids.First(requested.Contains));
        if (target == null)
            return;
        if (groupId != null && requested.Any(id => target.FindGroup(id) != null && target.IsGroupWithin(groupId, id)))
            return; // a group cannot go inside itself

        // Layers inside a group that moves too go along with it rather than on their own.
        var moving = new List<string>();
        foreach (var garment in doc.Garments)
        {
            foreach (string id in garment.LayerTree())
            {
                if (requested.Contains(id) && ParentOfLayer(garment, id, out var parent)
                    && !requested.Any(other => other != id && garment.FindGroup(other) != null && garment.IsGroupWithin(parent, other)))
                    moving.Add(id);
            }
        }
        var movingSet = moving.ToHashSet();

        // Only a sibling in the destination can mark the spot. When it is moving itself, the spot is the next sibling
        // that stays, or the end.
        var siblings = target.OrderedLayerIds().Where(l => ParentOfLayer(target, l, out var p) && p == groupId).ToList();
        int at = beforeId != null ? siblings.IndexOf(beforeId) : -1;
        beforeId = at < 0 ? null : siblings.Skip(at).FirstOrDefault(l => !movingSet.Contains(l));

        // Nothing to do when the layers already sit together right there.
        if (moving.All(siblings.Contains))
        {
            var result = siblings.Where(l => !movingSet.Contains(l)).ToList();
            result.InsertRange(beforeId != null ? result.IndexOf(beforeId) : result.Count, moving);
            if (result.SequenceEqual(siblings))
                return;
        }

        string targetId = target.Id;
        History.Execute(Lang.T("Move layer"), d =>
        {
            var to = d.FindGarment(targetId)!;
            var orders = d.Garments.ToDictionary(g => g.Id, g => g.OrderedLayerIds());
            var touched = new HashSet<Garment> { to };
            var movedPieces = new HashSet<string>();
            var changedGarment = new HashSet<string>();
            foreach (string id in moving)
            {
                var from = d.Garments.FirstOrDefault(g => g.FindPiece(id) != null || g.FindGroup(id) != null);
                if (from == null)
                    continue;
                touched.Add(from);
                if (from.FindPiece(id) is { } piece)
                {
                    if (from != to)
                    {
                        from.Pieces.Remove(piece);
                        to.Pieces.Add(piece);
                        movedPieces.Add(piece.Id);
                        changedGarment.Add(piece.Id);
                    }
                    piece.GroupId = groupId;
                    continue;
                }
                if (from != to)
                {
                    foreach (var inner in from.Pieces.Where(p => p.GroupId != null && from.IsGroupWithin(p.GroupId, id)).ToList())
                    {
                        from.Pieces.Remove(inner);
                        to.Pieces.Add(inner);
                        movedPieces.Add(inner.Id);
                        changedGarment.Add(inner.Id);
                    }
                    var groups = from.Groups.Where(g => from.IsGroupWithin(g.Id, id)).ToList();
                    foreach (var moved in groups)
                        from.Groups.Remove(moved);
                    foreach (var moved in groups)
                    {
                        to.Groups.Add(moved);
                        changedGarment.Add(moved.Id);
                    }
                }
                if (to.FindGroup(id) is { } group)
                    group.ParentId = groupId;
            }

            foreach (var from in touched.Where(g => g != to))
            {
                var seams = from.Seams.Where(s => movedPieces.Contains(s.A.PieceId) && movedPieces.Contains(s.B.PieceId)).ToList();
                from.Seams.RemoveAll(s => movedPieces.Contains(s.A.PieceId) || movedPieces.Contains(s.B.PieceId));
                to.Seams.AddRange(seams);
            }

            // Place the layers together before beforeId (or last); what came along with a group keeps its order inside it.
            var order = orders[to.Id].Where(l => !movingSet.Contains(l)).ToList();
            int index = beforeId != null ? order.IndexOf(beforeId) : -1;
            order.InsertRange(index < 0 ? order.Count : index, moving);
            order.AddRange(d.Garments.Where(g => g != to).SelectMany(g => orders[g.Id])
                .Where(l => changedGarment.Contains(l) && !movingSet.Contains(l)));
            orders[to.Id] = order;
            foreach (var g in touched)
                g.LayerOrder = orders[g.Id].Where(l => g.FindGroup(l) != null || g.FindPiece(l) != null).ToList();

            // Make the result visible: open the destination garment and the group that received the layers.
            to.Expanded = true;
            if (groupId != null && to.FindGroup(groupId) is { } parent)
                parent.Expanded = true;
            ActiveGarmentId = to.Id;
        });
    }

    /// <summary>The group a piece or group sits in (null at the top level); false when it is not in the garment.</summary>
    private static bool ParentOfLayer(Garment garment, string id, out string? parentId)
    {
        if (garment.FindPiece(id) is { } piece)
        {
            parentId = piece.GroupId;
            return true;
        }
        parentId = garment.FindGroup(id)?.ParentId;
        return garment.FindGroup(id) != null;
    }

    // ---------------------------------------------------------------- piece editing

    public void DuplicateSelection()
    {
        var ids = SelectedPieces.ToList();
        if (ids.Count == 0)
            return;
        var created = new List<string>();
        History.Execute(Lang.T("Duplicate"), doc =>
        {
            foreach (var garment in doc.Garments)
            {
                foreach (var source in garment.Pieces.Where(p => ids.Contains(p.Id)).ToList())
                {
                    var copy = source.Clone();
                    copy.Id = Document.NewId();
                    copy.Name = doc.UniqueName(source.Name);
                    var (min, max) = Outline.Bounds(source);
                    copy.Origin += new Vector2(max.X - min.X + 8, 0);
                    copy.Placement.Position += new Vector3(0, 0, 0.03f);
                    copy.ClearDrape();
                    garment.Pieces.Add(copy);
                    created.Add(copy.Id);
                }
            }
        });
        SelectedPieces.Clear();
        foreach (var id in created)
            SelectedPieces.Add(id);
        SelectionChanged?.Invoke();
    }

    /// <summary>Mirrors the selected pieces left-to-right. Seams stay attached to the same edges.</summary>
    /// <summary>
    /// Turns the selected pieces' normals to face the other side of the cloth, as one undo step. Each piece is
    /// flipped from its own state, so a selection with mixed directions stays mixed. The drape is kept.
    /// </summary>
    public void InvertNormals()
    {
        var ids = SelectedPieces.ToHashSet();
        if (ids.Count == 0)
            return;
        History.Execute(ids.Count == 1 ? Lang.T("Invert normals") : Lang.F("Invert normals of {0} pieces", ids.Count), doc =>
        {
            foreach (var piece in doc.AllPieces().Where(p => ids.Contains(p.Id)))
                piece.FlipNormals = !piece.FlipNormals;
        });
    }

    /// <summary>
    /// What Cut Hole would do with the current selection: the piece to cut and the pieces whose shapes the holes take,
    /// or why it cannot. The piece to cut is the one the others all lie inside.
    /// </summary>
    public (PatternPiece Target, List<PatternPiece> Cutters)? PlanCutHole(out string? problem)
    {
        var selected = SelectedPieceObjects().Where(p => p.Points.Count >= 3).ToList();
        problem = null;
        if (selected.Count < 2)
        {
            problem = Lang.T("Select two overlapping pieces to cut a hole: the piece to cut, and a piece inside it in the shape of the hole.");
            return null;
        }
        // Outlines in the target's own coordinates.
        static List<Vector2> Shape(PatternPiece piece, PatternPiece target)
            => Outline.Flatten(piece).Select(p => p + piece.Origin - target.Origin).ToList();
        foreach (var target in selected)
        {
            var cutters = selected.Where(p => p != target).ToList();
            var outer = Outline.Flatten(target);
            var holes = Outline.FlattenHoles(target);
            bool Fits(List<Vector2> shape)
                => shape.All(p => Outline.Contains(outer, p) && !holes.Any(h => Outline.Contains(h, p)))
                   && !Outline.Crosses(shape, outer)
                   && !holes.Any(h => Outline.Crosses(shape, h) || Outline.Contains(shape, h[0]));
            var shapes = cutters.Select(c => Shape(c, target)).ToList();
            if (!shapes.All(Fits))
                continue;
            for (int i = 0; i < shapes.Count; i++)
            {
                for (int j = i + 1; j < shapes.Count; j++)
                {
                    if (Outline.Crosses(shapes[i], shapes[j]) || Outline.Contains(shapes[i], shapes[j][0]) || Outline.Contains(shapes[j], shapes[i][0]))
                    {
                        problem = Lang.T("The pieces that cut holes must not overlap each other.");
                        return null;
                    }
                }
            }
            return (target, cutters);
        }
        problem = Lang.T("To cut a hole, one selected piece must lie entirely inside the other, clear of its edges and of any hole it already has.");
        return null;
    }

    /// <summary>
    /// Cuts a hole in the selected piece that the other selected pieces lie inside, in the shape of each of them, as
    /// one undo step. What is cut out becomes a new piece of the same fabric: laid out beside the cut piece in 2D,
    /// and in 3D placed just behind the hole (draped like it, when the cut piece is draped), ready to be sewn in as a
    /// pocket or facing. The pieces that gave the holes their shapes stay as they are. Returns the new pieces, which
    /// become the selection; nothing is cut when <see cref="PlanCutHole"/> finds a problem.
    /// </summary>
    public List<PatternPiece> CutHole()
    {
        var created = new List<PatternPiece>();
        if (PlanCutHole(out _) is not { } plan)
            return created;
        var (plannedTarget, plannedCutters) = plan;
        string targetId = plannedTarget.Id;
        var cutterIds = plannedCutters.Select(c => c.Id).ToList();
        var garmentBefore = Document.GarmentOfPiece(targetId)!;
        // The draped shape before the cut, to drape what is left of the piece and the cut-outs the same way.
        var oldMesh = MeshFor(garmentBefore).Find(targetId);
        bool draped = oldMesh != null && plannedTarget.Drape != null && plannedTarget.DrapeKey == oldMesh.Key;
        var oldPositions = draped ? Mesher.CurrentPositions(plannedTarget, oldMesh!) : null;

        History.Execute(cutterIds.Count == 1 ? Lang.T("Cut hole") : Lang.F("Cut {0} holes", cutterIds.Count), doc =>
        {
            var garment = doc.GarmentOfPiece(targetId)!;
            BreakLinks(garment, new[] { targetId });
            var target = garment.FindPiece(targetId)!;
            target.InternalLines.Clear();
            garment.Seams.RemoveAll(s =>
                (s.A.PieceId == targetId && s.A.IsLine) || (s.B.PieceId == targetId && s.B.IsLine));
            var offsets = new Dictionary<string, Vector2>();
            foreach (var cutterId in cutterIds)
            {
                var cutter = doc.FindPiece(cutterId)!;
                var shift = cutter.Origin - target.Origin;
                var hole = Outline.Reversed(cutter.Points.Select(p => new PatternPoint
                {
                    Position = p.Position + shift,
                    Curve = p.Curve + shift,
                }).ToList());
                if (Outline.SignedArea(hole.Select(p => p.Position).ToList()) > 0)
                    hole = Outline.Reversed(hole);
                target.Holes.Add(hole);

                var piece = new PatternPiece
                {
                    Name = doc.UniqueName(Lang.F("{0} cut-out", target.Name)),
                    GroupId = target.GroupId,
                    Points = cutter.Points.Select(p => p.Clone()).ToList(),
                    Physics = target.Physics.Clone(),
                    MaterialId = target.MaterialId,
                    ParticleDistance = target.ParticleDistance,
                    FlipNormals = target.FlipNormals,
                };
                Outline.EnsureCounterClockwise(piece);
                // Beside the cut piece in the pattern, level with its hole, in the first gap to the right that is
                // wide enough.
                var (cutMin, cutMax) = Outline.Bounds(piece);
                var size = cutMax - cutMin;
                float x = target.Origin.X + Outline.Bounds(target).Max.X + 8, y = cutter.Origin.Y + cutMin.Y;
                for (bool moved = true; moved;)
                {
                    moved = false;
                    foreach (var other in doc.AllPieces().Where(p => p.Points.Count >= 3))
                    {
                        var (lo, hi) = Outline.Bounds(other);
                        lo += other.Origin;
                        hi += other.Origin;
                        if (x < hi.X + 4 && x + size.X > lo.X - 4 && y < hi.Y + 4 && y + size.Y > lo.Y - 4)
                        {
                            x = hi.X + 8;
                            moved = true;
                        }
                    }
                }
                piece.Origin = new Vector2(x - cutMin.X, cutter.Origin.Y);
                offsets[piece.Id] = shift;

                // In 3D, where the hole is, a centimetre behind the cloth and following its wrap.
                var (targetMin, targetMax) = Outline.Bounds(target);
                var (position, rotation) = Mesher.ArrangedFrame(target, (cutMin + cutMax) / 2 + shift);
                piece.Placement = new Placement
                {
                    Position = position - Vector3.TransformNormal(Vector3.UnitZ, rotation) * 0.01f,
                    Rotation = ToEuler(rotation),
                    Curvature = target.Placement.Curvature * (cutMax.X - cutMin.X) / MathF.Max(targetMax.X - targetMin.X, 1e-3f),
                };
                garment.Pieces.Insert(garment.Pieces.IndexOf(target) + 1 + created.Count, piece);
                created.Add(piece);
            }

            if (oldMesh == null || oldPositions == null)
                return;
            var mesh = Mesher.Build(garment);
            var normals = Mesher.ComputeNormals(oldPositions, oldMesh.Triangles);
            var sampler = new SurfaceSampler(oldMesh, oldPositions, normals);
            void Drape(PatternPiece piece, Vector2 shift, float behind)
            {
                if (mesh.Find(piece.Id) is not { } pieceMesh)
                    return;
                var drape = new float[pieceMesh.VertexCount * 3];
                for (int i = 0; i < pieceMesh.VertexCount; i++)
                {
                    var (p, n) = sampler.At(pieceMesh.Points[i] + shift);
                    p -= n * behind;
                    drape[3 * i] = p.X;
                    drape[3 * i + 1] = p.Y;
                    drape[3 * i + 2] = p.Z;
                }
                piece.Drape = drape;
                piece.DrapeKey = pieceMesh.Key;
            }
            Drape(target, Vector2.Zero, 0);
            foreach (var piece in created)
                Drape(piece, offsets[piece.Id], 0.01f);
        });
        SelectedPieces.Clear();
        SelectedPoint = null;
        SelectedSeamId = null;
        foreach (var piece in created)
            SelectedPieces.Add(piece.Id);
        SelectionChanged?.Invoke();
        return created;
    }

    /// <summary>
    /// What Inset Band would do with <paramref name="edges"/> at <paramref name="width"/> centimetres: the plan for
    /// each piece they belong to, and why it cannot be done (null when it can). Plans that do not work are still
    /// returned, so their shapes can be drawn.
    /// </summary>
    public List<(PatternPiece Piece, Inset.Result Result)> PlanInsetBand(IEnumerable<EdgeRef> edges, float width, out string? problem)
    {
        problem = null;
        var plans = new List<(PatternPiece, Inset.Result)>();
        foreach (var group in edges.GroupBy(e => e.PieceId))
        {
            if (Document.FindPiece(group.Key) is not { } piece)
                continue;
            var result = Inset.Plan(piece, group.Select(e => e.Edge).Distinct().ToList(), width, out var why);
            problem ??= why;
            if (result != null)
                plans.Add((piece, result));
        }
        if (plans.Count == 0)
            problem ??= Lang.T("Click the edges to cut a band from.");
        return plans;
    }

    /// <summary>
    /// Cuts a band <paramref name="width"/> centimetres wide off each piece along the chosen edges, as one undo step
    /// (see <see cref="Inset"/>). Each band becomes a new piece of the same fabric, left where it was cut in the
    /// pattern and in 3D, and sewn to the piece along the cut. Seams on the chosen edges move to the band; a seam on
    /// an edge the cut meets is split in two, inserting a point on the edge it is sewn to where that one was not cut
    /// at the same place, so the band and the piece both stay sewn. Draped pieces stay draped. Returns the bands,
    /// which become the selection; nothing changes when <see cref="PlanInsetBand"/> finds a problem.
    /// </summary>
    public List<PatternPiece> InsetBand(IReadOnlyCollection<EdgeRef> edges, float width)
    {
        var created = new List<PatternPiece>();
        PlanInsetBand(edges, width, out var problem);
        if (problem != null)
            return created;
        var chosen = edges.GroupBy(e => e.PieceId).ToDictionary(g => g.Key, g => g.Select(e => e.Edge).Distinct().ToList());
        var garmentIds = chosen.Keys.Select(id => Document.GarmentOfPiece(id)!.Id).Distinct().ToList();
        // The draped shape of every piece of those garments before the cut, to drape what changes the same way.
        var before = new Dictionary<string, (PieceMesh Mesh, Vector3[] Positions)>();
        foreach (var garmentId in garmentIds)
        {
            var garment = Document.FindGarment(garmentId)!;
            var mesh = MeshFor(garment);
            foreach (var piece in garment.Pieces)
            {
                if (mesh.Find(piece.Id) is { } pieceMesh && piece.Drape != null && piece.DrapeKey == pieceMesh.Key)
                    before[piece.Id] = (pieceMesh, Mesher.CurrentPositions(piece, pieceMesh));
            }
        }

        History.Execute(Lang.T("Inset band"), doc =>
        {
            foreach (var garmentId in garmentIds)
            {
                var garment = doc.FindGarment(garmentId)!;
                BreakLinks(garment, chosen.Keys);
                CutBands(doc, garment, chosen, width, before, created);
            }
        });
        SelectedPieces.Clear();
        SelectedPoint = null;
        SelectedSeamId = null;
        foreach (var piece in created)
            SelectedPieces.Add(piece.Id);
        SelectionChanged?.Invoke();
        return created;
    }

    /// <summary>Part of an edge as it was before Inset Band: the edge now starting at <see cref="Start"/>, covering fractions F0 to F1 of the old one.</summary>
    private sealed record EdgePart(PatternPiece Piece, PatternPoint Start, float F0, float F1);

    private static void CutBands(Document doc, Garment garment, Dictionary<string, List<int>> chosen, float width,
        Dictionary<string, (PieceMesh Mesh, Vector3[] Positions)> before, List<PatternPiece> created)
    {
        // Every edge as it is now, so seams can be followed to wherever their edges go.
        var parts = new Dictionary<(string, int), List<EdgePart>>();
        var lengths = new Dictionary<(string, int), float>();
        foreach (var piece in garment.Pieces)
        {
            for (int e = 0; e < piece.EdgeCount; e++)
            {
                parts[(piece.Id, e)] = new List<EdgePart> { new(piece, piece.PointAt(e), 0, 1) };
                lengths[(piece.Id, e)] = Outline.EdgeLength(piece, e);
            }
        }

        var source = new Dictionary<string, string>();   // band → the piece it was cut from
        var cuts = new List<(EdgePart Base, EdgePart Band)>();
        foreach (var piece in garment.Pieces.ToList())
        {
            if (!chosen.TryGetValue(piece.Id, out var pieceEdges) || Inset.Plan(piece, pieceEdges, width, out _) is not { } result)
                continue;
            var old = piece.Clone();
            piece.Points = result.Points;
            piece.Holes = result.Holes;
            piece.InternalLines.Clear();
            Place(old, piece);
            var bands = new List<PatternPiece>();
            foreach (var shape in result.Bands)
            {
                var band = new PatternPiece
                {
                    Name = doc.UniqueName(Lang.F("{0} band", old.Name)),
                    GroupId = piece.GroupId,
                    Origin = piece.Origin,
                    Points = shape.Outline,
                    Holes = shape.Holes,
                    Physics = piece.Physics.Clone(),
                    MaterialId = piece.MaterialId,
                    ParticleDistance = piece.ParticleDistance,
                    Uv = piece.Uv.Clone(),
                    FlipNormals = piece.FlipNormals,
                };
                Place(old, band);
                garment.Pieces.Insert(garment.Pieces.IndexOf(piece) + 1 + bands.Count, band);
                int listed = garment.LayerOrder.IndexOf(piece.Id);
                if (listed >= 0)
                    garment.LayerOrder.Insert(listed + 1 + bands.Count, band.Id);
                bands.Add(band);
                created.Add(band);
                source[band.Id] = piece.Id;
            }
            PatternPiece Owner(int owner) => owner < 0 ? piece : bands[owner];
            foreach (var (edge, list) in result.Edges)
                parts[(piece.Id, edge)] = list.Select(p => new EdgePart(Owner(p.Owner), p.Start, p.F0, p.F1)).ToList();
            cuts.AddRange(result.Cuts.Select(c => (new EdgePart(piece, c.Base, 0, 1), new EdgePart(bands[c.Band], c.BandStart, 0, 1))));
        }

        // Seams follow their edges. Where one side of a seam is now in several parts, the other side is split to
        // match (unless it already was, at nearly the same place) and each pair of parts is sewn. Seams that use an
        // internal line of a piece the band was cut from cannot be followed and are dropped.
        var affected = chosen.Keys.ToHashSet();
        var seams = new List<Seam>();
        var sewn = new List<(EdgePart A, EdgePart B, bool Reversed, string Id)>();
        foreach (var seam in garment.Seams)
        {
            if ((seam.A.IsLine || seam.B.IsLine)
                && (affected.Contains(seam.A.PieceId) || affected.Contains(seam.B.PieceId)))
                continue;
            if (!parts.TryGetValue((seam.A.PieceId, seam.A.Edge), out var a) || !parts.TryGetValue((seam.B.PieceId, seam.B.Edge), out var b) || ReferenceEquals(a, b))
            {
                seams.Add(seam);
                continue;
            }
            // Sewn start-to-end, a fraction f along A meets 1 - f along B; sewn start-to-start, f meets f.
            float Across(float f) => seam.Reversed ? f : 1 - f;
            float tolerance = 0.5f / MathF.Max(lengths[(seam.A.PieceId, seam.A.Edge)], 1e-3f);
            var breaksA = a.Skip(1).Select(p => p.F0).ToList();
            var breaksB = b.Skip(1).Select(p => Across(p.F0)).ToList();
            foreach (float f in breaksA.Where(f => !breaksB.Any(g => MathF.Abs(f - g) <= tolerance)))
                SplitPart(b, Across(f));
            foreach (float g in breaksB.Where(g => !breaksA.Any(f => MathF.Abs(f - g) <= tolerance)))
                SplitPart(a, g);
            var other = seam.Reversed ? b : Enumerable.Reverse(b).ToList();
            for (int i = 0; i < Math.Min(a.Count, other.Count); i++)
                sewn.Add((a[i], other[i], seam.Reversed, i == 0 ? seam.Id : Document.NewId()));
        }
        // Numbers are read off only now, after every point has been inserted.
        foreach (var (a, b, reversed, id) in sewn)
            seams.Add(new Seam { Id = id, A = new EdgeRef(a.Piece.Id, EdgeNumber(a)), B = new EdgeRef(b.Piece.Id, EdgeNumber(b)), Reversed = reversed });
        foreach (var (cutBase, cutBand) in cuts)
            seams.Add(new Seam { A = new EdgeRef(cutBase.Piece.Id, EdgeNumber(cutBase)), B = new EdgeRef(cutBand.Piece.Id, EdgeNumber(cutBand)) });
        garment.Seams = seams;

        // Drape every piece whose mesh changed as it was: a band like the piece it was cut from.
        if (before.Count == 0)
            return;
        var mesh = Mesher.Build(garment);
        var samplers = new Dictionary<string, SurfaceSampler>();
        foreach (var piece in garment.Pieces)
        {
            string from = source.GetValueOrDefault(piece.Id, piece.Id);
            if (mesh.Find(piece.Id) is not { } pieceMesh || !before.TryGetValue(from, out var old))
                continue;
            if (from == piece.Id && old.Mesh.Key == pieceMesh.Key)
                continue;
            if (!samplers.TryGetValue(from, out var sampler))
                samplers[from] = sampler = new SurfaceSampler(old.Mesh, old.Positions, Mesher.ComputeNormals(old.Positions, old.Mesh.Triangles));
            var drape = new float[pieceMesh.VertexCount * 3];
            for (int i = 0; i < pieceMesh.VertexCount; i++)
            {
                var (p, _) = sampler.At(pieceMesh.Points[i]);
                drape[3 * i] = p.X;
                drape[3 * i + 1] = p.Y;
                drape[3 * i + 2] = p.Z;
            }
            piece.Drape = drape;
            piece.DrapeKey = pieceMesh.Key;
        }
    }

    /// <summary>
    /// Splits every visible piece the line from <paramref name="start"/> to <paramref name="end"/> divides, in pattern
    /// coordinates, as one undo step. Each piece becomes two or more pieces of the same fabric, group and placement;
    /// draped pieces stay draped. Seams on edges the cut did not divide stay sewn; a seam on an edge that was divided
    /// is dropped, since its edge is no longer one edge. The resulting pieces become the selection.
    /// </summary>
    public CutOutcome CutPieces(Vector2 start, Vector2 end)
    {
        var plans = new Dictionary<string, (PatternPiece Piece, Garment Garment, Cut.Result Result)>();
        string? problem = null;
        foreach (var garment in Document.Garments)
        {
            foreach (var piece in garment.Pieces)
            {
                if (piece.Points.Count < 3 || !IsEffectivelyVisible(garment, piece))
                    continue;
                var planned = Cut.Plan(piece, start - piece.Origin, end - piece.Origin, out var why);
                if (planned != null)
                    plans[piece.Id] = (piece, garment, planned);
                else
                    problem ??= why;
            }
        }
        if (plans.Count == 0)
            return new CutOutcome(new List<PatternPiece>(), 0, problem ?? Lang.T("Draw the cut line across a piece."));
        return ApplyCuts(plans, plans.Count == 1 ? Lang.T("Cut piece") : Lang.T("Cut pieces"));
    }

    /// <summary>
    /// Tears one piece along a stroke drawn on its simulated surface. The 3D stroke is mapped back to the piece's
    /// pattern coordinates, extended to the outline where it stops short, and applied like a freehand 2D cut. Pieces
    /// the tear separates become new pattern pieces; a stroke that does not separate anything changes nothing.
    /// </summary>
    public CutOutcome RipPiece(string pieceId, IReadOnlyList<Vector3> stroke)
    {
        var garment = Document.GarmentOfPiece(pieceId);
        var piece = garment?.FindPiece(pieceId);
        if (garment == null || piece == null || piece.Points.Count < 3)
            return new CutOutcome(new List<PatternPiece>(), 0, Lang.T("Drag across a piece of cloth to rip it."));
        var mesh = MeshFor(garment).Find(pieceId);
        if (mesh == null)
            return new CutOutcome(new List<PatternPiece>(), 0, Lang.T("Drag across a piece of cloth to rip it."));
        var positions = Mesher.CurrentPositions(piece, mesh);

        var path = new List<Vector2>();
        foreach (var at in stroke)
        {
            if (!ClosestPatternPoint(mesh, positions, at, out var local, out float distance) || distance > 0.25f)
                continue;
            if (path.Count == 0 || Vector2.DistanceSquared(path[^1], local) > 0.01f)
                path.Add(local);
        }
        if (path.Count < 2)
            return new CutOutcome(new List<PatternPiece>(), 0, Lang.T("Drag across a piece of cloth to rip it."));
        float travelled = 0;
        for (int i = 1; i < path.Count; i++)
            travelled += Vector2.Distance(path[i - 1], path[i]);
        if (travelled < 0.5f)
            return new CutOutcome(new List<PatternPiece>(), 0, Lang.T("Drag across a piece of cloth to rip it."));

        // A tear runs to the outline even when the pointer stopped on the cloth, so it can separate the piece.
        if (ExtendToOuterBoundary(piece, path[0], path[0] - path[1]) is { } first && Vector2.Distance(first, path[0]) > 0.05f)
            path.Insert(0, first);
        if (ExtendToOuterBoundary(piece, path[^1], path[^1] - path[^2]) is { } last && Vector2.Distance(last, path[^1]) > 0.05f)
            path.Add(last);

        var result = Cut.Plan(piece, path, out var problem);
        if (result == null)
            return new CutOutcome(new List<PatternPiece>(), 0, problem);
        return ApplyCuts(new Dictionary<string, (PatternPiece Piece, Garment Garment, Cut.Result Result)>
        {
            [pieceId] = (piece, garment, result),
        }, Lang.T("Rip piece"));
    }

    private CutOutcome ApplyCuts(Dictionary<string, (PatternPiece Piece, Garment Garment, Cut.Result Result)> plans, string undoName)
    {
        var draped = new Dictionary<string, (PieceMesh Mesh, Vector3[] Positions)>();
        var pinned = new Dictionary<string, List<Vector2>>();
        foreach (var garmentId in plans.Values.Select(p => p.Garment.Id).Distinct())
        {
            var garment = Document.FindGarment(garmentId)!;
            var mesh = MeshFor(garment);
            foreach (var (piece, _, _) in plans.Values.Where(p => p.Garment.Id == garmentId))
            {
                if (mesh.Find(piece.Id) is not { } pieceMesh)
                    continue;
                if (piece.Drape != null && piece.DrapeKey == pieceMesh.Key)
                    draped[piece.Id] = (pieceMesh, Mesher.CurrentPositions(piece, pieceMesh));
                if (piece.PinKey == pieceMesh.Key && piece.Pins.Count > 0)
                {
                    pinned[piece.Id] = piece.Pins
                        .Where(i => i >= 0 && i < pieceMesh.VertexCount)
                        .Select(i => pieceMesh.Points[i]).ToList();
                }
            }
        }

        var made = new List<PatternPiece>();
        var sourceOf = new Dictionary<string, string>();
        var mappings = new Dictionary<(string Piece, int Edge), (string Piece, int Edge, bool Flipped)>();
        History.Execute(undoName, doc =>
        {
            foreach (var garment in doc.Garments)
            {
                var cutIds = plans.Keys.Where(id => garment.FindPiece(id) != null).ToList();
                if (cutIds.Count > 0)
                    BreakLinks(garment, cutIds);
            }
            foreach (var (pieceId, plan) in plans)
            {
                var garment = doc.GarmentOfPiece(pieceId)!;
                var piece = garment.FindPiece(pieceId)!;
                var old = piece.Clone();
                var shapes = plan.Result.Shapes;

                ApplyCutShape(piece, shapes[0], old);
                MapCutEdges(mappings, pieceId, piece.Id, shapes[0]);
                made.Add(piece);
                sourceOf[piece.Id] = pieceId;

                int at = garment.Pieces.IndexOf(piece);
                int listed = garment.LayerOrder.IndexOf(piece.Id);
                for (int i = 1; i < shapes.Count; i++)
                {
                    var added = new PatternPiece
                    {
                        Name = doc.UniqueName($"{old.Name} {i + 1}"),
                        GroupId = old.GroupId,
                        Visible = old.Visible,
                        Origin = old.Origin,
                        Physics = old.Physics.Clone(),
                        MaterialId = old.MaterialId,
                        ParticleDistance = old.ParticleDistance,
                        Uv = old.Uv.Clone(),
                        FlipNormals = old.FlipNormals,
                    };
                    ApplyCutShape(added, shapes[i], old);
                    garment.Pieces.Insert(at + i, added);
                    if (listed >= 0)
                        garment.LayerOrder.Insert(listed + i, added.Id);
                    MapCutEdges(mappings, pieceId, added.Id, shapes[i]);
                    made.Add(added);
                    sourceOf[added.Id] = pieceId;
                }
            }

            foreach (var garment in doc.Garments)
            {
                if (!plans.Keys.Any(id => garment.FindPiece(id) != null))
                    continue;
                var seams = new List<Seam>();
                foreach (var seam in garment.Seams)
                {
                    if (!TryMapCutEdge(seam.A, plans, mappings, out var a, out bool flipA)
                        || !TryMapCutEdge(seam.B, plans, mappings, out var b, out bool flipB))
                        continue;
                    seams.Add(new Seam { Id = seam.Id, A = a, B = b, Reversed = seam.Reversed ^ flipA ^ flipB });
                }
                garment.Seams = seams;
            }

            foreach (var garment in doc.Garments)
            {
                var changed = made.Where(p => garment.FindPiece(p.Id) != null && draped.ContainsKey(sourceOf[p.Id])).ToList();
                if (changed.Count == 0)
                    continue;
                var mesh = MeshFor(garment);
                var samplers = new Dictionary<string, SurfaceSampler>();
                foreach (var piece in changed)
                {
                    string source = sourceOf[piece.Id];
                    if (!samplers.TryGetValue(source, out var sampler))
                    {
                        var old = draped[source];
                        samplers[source] = sampler = new SurfaceSampler(old.Mesh, old.Positions, Mesher.ComputeNormals(old.Positions, old.Mesh.Triangles));
                    }
                    if (mesh.Find(piece.Id) is not { } pieceMesh)
                        continue;
                    var drape = new float[pieceMesh.VertexCount * 3];
                    for (int i = 0; i < pieceMesh.VertexCount; i++)
                    {
                        var (position, _) = sampler.At(pieceMesh.Points[i]);
                        drape[3 * i] = position.X;
                        drape[3 * i + 1] = position.Y;
                        drape[3 * i + 2] = position.Z;
                    }
                    piece.Drape = drape;
                    piece.DrapeKey = pieceMesh.Key;
                }
            }

            // Pins belong to mesh vertices, so they are carried across the cut by their pattern position. Pins in
            // the part each new piece kept stay pinned; pins on the tear itself have nowhere left to go.
            foreach (var garment in doc.Garments)
            {
                var changed = made.Where(p => garment.FindPiece(p.Id) != null && pinned.ContainsKey(sourceOf[p.Id])).ToList();
                if (changed.Count == 0)
                    continue;
                var mesh = MeshFor(garment);
                foreach (var piece in changed)
                {
                    if (mesh.Find(piece.Id) is not { } pieceMesh)
                        continue;
                    var kept = new HashSet<int>();
                    foreach (var at in pinned[sourceOf[piece.Id]])
                    {
                        if (!ContainsOrTouches(piece, at))
                            continue;
                        int nearest = -1;
                        float best = float.MaxValue;
                        for (int i = 0; i < pieceMesh.VertexCount; i++)
                        {
                            float d = Vector2.DistanceSquared(pieceMesh.Points[i], at);
                            if (d < best)
                            {
                                best = d;
                                nearest = i;
                            }
                        }
                        if (nearest >= 0)
                            kept.Add(nearest);
                    }
                    piece.Pins = kept;
                    piece.PinKey = kept.Count > 0 ? pieceMesh.Key : null;
                }
            }
        });

        SelectedPieces.Clear();
        SelectedPoint = null;
        SelectedSeamId = null;
        foreach (var piece in made)
            SelectedPieces.Add(piece.Id);
        SelectionChanged?.Invoke();
        return new CutOutcome(made, plans.Count, null);
    }

    /// <summary>The pattern point under a point on a piece's current 3D surface, and how far the point was from it.</summary>
    private static bool ClosestPatternPoint(PieceMesh mesh, Vector3[] positions, Vector3 at, out Vector2 local, out float distance)
    {
        local = Vector2.Zero;
        distance = float.MaxValue;
        bool found = false;
        for (int t = 0; t < mesh.Triangles.Length; t += 3)
        {
            int ia = mesh.Triangles[t], ib = mesh.Triangles[t + 1], ic = mesh.Triangles[t + 2];
            var closest = ClosestOnTriangle(at, positions[ia], positions[ib], positions[ic], out float wa, out float wb, out float wc);
            float d = Vector3.Distance(closest, at);
            if (d >= distance)
                continue;
            distance = d;
            local = mesh.Points[ia] * wa + mesh.Points[ib] * wb + mesh.Points[ic] * wc;
            found = true;
        }
        return found;
    }

    /// <summary>The closest point on a triangle and its barycentric weights.</summary>
    private static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out float wa, out float wb, out float wc)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
        {
            (wa, wb, wc) = (1, 0, 0);
            return a;
        }
        var bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
        {
            (wa, wb, wc) = (0, 1, 0);
            return b;
        }
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            float v = d1 / (d1 - d3);
            (wa, wb, wc) = (1 - v, v, 0);
            return a + ab * v;
        }
        var cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
        {
            (wa, wb, wc) = (0, 0, 1);
            return c;
        }
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            float w = d2 / (d2 - d6);
            (wa, wb, wc) = (1 - w, 0, w);
            return a + ac * w;
        }
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
            (wa, wb, wc) = (0, 1 - w, w);
            return b + (c - b) * w;
        }
        float denom = 1f / (va + vb + vc);
        float vv = vb * denom, vw = vc * denom;
        (wa, wb, wc) = (1 - vv - vw, vv, vw);
        return a + ab * vv + ac * vw;
    }

    /// <summary>Where a ray from inside a piece first meets its outer outline, or null when it runs parallel to all sides.</summary>
    private static Vector2? ExtendToOuterBoundary(PatternPiece piece, Vector2 from, Vector2 direction)
    {
        if (direction.LengthSquared() < 1e-10f)
            return null;
        var outer = Outline.Flatten(piece);
        float best = float.MaxValue;
        Vector2? hit = null;
        for (int i = 0; i < outer.Count; i++)
        {
            var a = outer[i];
            var b = outer[(i + 1) % outer.Count];
            var edge = b - a;
            float denom = Cross2(direction, edge);
            if (MathF.Abs(denom) < 1e-10f)
                continue;
            var r = a - from;
            float t = Cross2(r, edge) / denom;
            float u = Cross2(r, direction) / denom;
            if (t <= 1e-4f || u < -1e-5f || u > 1f + 1e-5f || t >= best)
                continue;
            best = t;
            hit = from + direction * t;
        }
        return hit;
    }

    private static float Cross2(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static bool SegmentsCross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        float d1 = Cross2(b - a, c - a), d2 = Cross2(b - a, d - a);
        float d3 = Cross2(d - c, a - c), d4 = Cross2(d - c, b - c);
        return d1 * d2 < 0 && d3 * d4 < 0;
    }

    /// <summary>The pieces a cut made: the resulting pieces, how many pieces the line divided, and why it did nothing.</summary>
    public sealed record CutOutcome(List<PatternPiece> Pieces, int SourcePieces, string? Problem);

    /// <summary>True when a point is on the cloth of a piece, including its outline and hole edges.</summary>
    private static bool ContainsOrTouches(PatternPiece piece, Vector2 local)
    {
        if (Outline.Contains(piece, local))
            return true;
        if (Outline.DistanceToPolyline(local, Outline.Flatten(piece), true) > 0.05f)
            return false;
        return !Outline.FlattenHoles(piece).Any(h => Outline.Contains(h, local));
    }

    private static void ApplyCutShape(PatternPiece target, Cut.Shape shape, PatternPiece old)
    {
        target.Points = shape.Outline.Select(p => p.Clone()).ToList();
        target.Holes = shape.Holes.Select(h => h.Select(p => p.Clone()).ToList()).ToList();
        target.InternalLines.Clear();
        Place(old, target);
        target.ClearDrape();
        target.ClearPins();
    }

    private static void MapCutEdges(Dictionary<(string Piece, int Edge), (string Piece, int Edge, bool Flipped)> mappings,
        string oldPieceId, string newPieceId, Cut.Shape shape)
    {
        foreach (var (oldEdge, (newEdge, flipped)) in shape.WholeEdges)
            mappings[(oldPieceId, oldEdge)] = (newPieceId, newEdge, flipped);
    }

    private static bool TryMapCutEdge(EdgeRef edge, IReadOnlyDictionary<string, (PatternPiece Piece, Garment Garment, Cut.Result Result)> plans,
        IReadOnlyDictionary<(string Piece, int Edge), (string Piece, int Edge, bool Flipped)> mappings,
        out EdgeRef mapped, out bool flipped)
    {
        if (!plans.ContainsKey(edge.PieceId))
        {
            mapped = edge.Clone();
            flipped = false;
            return true;
        }
        if (edge.IsLine)
        {
            mapped = new EdgeRef();
            flipped = false;
            return false;
        }
        if (mappings.TryGetValue((edge.PieceId, edge.Edge), out var found))
        {
            mapped = new EdgeRef(found.Piece, found.Edge);
            flipped = found.Flipped;
            return true;
        }
        mapped = edge;
        flipped = false;
        return false;
    }

    /// <summary>
    /// Places a piece cut from <paramref name="old"/> (what is left of it, or a band) where that part of it was in 3D,
    /// following its wrap.
    /// </summary>
    private static void Place(PatternPiece old, PatternPiece piece)
    {
        var (oldMin, oldMax) = Outline.Bounds(old);
        var (min, max) = Outline.Bounds(piece);
        var (position, rotation) = Mesher.ArrangedFrame(old, (min + max) / 2);
        float curvature = old.Placement.Curvature;
        piece.Placement = new Placement
        {
            Position = position,
            Rotation = MathF.Abs(curvature) > 0.05f ? ToEuler(rotation) : old.Placement.Rotation,
            Curvature = curvature * (max.X - min.X) / MathF.Max(oldMax.X - oldMin.X, 1e-3f),
        };
    }

    /// <summary>Splits the part of an edge that fraction <paramref name="f"/> falls in, inserting a point there.</summary>
    private static void SplitPart(List<EdgePart> list, float f)
    {
        int i = list.FindIndex(p => f > p.F0 + 1e-4f && f < p.F1 - 1e-4f);
        if (i < 0)
            return;
        var part = list[i];
        var (loop, k) = Locate(part.Piece, part.Start);
        var start = loop[k];
        var (firstCurve, middle, secondCurve) = Inset.SplitEdge(start.Position, start.Curve, loop[(k + 1) % loop.Count].Position, (f - part.F0) / (part.F1 - part.F0));
        start.Curve = firstCurve;
        var inserted = new PatternPoint { Position = middle, Curve = secondCurve };
        loop.Insert(k + 1, inserted);
        list[i] = part with { F1 = f };
        list.Insert(i + 1, new EdgePart(part.Piece, inserted, f, part.F1));
    }

    private static (List<PatternPoint> Loop, int Index) Locate(PatternPiece piece, PatternPoint point)
    {
        foreach (var (loop, _) in piece.Loops())
        {
            int k = loop.FindIndex(p => ReferenceEquals(p, point));
            if (k >= 0)
                return (loop, k);
        }
        throw new InvalidOperationException("The point is not part of the piece.");
    }

    private static int EdgeNumber(EdgePart part)
    {
        foreach (var (loop, start) in part.Piece.Loops())
        {
            int k = loop.FindIndex(p => ReferenceEquals(p, part.Start));
            if (k >= 0)
                return start + k;
        }
        throw new InvalidOperationException("The edge is not part of the piece.");
    }

    /// <summary>
    /// Reads positions off a piece's simulated surface by pattern position: the point of the surface that was at a
    /// given place in the flat pattern, and the surface normal there.
    /// </summary>
    private sealed class SurfaceSampler
    {
        private readonly PieceMesh _mesh;
        private readonly Vector3[] _positions;
        private readonly Vector3[] _normals;
        private readonly Dictionary<(int, int), List<int>> _cells = new();
        private readonly Vector2 _min;
        private readonly float _cell;

        public SurfaceSampler(PieceMesh mesh, Vector3[] positions, Vector3[] normals)
        {
            _mesh = mesh;
            _positions = positions;
            _normals = normals;
            var min = new Vector2(float.MaxValue);
            var max = new Vector2(float.MinValue);
            foreach (var p in mesh.Points)
            {
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            _min = min;
            _cell = MathF.Max(MathF.Max(max.X - min.X, max.Y - min.Y) / MathF.Max(1, MathF.Sqrt(mesh.TriangleCount)), 1e-3f);
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                var a = mesh.Points[mesh.Triangles[3 * t]];
                var b = mesh.Points[mesh.Triangles[3 * t + 1]];
                var c = mesh.Points[mesh.Triangles[3 * t + 2]];
                var (lo, hi) = (Cell(Vector2.Min(a, Vector2.Min(b, c))), Cell(Vector2.Max(a, Vector2.Max(b, c))));
                for (int x = lo.X; x <= hi.X; x++)
                {
                    for (int y = lo.Y; y <= hi.Y; y++)
                    {
                        if (!_cells.TryGetValue((x, y), out var list))
                            _cells[(x, y)] = list = new List<int>();
                        list.Add(t);
                    }
                }
            }
        }

        private (int X, int Y) Cell(Vector2 p) => ((int)MathF.Floor((p.X - _min.X) / _cell), (int)MathF.Floor((p.Y - _min.Y) / _cell));

        public (Vector3 Position, Vector3 Normal) At(Vector2 at)
        {
            // The triangle the point is in, or the nearest one around it for a point just off the old outline.
            var (cx, cy) = Cell(at);
            int best = -1;
            float bestScore = float.MinValue;
            Vector3 bestWeights = default;
            for (int ring = 0; ring <= 2 && bestScore < -1e-4f; ring++)
            {
                for (int x = cx - ring; x <= cx + ring; x++)
                {
                    for (int y = cy - ring; y <= cy + ring; y++)
                    {
                        if (!_cells.TryGetValue((x, y), out var list))
                            continue;
                        foreach (int t in list)
                        {
                            var w = Weights(t, at);
                            float score = MathF.Min(w.X, MathF.Min(w.Y, w.Z));
                            if (score > bestScore)
                                (best, bestScore, bestWeights) = (t, score, w);
                        }
                    }
                }
            }
            if (best < 0)
            {
                for (int t = 0; t < _mesh.TriangleCount; t++)
                {
                    var w = Weights(t, at);
                    float score = MathF.Min(w.X, MathF.Min(w.Y, w.Z));
                    if (score > bestScore)
                        (best, bestScore, bestWeights) = (t, score, w);
                }
            }
            if (best < 0)
                return (Vector3.Zero, Vector3.UnitZ);
            // Off the surface, use the nearest point of it.
            var weights = Vector3.Max(bestWeights, Vector3.Zero);
            weights /= MathF.Max(weights.X + weights.Y + weights.Z, 1e-9f);
            int i0 = _mesh.Triangles[3 * best], i1 = _mesh.Triangles[3 * best + 1], i2 = _mesh.Triangles[3 * best + 2];
            var position = _positions[i0] * weights.X + _positions[i1] * weights.Y + _positions[i2] * weights.Z;
            var normal = _normals[i0] * weights.X + _normals[i1] * weights.Y + _normals[i2] * weights.Z;
            return (position, normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitZ);
        }

        private Vector3 Weights(int t, Vector2 p)
        {
            var a = _mesh.Points[_mesh.Triangles[3 * t]];
            var b = _mesh.Points[_mesh.Triangles[3 * t + 1]];
            var c = _mesh.Points[_mesh.Triangles[3 * t + 2]];
            float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (MathF.Abs(area) < 1e-12f)
                return new Vector3(-1e9f);
            float wb = ((p.X - a.X) * (c.Y - a.Y) - (p.Y - a.Y) * (c.X - a.X)) / area;
            float wc = ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X)) / area;
            return new Vector3(1 - wb - wc, wb, wc);
        }
    }

    /// <summary>
    /// Duplicates each selected piece of the active garment that is not linked yet, mirrors the copy across the
    /// garment's symmetry axis and links the pair so edits to either side stay mirrored. Returns the new pieces,
    /// which become the selection. <paramref name="axisX"/> is used when the garment has no axis yet.
    /// </summary>
    public List<PatternPiece> LinkSymmetry(IReadOnlyCollection<string> pieceIds, float axisX = 0)
    {
        var created = new List<PatternPiece>();
        var garment = ActiveGarment;
        if (garment == null)
            return created;
        var sources = pieceIds
            .Select(id => garment.FindPiece(id))
            .OfType<PatternPiece>()
            .Where(p => p.Points.Count >= 3 && garment.FindSymmetryLink(p.Id) == null)
            .DistinctBy(p => p.Id)
            .ToList();
        if (sources.Count == 0)
            return created;
        string garmentId = garment.Id;
        History.Execute(Lang.T("Link symmetry"), doc =>
        {
            var target = doc.FindGarment(garmentId);
            if (target == null)
                return;
            float axis = target.SymmetryAxisX ?? (float.IsFinite(axisX) ? axisX : 0);
            target.SymmetryAxisX = axis;
            foreach (var source in sources)
            {
                if (target.FindPiece(source.Id) is not { } original || target.FindSymmetryLink(original.Id) != null)
                    continue;
                created.Add(AddMirroredCopy(doc, target, original, axis));
            }
            if (created.Count > 0)
            {
                var mesh = Mesher.Build(target);
                foreach (var mirror in created)
                {
                    if (target.FindSymmetryLink(mirror.Id) is not { } link
                        || target.FindPiece(link.SourceId) is not { } original)
                        continue;
                    MirrorDrape(mesh, original, mirror, axis);
                }
            }
        });
        if (created.Count > 0)
        {
            SelectedPieces.Clear();
            foreach (var piece in created)
                SelectedPieces.Add(piece.Id);
            SelectionChanged?.Invoke();
        }
        return created;
    }

    /// <summary>Removes the symmetry links of the selected pieces; both pieces stay as they are.</summary>
    public void BreakSymmetry(IReadOnlyCollection<string> pieceIds)
    {
        if (pieceIds.Count == 0)
            return;
        var ids = pieceIds.ToHashSet();
        if (!Document.Garments.Any(g => g.SymmetryLinks.Any(l => ids.Contains(l.SourceId) || ids.Contains(l.MirrorId))))
            return;
        History.Execute(Lang.T("Break symmetry link"), doc =>
        {
            foreach (var garment in doc.Garments)
                BreakLinks(garment, ids);
        });
    }

    /// <summary>
    /// Moves a garment's symmetry axis and re-mirrors its linked pieces. When <paramref name="live"/> is set the caller
    /// already has an undo transaction open (a drag), so no new one is started.
    /// </summary>
    public void SetSymmetryAxis(string garmentId, float x, bool live = false)
    {
        if (!float.IsFinite(x))
            return;
        if (Document.FindGarment(garmentId) is not { } garment)
            return;
        if (garment.SymmetryAxisX is { } current && MathF.Abs(current - x) < 1e-4f)
            return;
        if (live)
            ApplySymmetryAxis(Document.FindGarment(garmentId)!, x);
        else
            History.Execute(Lang.T("Move symmetry axis"), doc =>
            {
                if (doc.FindGarment(garmentId) is { } target)
                    ApplySymmetryAxis(target, x);
            }, "symmetry-axis:" + garmentId);
    }

    private static void ApplySymmetryAxis(Garment garment, float axisX)
    {
        garment.SymmetryAxisX = axisX;
        foreach (var link in garment.SymmetryLinks)
        {
            var source = garment.FindPiece(link.SourceId);
            var mirror = garment.FindPiece(link.MirrorId);
            if (source != null && mirror != null)
                MirrorPieceGeometry(source, mirror, axisX);
        }
        if (garment.SymmetryLinks.Count == 0)
            return;
        var mesh = Mesher.Build(garment);
        foreach (var link in garment.SymmetryLinks)
        {
            var source = garment.FindPiece(link.SourceId);
            var mirror = garment.FindPiece(link.MirrorId);
            if (source != null && mirror != null)
                MirrorDrape(mesh, source, mirror, axisX);
        }
    }

    /// <summary>
    /// Keeps the linked copy of every edited piece a mirror image of it. Edits to the copy update the original as
    /// well. When both sides of one link are edited in the same action the original wins, so the pair stays exact.
    /// </summary>
    public void SyncSymmetry(IReadOnlyCollection<string> editedPieceIds)
    {
        if (editedPieceIds.Count == 0)
            return;
        var edited = editedPieceIds as HashSet<string> ?? new HashSet<string>(editedPieceIds);
        foreach (var garment in Document.Garments)
        {
            if (garment.SymmetryAxisX is not { } axis)
                continue;
            foreach (var link in garment.SymmetryLinks)
            {
                bool sourceEdited = edited.Contains(link.SourceId);
                bool mirrorEdited = edited.Contains(link.MirrorId);
                if (!sourceEdited && !mirrorEdited)
                    continue;
                var source = garment.FindPiece(link.SourceId);
                var mirror = garment.FindPiece(link.MirrorId);
                if (source == null || mirror == null)
                    continue;
                if (mirrorEdited && !sourceEdited)
                    MirrorPieceGeometry(mirror, source, axis);
                else
                    MirrorPieceGeometry(source, mirror, axis);
                source.ClearDrape();
                mirror.ClearDrape();
            }
        }
    }

    /// <summary>
    /// Keeps linked pieces mirrored when only their 2D layout moves. The outlines are unchanged, so no drape is
    /// discarded; only the counterpart's origin is moved.
    /// </summary>
    public void SyncSymmetryLayout(IReadOnlyCollection<string> editedPieceIds)
    {
        if (editedPieceIds.Count == 0)
            return;
        var edited = editedPieceIds as HashSet<string> ?? new HashSet<string>(editedPieceIds);
        foreach (var garment in Document.Garments)
        {
            if (garment.SymmetryAxisX is not { } axis)
                continue;
            foreach (var link in garment.SymmetryLinks)
            {
                bool sourceEdited = edited.Contains(link.SourceId);
                bool mirrorEdited = edited.Contains(link.MirrorId);
                if (!sourceEdited && !mirrorEdited)
                    continue;
                var source = garment.FindPiece(link.SourceId);
                var mirror = garment.FindPiece(link.MirrorId);
                if (source == null || mirror == null)
                    continue;
                var (authority, partner) = mirrorEdited && !sourceEdited ? (mirror, source) : (source, mirror);
                float maxX = float.MinValue;
                foreach (var point in authority.AllPoints())
                    maxX = MathF.Max(maxX, point.Position.X);
                if (float.IsFinite(maxX))
                    partner.Origin = new Vector2(2 * axis - authority.Origin.X - maxX, authority.Origin.Y);
            }
        }
    }

    /// <summary>
    /// Rewrites <paramref name="mirror"/> as the reflection of <paramref name="source"/> across the vertical line
    /// <paramref name="axisX"/>. The loop orientation and winding are kept, and the copy's origin is normalised so its
    /// local coordinates stay positive.
    /// </summary>
    private static void MirrorPieceGeometry(PatternPiece source, PatternPiece mirror, float axisX)
    {
        if (source.Points.Count < 3)
            return;
        float maxX = float.MinValue;
        foreach (var point in source.AllPoints())
            maxX = MathF.Max(maxX, point.Position.X);
        if (!float.IsFinite(maxX))
            return;
        static List<PatternPoint> MirrorLoop(IReadOnlyList<PatternPoint> loop, float maxX)
            => Outline.Reversed(loop).Select(p => new PatternPoint
            {
                Position = new Vector2(maxX - p.Position.X, p.Position.Y),
                Curve = p.Curve is { } c ? new Vector2(maxX - c.X, c.Y) : null,
            }).ToList();
        mirror.Points = MirrorLoop(source.Points, maxX);
        mirror.Holes = source.Holes.Select(hole => MirrorLoop(hole, maxX)).ToList();
        mirror.InternalLines = source.InternalLines.Select(line => new InternalLine
        {
            Id = line.Id,
            Points = MirrorLoop(line.Points, maxX),
        }).ToList();
        mirror.Origin = new Vector2(2 * axisX - source.Origin.X - maxX, source.Origin.Y);
        mirror.ClearDrape();
    }

    /// <summary>
    /// Adds a mirrored copy of <paramref name="source"/> to the garment and links the pair. The copy is reflected in
    /// 2D across the garment's symmetry axis and in 3D across the avatar centre plane.
    /// </summary>
    private static PatternPiece AddMirroredCopy(Document doc, Garment garment, PatternPiece source, float axisX)
    {
        var mirror = source.Clone();
        mirror.Id = Document.NewId();
        mirror.Name = doc.UniqueName(Lang.F("{0} mirror", source.Name));
        mirror.ClearDrape();
        mirror.ClearPins();
        MirrorPieceGeometry(source, mirror, axisX);
        MirrorPlacement(source, mirror);
        int at = garment.Pieces.IndexOf(source);
        garment.Pieces.Insert(at < 0 ? garment.Pieces.Count : at + 1, mirror);
        int listed = garment.LayerOrder.IndexOf(source.Id);
        if (listed >= 0)
            garment.LayerOrder.Insert(listed + 1, mirror.Id);
        garment.SymmetryLinks.Add(new SymmetryLink { SourceId = source.Id, MirrorId = mirror.Id });
        return mirror;
    }

    /// <summary>Reflects a piece's 3D arrangement across the avatar centre plane, world X = 0.</summary>
    private static void MirrorPlacement(PatternPiece source, PatternPiece mirror)
    {
        var placement = source.Placement;
        var flip = Matrix4x4.CreateScale(-1, 1, 1);
        var rotation = flip * EulerMatrix(placement.Rotation) * flip;
        mirror.Placement = new Placement
        {
            Position = new Vector3(-placement.Position.X, placement.Position.Y, placement.Position.Z),
            Rotation = ToEuler(rotation),
            Curvature = placement.Curvature,
        };
    }

    /// <summary>True when a piece's stored drape belongs to the current mesh of that piece.</summary>
    private static bool HasValidDrape(PatternPiece piece, PieceMesh? mesh)
        => piece.Drape is { } drape && mesh != null && piece.DrapeKey == mesh.Key && drape.Length == mesh.VertexCount * 3;

    /// <summary>
    /// Rewrites the mirror's drape from the source's simulated surface. Each mirror vertex is reflected into the
    /// source's pattern space, sampled there, and its 3D position is reflected across the avatar centre plane.
    /// </summary>
    private static void MirrorDrape(GarmentMesh mesh, PatternPiece source, PatternPiece mirror, float axisX)
    {
        var sourceMesh = mesh.Find(source.Id);
        var mirrorMesh = mesh.Find(mirror.Id);
        if (sourceMesh == null || mirrorMesh == null || !HasValidDrape(source, sourceMesh))
        {
            mirror.ClearDrape();
            return;
        }
        var positions = Mesher.CurrentPositions(source, sourceMesh);
        var normals = Mesher.ComputeNormals(positions, sourceMesh.Triangles);
        var sampler = new SurfaceSampler(sourceMesh, positions, normals);
        var drape = new float[mirrorMesh.VertexCount * 3];
        for (int i = 0; i < mirrorMesh.VertexCount; i++)
        {
            var local = mirrorMesh.Points[i];
            var pattern = new Vector2(2 * axisX - (mirror.Origin.X + local.X), mirror.Origin.Y + local.Y);
            var (position, _) = sampler.At(pattern - source.Origin);
            drape[3 * i] = -position.X;
            drape[3 * i + 1] = position.Y;
            drape[3 * i + 2] = position.Z;
        }
        mirror.Drape = drape;
        mirror.DrapeKey = mirrorMesh.Key;
    }

    private static void MirrorDrape(Garment garment, PatternPiece source, PatternPiece mirror, float axisX)
        => MirrorDrape(Mesher.Build(garment), source, mirror, axisX);

    /// <summary>
    /// Applies the mirrored version of a 3D move/rotate to a linked partner's drape. The reflection turns the pivot,
    /// translation and rotation into their counterparts across world X = 0.
    /// </summary>
    private static float[]? TransformMirroredDrape(float[]? startDrape, Vector3 pivot, Quaternion rotation, Vector3 translation)
    {
        if (startDrape == null)
            return null;
        var flip = Matrix4x4.CreateScale(-1, 1, 1);
        var turn = Matrix4x4.CreateFromQuaternion(rotation);
        var mirroredTurn = flip * turn * flip;
        var mirroredPivot = new Vector3(-pivot.X, pivot.Y, pivot.Z);
        var mirroredTranslation = new Vector3(-translation.X, translation.Y, translation.Z);
        var moved = new float[startDrape.Length];
        for (int i = 0; i + 2 < moved.Length; i += 3)
        {
            var p = new Vector3(startDrape[i], startDrape[i + 1], startDrape[i + 2]);
            p = mirroredPivot + Vector3.Transform(p - mirroredPivot, mirroredTurn) + mirroredTranslation;
            moved[i] = p.X;
            moved[i + 1] = p.Y;
            moved[i + 2] = p.Z;
        }
        return moved;
    }

    /// <summary>
    /// Keeps the 3D arrangement of linked pieces mirrored. When both sides of a link are edited the source wins.
    /// </summary>
    private static void SyncSymmetryPlacement(Document doc, IReadOnlyCollection<string> editedPieceIds, bool clearDrape)
    {
        if (editedPieceIds.Count == 0)
            return;
        var edited = editedPieceIds as HashSet<string> ?? new HashSet<string>(editedPieceIds);
        foreach (var garment in doc.Garments)
        {
            foreach (var link in garment.SymmetryLinks)
            {
                bool sourceEdited = edited.Contains(link.SourceId);
                bool mirrorEdited = edited.Contains(link.MirrorId);
                if (!sourceEdited && !mirrorEdited)
                    continue;
                var source = garment.FindPiece(link.SourceId);
                var mirror = garment.FindPiece(link.MirrorId);
                if (source == null || mirror == null)
                    continue;
                var (authority, partner) = mirrorEdited && !sourceEdited ? (mirror, source) : (source, mirror);
                MirrorPlacement(authority, partner);
                if (clearDrape)
                    partner.ClearDrape();
            }
        }
    }

    /// <summary>The point of the piece's mirrored copy that corresponds to <paramref name="index"/>.</summary>
    private static int MirroredPointIndex(PatternPiece piece, int index)
    {
        var (loop, start) = piece.LoopOf(index);
        int count = loop.Count;
        return start + (count - (index - start)) % count;
    }

    /// <summary>The edge of the piece's mirrored copy that corresponds to <paramref name="edge"/>.</summary>
    private static int MirroredEdgeIndex(PatternPiece piece, int edge)
    {
        var (loop, start) = piece.LoopOf(edge);
        int count = loop.Count;
        return start + (count - 1 - (edge - start) + count) % count;
    }

    private static void BreakLinks(Garment garment, IEnumerable<string> pieceIds)
    {
        var ids = pieceIds as ICollection<string> ?? pieceIds.ToHashSet();
        garment.SymmetryLinks.RemoveAll(l => ids.Contains(l.SourceId) || ids.Contains(l.MirrorId));
    }

    public void MirrorSelection()
    {
        var ids = SelectedPieces.ToHashSet();
        if (ids.Count == 0)
            return;
        History.Execute(Lang.T("Mirror"), doc =>
        {
            foreach (var garment in doc.Garments)
                BreakLinks(garment, ids);
            foreach (var garment in doc.Garments)
            {
                foreach (var piece in garment.Pieces.Where(p => ids.Contains(p.Id)))
                {
                    var (min, max) = Outline.Bounds(piece);
                    float axis = min.X + max.X;
                    var loops = piece.Loops().Select(l => (l.Start, l.Loop.Count)).ToList();
                    // Mirroring flips the winding, so walk the outline and each hole backwards to keep their directions.
                    List<PatternPoint> Mirror(List<PatternPoint> loop) => Outline.Reversed(loop).Select(p => new PatternPoint
                    {
                        Position = new Vector2(axis - p.Position.X, p.Position.Y),
                        Curve = p.Curve is { } c ? new Vector2(axis - c.X, c.Y) : null,
                    }).ToList();
                    piece.Points = Mirror(piece.Points);
                    piece.Holes = piece.Holes.Select(Mirror).ToList();
                    foreach (var line in piece.InternalLines)
                        line.Points = Mirror(line.Points);
                    // Edge k of a loop of n (from its point k) became its edge n-1-k and now runs the other way, so a
                    // seam to an edge that was not mirrored has to swap which ends it pairs up.
                    int Mirrored(int edge)
                    {
                        var (start, count) = loops.First(l => edge >= l.Start && edge < l.Start + l.Count);
                        return start + count - 1 - (edge - start);
                    }
                    foreach (var seam in garment.Seams)
                    {
                        bool a = seam.A.PieceId == piece.Id, b = seam.B.PieceId == piece.Id;
                        if (a && !seam.A.IsLine)
                            seam.A.Edge = Mirrored(seam.A.Edge);
                        if (b && !seam.B.IsLine)
                            seam.B.Edge = Mirrored(seam.B.Edge);
                        if (a != b)
                            seam.Reversed = !seam.Reversed;
                    }
                    piece.ClearDrape();
                }
            }
        });
    }

    public void RotateSelection(float degrees)
    {
        var ids = SelectedPieces.ToHashSet();
        if (ids.Count == 0)
            return;
        float r = degrees * MathF.PI / 180f;
        float cos = MathF.Cos(r), sin = MathF.Sin(r);
        History.Execute(Lang.T("Rotate"), doc =>
        {
            foreach (var garment in doc.Garments)
                BreakLinks(garment, ids);
            foreach (var piece in doc.AllPieces().Where(p => ids.Contains(p.Id)))
            {
                var (min, max) = Outline.Bounds(piece);
                var centre = (min + max) / 2;
                Vector2 Turn(Vector2 p)
                {
                    var d = p - centre;
                    return centre + new Vector2(d.X * cos - d.Y * sin, d.X * sin + d.Y * cos);
                }
                foreach (var point in piece.AllPoints())
                {
                    point.Position = Turn(point.Position);
                    if (point.Curve is { } c)
                        point.Curve = Turn(c);
                }
                foreach (var line in piece.InternalLines)
                {
                    foreach (var point in line.Points)
                    {
                        point.Position = Turn(point.Position);
                        if (point.Curve is { } c)
                            point.Curve = Turn(c);
                    }
                }
                piece.ClearDrape();
            }
        });
    }

    /// <summary>Splits an edge by inserting a new outline point at the given local position.</summary>
    public void InsertPoint(string pieceId, int edge, Vector2 localPosition)
    {
        History.Execute(Lang.T("Add point"), doc =>
        {
            var garment = doc.GarmentOfPiece(pieceId);
            var piece = garment?.FindPiece(pieceId);
            if (garment == null || piece == null || edge < 0 || edge >= piece.EdgeCount)
                return;
            PatternPiece? partner = null;
            int partnerEdge = 0;
            Vector2 partnerLocal = default;
            if (garment.SymmetryAxisX is { } axis && garment.FindSymmetryLink(pieceId) is { } link)
            {
                partner = garment.FindPiece(link.SourceId == pieceId ? link.MirrorId : link.SourceId);
                if (partner != null)
                {
                    partnerEdge = MirroredEdgeIndex(piece, edge);
                    var world = piece.Origin + localPosition;
                    partnerLocal = new Vector2(2 * axis - world.X, world.Y) - partner.Origin;
                }
            }
            InsertPointOnPiece(garment, piece, edge, localPosition);
            piece.ClearDrape();
            if (partner != null)
            {
                InsertPointOnPiece(garment, partner, partnerEdge, partnerLocal);
                MirrorPieceGeometry(piece, partner, garment.SymmetryAxisX!.Value);
                partner.ClearDrape();
            }
        });
        SelectPoint(pieceId, edge + 1);
    }

    private static void InsertPointOnPiece(Garment garment, PatternPiece piece, int edge, Vector2 localPosition)
    {
        if (edge < 0 || edge >= piece.EdgeCount)
            return;
        var (loop, start) = piece.LoopOf(edge);
        loop[edge - start].Curve = null;
        loop.Insert(edge - start + 1, new PatternPoint { Position = localPosition });
        foreach (var seam in garment.Seams)
        {
            if (seam.A.PieceId == piece.Id && seam.A.Edge > edge)
                seam.A.Edge++;
            if (seam.B.PieceId == piece.Id && seam.B.Edge > edge)
                seam.B.Edge++;
        }
    }

    /// <summary>
    /// Removes a point; the edges before and after it merge into one. The outline keeps at least three points, and a
    /// hole that would be left with fewer goes altogether.
    /// </summary>
    public void DeletePoint(string pieceId, int index)
    {
        var target = Document.FindPiece(pieceId);
        if (target == null || index < 0 || index >= target.PointCount || (!target.InHole(index) && target.Points.Count <= 3))
            return;
        DeletePointsCore(new[] { (pieceId, index) },
            target.InHole(index) && target.LoopOf(index).Loop.Count <= 3 ? Lang.T("Delete hole") : Lang.T("Delete point"));
    }

    /// <summary>
    /// Removes several points as one undo step. The outline of every piece keeps at least three points; a hole goes
    /// altogether when all its points are chosen, or when fewer than three would be left.
    /// </summary>
    public void DeletePoints(IReadOnlyCollection<(string PieceId, int Index)> points)
    {
        if (points.Count == 0)
            return;
        DeletePointsCore(points, points.Count == 1 ? Lang.T("Delete point") : Lang.T("Delete points"));
    }

    private void DeletePointsCore(IReadOnlyCollection<(string PieceId, int Index)> points, string undoName)
    {
        var requested = points.ToList();
        History.Execute(undoName, doc =>
        {
            var perPiece = requested.GroupBy(p => p.PieceId)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Index).ToHashSet());
            // Deleting one side of a linked pair removes the matching points of the other side too.
            foreach (var garment in doc.Garments)
            {
                if (garment.SymmetryAxisX == null)
                    continue;
                var additions = new Dictionary<string, HashSet<int>>();
                foreach (var link in garment.SymmetryLinks)
                {
                    bool sourceChosen = perPiece.TryGetValue(link.SourceId, out var sourcePoints);
                    bool mirrorChosen = perPiece.TryGetValue(link.MirrorId, out var mirrorPoints);
                    if (sourceChosen == mirrorChosen)
                        continue;
                    if (sourceChosen && garment.FindPiece(link.SourceId) is { } source)
                    {
                        if (!additions.TryGetValue(link.MirrorId, out var set))
                            additions[link.MirrorId] = set = new HashSet<int>();
                        foreach (int index in sourcePoints!)
                        {
                            if (index >= 0 && index < source.PointCount)
                                set.Add(MirroredPointIndex(source, index));
                        }
                    }
                    else if (mirrorChosen && garment.FindPiece(link.MirrorId) is { } mirror)
                    {
                        if (!additions.TryGetValue(link.SourceId, out var set))
                            additions[link.SourceId] = set = new HashSet<int>();
                        foreach (int index in mirrorPoints!)
                        {
                            if (index >= 0 && index < mirror.PointCount)
                                set.Add(MirroredPointIndex(mirror, index));
                        }
                    }
                }
                foreach (var (id, set) in additions)
                {
                    if (perPiece.TryGetValue(id, out var existing))
                        existing.UnionWith(set);
                    else
                        perPiece[id] = set;
                }
            }
            foreach (var group in perPiece)
            {
                var garment = doc.GarmentOfPiece(group.Key);
                if (garment?.FindPiece(group.Key) is { } piece)
                    RemovePoints(garment, piece, group.Value);
            }
            // When only one side was chosen, its linked copy now has the matching points removed as well; keep the
            // two outlines exact mirrors of each other.
            var chosenIds = requested.Select(p => p.PieceId).ToHashSet();
            foreach (var garment in doc.Garments)
            {
                if (garment.SymmetryAxisX is not { } axis)
                    continue;
                foreach (var link in garment.SymmetryLinks)
                {
                    bool sourceChosen = chosenIds.Contains(link.SourceId);
                    bool mirrorChosen = chosenIds.Contains(link.MirrorId);
                    if (sourceChosen == mirrorChosen)
                        continue;
                    var source = garment.FindPiece(link.SourceId);
                    var mirror = garment.FindPiece(link.MirrorId);
                    if (source == null || mirror == null)
                        continue;
                    if (sourceChosen)
                        MirrorPieceGeometry(source, mirror, axis);
                    else
                        MirrorPieceGeometry(mirror, source, axis);
                }
            }
        });
        SelectedPoint = null;
        SelectionChanged?.Invoke();
    }

    /// <summary>Removes points of one piece and the seams on the edges that go with them, renumbering the rest.</summary>
    private static void RemovePoints(Garment garment, PatternPiece piece, IReadOnlyCollection<int> indices)
    {
        var chosen = indices.Where(i => i >= 0 && i < piece.PointCount).ToHashSet();
        // Each removal is a run of point numbers; going from the highest down keeps the numbers still to do valid.
        var removals = new List<(int Start, int Count, int Hole)>();
        int holeIndex = -1;
        foreach (var (loop, start) in piece.Loops())
        {
            var mine = Enumerable.Range(start, loop.Count).Where(chosen.Contains).ToList();
            if (holeIndex >= 0 && mine.Count > 0 && loop.Count - mine.Count < 3)
                removals.Add((start, loop.Count, holeIndex));
            else
                removals.AddRange(mine.OrderByDescending(i => i).Take(Math.Max(0, loop.Count - 3)).Select(i => (i, 1, -1)));
            holeIndex++;
        }
        if (removals.Count > 0)
            piece.ClearDrape();
        foreach (var (start, count, hole) in removals.OrderByDescending(r => r.Start))
        {
            if (hole >= 0)
            {
                piece.Holes.RemoveAt(hole);
            }
            else
            {
                // The edges before and after the point merge into one straight edge.
                piece.PointAt(piece.PreviousPoint(start)).Curve = null;
                var (loop, first) = piece.LoopOf(start);
                loop.RemoveAt(start - first);
            }
            bool Gone(EdgeRef e) => e.PieceId == piece.Id && e.Edge >= start && e.Edge < start + count;
            garment.Seams.RemoveAll(s => Gone(s.A) || Gone(s.B));
            foreach (var seam in garment.Seams)
            {
                if (seam.A.PieceId == piece.Id && seam.A.Edge >= start + count)
                    seam.A.Edge -= count;
                if (seam.B.PieceId == piece.Id && seam.B.Edge >= start + count)
                    seam.B.Edge -= count;
            }
        }
    }

    public void StraightenEdge(string pieceId, int edge)
    {
        History.Execute(Lang.T("Straighten edge"), doc =>
        {
            var garment = doc.GarmentOfPiece(pieceId);
            var piece = garment?.FindPiece(pieceId);
            if (garment == null || piece == null || edge < 0 || edge >= piece.EdgeCount)
                return;
            piece.PointAt(edge).Curve = null;
            piece.ClearDrape();
            if (garment.SymmetryAxisX != null && garment.FindSymmetryLink(pieceId) is { } link)
            {
                var partner = garment.FindPiece(link.SourceId == pieceId ? link.MirrorId : link.SourceId);
                if (partner != null)
                {
                    int mirrored = MirroredEdgeIndex(piece, edge);
                    if (mirrored >= 0 && mirrored < partner.EdgeCount)
                        partner.PointAt(mirrored).Curve = null;
                    partner.ClearDrape();
                }
            }
        });
    }

    // ---------------------------------------------------------------- seams

    public Seam? AddSeam(EdgeRef a, EdgeRef b)
    {
        var seam = AddSeams(new[] { (a, b, false) }).FirstOrDefault();
        if (seam != null)
            SelectSeam(seam.Id);
        return seam;
    }

    /// <summary>
    /// Sews several pairs of edges as one undo step. Pairs that are invalid, already sewn, or repeated are skipped;
    /// a pair may also sew two edges of the same piece. Returns the seams added.
    /// </summary>
    public List<Seam> AddSeams(IReadOnlyList<(EdgeRef A, EdgeRef B, bool Reversed)> pairs)
    {
        var valid = new List<(EdgeRef A, EdgeRef B, bool Reversed)>();
        var seen = new HashSet<string>();
        static string EndKey(EdgeRef end)
            => end.PieceId + "|" + (end.IsLine ? "line:" + end.LineId : "edge:" + end.Edge);
        static string Key(EdgeRef a, EdgeRef b)
            => string.CompareOrdinal(EndKey(a), EndKey(b)) <= 0
                ? EndKey(a) + "||" + EndKey(b)
                : EndKey(b) + "||" + EndKey(a);
        static bool ValidEnd(PatternPiece piece, EdgeRef end)
            => end.IsLine
                ? piece.FindInternalLine(end.LineId) is { Points.Count: >= 2 }
                : end.Edge >= 0 && end.Edge < piece.EdgeCount;
        static bool SameEnd(EdgeRef a, EdgeRef b)
            => a.PieceId == b.PieceId
               && (a.IsLine ? b.IsLine && a.LineId == b.LineId : !b.IsLine && a.Edge == b.Edge);
        static bool Matches(EdgeRef side, EdgeRef target)
            => target.IsLine ? side.MatchesLine(target.PieceId, target.LineId!) : side.Matches(target.PieceId, target.Edge);
        foreach (var pair in pairs)
        {
            var a = pair.A;
            var b = pair.B;
            var garment = Document.GarmentOfPiece(a.PieceId);
            var pa = garment?.FindPiece(a.PieceId);
            var pb = garment?.FindPiece(b.PieceId);
            if (garment == null || pa == null || pb == null || !ValidEnd(pa, a) || !ValidEnd(pb, b))
                continue;
            if (SameEnd(a, b))
                continue;
            var key = Key(a, b);
            if (!seen.Add(key))
                continue;
            bool exists = garment.Seams.Any(s =>
                (Matches(s.A, a) && Matches(s.B, b))
                || (Matches(s.A, b) && Matches(s.B, a)));
            if (!exists)
                valid.Add(pair);
        }
        var created = new List<Seam>();
        if (valid.Count == 0)
            return created;
        History.Execute(Lang.T("Sew edges"), doc =>
        {
            foreach (var pair in valid)
            {
                var garment = doc.GarmentOfPiece(pair.A.PieceId)!;
                var seam = new Seam { A = pair.A.Clone(), B = pair.B.Clone(), Reversed = pair.Reversed };
                garment.Seams.Add(seam);
                created.Add(seam);
            }
        });
        return created;
    }

    public void ReverseSeam(string seamId)
    {
        History.Execute(Lang.T("Reverse seam"), doc =>
        {
            foreach (var seam in doc.Garments.SelectMany(g => g.Seams).Where(s => s.Id == seamId))
                seam.Reversed = !seam.Reversed;
        });
    }

    // ---------------------------------------------------------------- properties

    /// <summary>Sets a numeric property on every selected piece. Unknown keys are ignored.</summary>
    public void SetPieceValue(string key, float value)
    {
        var ids = SelectedPieces.ToHashSet();
        if (ids.Count == 0 || float.IsNaN(value) || float.IsInfinity(value))
            return;
        bool placementChanged = key is "posX" or "posY" or "posZ" or "rotX" or "rotY" or "rotZ" or "curvature";
        History.Execute(Describe(key), doc =>
        {
            foreach (var piece in doc.AllPieces().Where(p => ids.Contains(p.Id)))
                ApplyPieceValue(piece, key, value);
            if (placementChanged)
                SyncSymmetryPlacement(doc, ids, clearDrape: true);
        }, "piece:" + key + ":" + string.Join(",", ids.OrderBy(i => i)));
    }

    /// <summary>The undo name for changing a piece value.</summary>
    private static string Describe(string key) => key switch
    {
        "posX" or "posY" or "posZ" => Lang.T("Change position"),
        "rotX" or "rotY" or "rotZ" => Lang.T("Change rotation"),
        "curvature" => Lang.T("Change wrap"),
        "particleDistance" => Lang.T("Change particle distance"),
        "uvScale" or "uvRotation" or "uvOffsetX" or "uvOffsetY" => Lang.T("Change UV"),
        "density" => Lang.T("Change weight"),
        "stretch" => Lang.T("Change stretch"),
        "shear" => Lang.T("Change shear"),
        "bend" => Lang.T("Change bend"),
        "damping" => Lang.T("Change damping"),
        "friction" => Lang.T("Change friction"),
        "thickness" => Lang.T("Change thickness"),
        _ => Lang.T("Change piece"),
    };

    private static void ApplyPieceValue(PatternPiece piece, string key, float value)
    {
        var placement = piece.Placement;
        var physics = piece.Physics;
        bool isPhysics = false, moved = false;
        switch (key)
        {
            case "posX": placement.Position = placement.Position with { X = value }; moved = true; break;
            case "posY": placement.Position = placement.Position with { Y = value }; moved = true; break;
            case "posZ": placement.Position = placement.Position with { Z = value }; moved = true; break;
            case "rotX": placement.Rotation = placement.Rotation with { X = value }; moved = true; break;
            case "rotY": placement.Rotation = placement.Rotation with { Y = value }; moved = true; break;
            case "rotZ": placement.Rotation = placement.Rotation with { Z = value }; moved = true; break;
            case "curvature": placement.Curvature = Math.Clamp(value, -350, 350); moved = true; break;
            case "particleDistance": piece.ParticleDistance = value <= 0 ? null : Math.Clamp(value, 0.3f, 20f); break;
            case "uvScale": piece.Uv.Scale = Math.Clamp(value, 0.01f, 100f); break;
            case "uvRotation": piece.Uv.Rotation = value; break;
            case "uvOffsetX": piece.Uv.Offset = piece.Uv.Offset with { X = value }; break;
            case "uvOffsetY": piece.Uv.Offset = piece.Uv.Offset with { Y = value }; break;
            case "density": physics.Density = Math.Clamp(value, 5, 5000); isPhysics = true; break;
            case "stretch": physics.Stretch = Math.Clamp(value, 0, 100); isPhysics = true; break;
            case "shear": physics.Shear = Math.Clamp(value, 0, 100); isPhysics = true; break;
            case "bend": physics.Bend = Math.Clamp(value, 0, 100); isPhysics = true; break;
            case "damping": physics.Damping = Math.Clamp(value, 0, 100); isPhysics = true; break;
            case "friction": physics.Friction = Math.Clamp(value, 0, 100); isPhysics = true; break;
            case "thickness": physics.Thickness = Math.Clamp(value, 0.1f, 50); isPhysics = true; break;
        }
        if (isPhysics)
            physics.Preset = "Custom";
        // Re-arranging a piece throws away its simulated shape so the new placement becomes visible.
        if (moved)
            piece.ClearDrape();
    }

    public void SetPhysicsPreset(string preset)
    {
        var ids = SelectedPieces.ToHashSet();
        if (ids.Count == 0)
            return;
        History.Execute(Lang.T("Apply fabric preset"), doc =>
        {
            foreach (var piece in doc.AllPieces().Where(p => ids.Contains(p.Id)))
                piece.Physics = FabricPhysics.FromPreset(preset);
        });
    }

    public void SetGarmentParticleDistance(string garmentId, float value)
    {
        if (float.IsNaN(value))
            return;
        History.Execute(Lang.T("Change particle distance"), doc =>
        {
            if (doc.FindGarment(garmentId) is { } garment)
                garment.ParticleDistance = Math.Clamp(value, 0.3f, 20f);
        }, "garment-pd:" + garmentId);
    }

    public void SetGarmentSubdivided(string garmentId, bool value)
    {
        if (Document.FindGarment(garmentId) is not { } current || current.Subdivided == value)
            return;
        History.Execute(Lang.T("Change subdivision"), doc =>
        {
            if (doc.FindGarment(garmentId) is { } garment)
                garment.Subdivided = value;
        });
    }

    public void SetGarmentInflation(string garmentId, float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
            return;
        float inflation = Math.Clamp(value, 0, 100);
        if (Document.FindGarment(garmentId) is not { } garment || MathF.Abs(garment.Inflation - inflation) < 1e-4f)
            return;
        History.Execute(Lang.T("Change inflation"), doc =>
        {
            if (doc.FindGarment(garmentId) is { } changed)
                changed.Inflation = inflation;
        }, "garment-inflation:" + garmentId);
    }

    /// <summary>Turns the garment-wide thickness override on (seeded from its pieces) or off.</summary>
    public void SetGarmentThicknessEnabled(string garmentId, bool enabled)
    {
        if (Document.FindGarment(garmentId) is not { } garment || (garment.Thickness != null) == enabled)
            return;
        float thickness = garment.Pieces.Count == 0
            ? 3f
            : MathF.Round(Math.Clamp(garment.Pieces.Average(p => p.Physics.Thickness), 1f, 50f));
        History.Execute(Lang.T("Change garment thickness"), doc =>
        {
            if (doc.FindGarment(garmentId) is { } changed)
                changed.Thickness = enabled ? thickness : null;
        });
    }

    /// <summary>Sets the garment-wide collision thickness in millimetres.</summary>
    public void SetGarmentThickness(string garmentId, float millimetres)
    {
        if (float.IsNaN(millimetres) || float.IsInfinity(millimetres))
            return;
        float thickness = Math.Clamp(millimetres, 1f, 50f);
        if (Document.FindGarment(garmentId) is not { } garment
            || garment.Thickness is { } current && MathF.Abs(current - thickness) < 1e-4f)
            return;
        History.Execute(Lang.T("Change garment thickness"), doc =>
        {
            if (doc.FindGarment(garmentId) is { } changed)
                changed.Thickness = thickness;
        }, "garment-thickness:" + garmentId);
    }

    public void SetTopology(string garmentId, MeshTopology topology)
    {
        if (Document.FindGarment(garmentId) is not { } current || current.Topology == topology)
            return;
        History.Execute(Lang.T("Change topology"), doc => doc.FindGarment(garmentId)!.Topology = topology);
    }

    public void SetSimulateWithOthers(string garmentId, bool value)
    {
        History.Execute(Lang.T("Change simulation scope"), doc =>
        {
            if (doc.FindGarment(garmentId) is { } garment)
                garment.SimulateWithOthers = value;
        });
    }

    public void SetMakeHumanZDepth(string garmentId, int value)
    {
        History.Execute(Lang.T("Change MakeHuman layer"), doc =>
        {
            if (doc.FindGarment(garmentId) is { } garment)
                garment.MakeHumanZDepth = Math.Clamp(value, 0, Garment.MaxMakeHumanZDepth);
        });
    }

    public void SetSimulationValue(string key, float value)
    {
        History.Execute(Lang.T("Change simulation settings"), doc =>
        {
            var s = doc.Simulation;
            switch (key)
            {
                case "gravity": s.Gravity = Math.Clamp(value, -30, 30); break;
                case "substeps": s.Substeps = Math.Clamp((int)MathF.Round(value), 1, 64); break;
                case "timeScale": s.TimeScale = Math.Clamp(value, 0.05f, 4); break;
                case "selfCollision": s.SelfCollision = value != 0; break;
                case "groundPlane": s.GroundPlane = value != 0; break;
            }
        }, "sim:" + key);
    }

    public void SetAvatar(AvatarKind kind, string? path = null, float scale = 1f)
    {
        History.Execute(Lang.T("Change avatar"), doc =>
        {
            doc.Avatar.Kind = kind;
            doc.Avatar.Path = path;
            doc.Avatar.Scale = scale;
        });
    }

    /// <summary>Sets one of the MakeHuman body sliders ("gender", "age", "muscle", "weight", "height", "proportions").</summary>
    public void SetAvatarShape(string key, float value)
    {
        if (float.IsNaN(value))
            return;
        value = Math.Clamp(value, 0, 1);
        History.Execute(Lang.T("Change avatar body"), doc =>
        {
            var a = doc.Avatar;
            switch (key)
            {
                case "gender": a.Gender = value; break;
                case "age": a.Age = value; break;
                case "muscle": a.Muscle = value; break;
                case "weight": a.Weight = value; break;
                case "height": a.Height = value; break;
                case "proportions": a.Proportions = value; break;
            }
        }, "avatar-shape:" + key);
    }

    public void ResetAvatarShape()
    {
        History.Execute(Lang.T("Reset avatar body"), doc =>
        {
            var a = doc.Avatar;
            a.Gender = a.Age = a.Muscle = a.Weight = a.Height = a.Proportions = 0.5f;
        });
    }

    /// <summary>Returns the selected pieces to their flat placement, discarding the simulation result.</summary>
    public void ResetDrape(bool wholeGarment)
    {
        var ids = wholeGarment
            ? (ActiveGarment?.Pieces.Select(p => p.Id).ToHashSet() ?? new HashSet<string>())
            : SelectedPieces.ToHashSet();
        if (!wholeGarment)
        {
            foreach (var garment in Document.Garments)
            {
                foreach (var link in garment.SymmetryLinks)
                {
                    if (ids.Contains(link.SourceId))
                        ids.Add(link.MirrorId);
                    else if (ids.Contains(link.MirrorId))
                        ids.Add(link.SourceId);
                }
            }
        }
        if (!Document.AllPieces().Any(p => ids.Contains(p.Id) && p.Drape != null))
            return;
        History.Execute(Lang.T("Reset arrangement"), doc =>
        {
            foreach (var piece in doc.AllPieces().Where(p => ids.Contains(p.Id)))
                piece.ClearDrape();
        });
    }

    // ---------------------------------------------------------------- moving pieces in 3D

    private sealed record PlacementStart(Vector3 Position, Vector3 Rotation, float[]? Drape, Vector2 Centre, (Vector2 Position, Vector2? Curve)[] Points);
    private Dictionary<string, PlacementStart>? _placementStart;
    private Dictionary<string, float[]?>? _linkedPlacementStart;
    private Vector3 _placementPivot;
    private bool _colliderEditing;
    private Vector3 _colliderStartPosition;
    private Vector3 _colliderStartRotation;
    private Vector3 _colliderStartSize;
    private Vector3 _placementSnapOrigin;
    private bool _placementMoved;

    /// <summary>Centre of a piece in 3D: where it has been draped, or else where it is arranged.</summary>
    private static Vector3 CentreOf(PatternPiece piece)
    {
        if (piece.Drape is not { Length: >= 3 } drape)
            return piece.Placement.Position;
        var sum = Vector3.Zero;
        for (int i = 0; i + 2 < drape.Length; i += 3)
            sum += new Vector3(drape[i], drape[i + 1], drape[i + 2]);
        return sum / (drape.Length / 3);
    }

    /// <summary>Where the 3D move/rotate handles sit: the middle of the selected pieces, or null with no selection.</summary>
    public Vector3? SelectionCentre()
    {
        if (SelectedColliderId is { } id && Document.FindCollider(id) is { } form)
            return form.Position;
        var pieces = SelectedPieceObjects().ToList();
        if (pieces.Count == 0)
            return null;
        return pieces.Aggregate(Vector3.Zero, (sum, p) => sum + CentreOf(p)) / pieces.Count;
    }

    /// <summary>Starts dragging the selected pieces in the 3D view.</summary>
    public bool BeginPlacementEdit(string? name = null)
    {
        if (SelectedColliderId is { } colliderId && Document.FindCollider(colliderId) is { } form)
        {
            History.Begin(name ?? Lang.T("Edit collision form"));
            _placementPivot = form.Position;
            _placementSnapOrigin = form.Position;
            _placementMoved = false;
            _placementStart = null;
            _colliderEditing = true;
            _colliderStartPosition = form.Position;
            _colliderStartRotation = form.Rotation;
            _colliderStartSize = form.Size;
            return true;
        }
        _colliderEditing = false;
        if (SelectionCentre() is not { } pivot)
            return false;
        History.Begin(name ?? (SelectedPieces.Count == 1 ? Lang.T("Move piece in 3D") : Lang.T("Move pieces in 3D")));
        _placementPivot = pivot;
        // With snapping, a single piece lands with its own position on the grid; several pieces with their centre.
        _placementSnapOrigin = SelectedPieces.Count == 1 ? SelectedPieceObjects().First().Placement.Position : pivot;
        _placementMoved = false;
        _placementStart = SelectedPieceObjects().ToDictionary(p => p.Id, p =>
        {
            var (min, max) = Outline.Bounds(p);
            return new PlacementStart(p.Placement.Position, p.Placement.Rotation, p.Drape, (min + max) / 2,
                p.AllPoints().Select(point => (point.Position, point.Curve)).ToArray());
        });
        _linkedPlacementStart = new Dictionary<string, float[]?>();
        foreach (var garment in Document.Garments)
        {
            foreach (var link in garment.SymmetryLinks)
            {
                bool sourceSelected = _placementStart.ContainsKey(link.SourceId);
                bool mirrorSelected = _placementStart.ContainsKey(link.MirrorId);
                if (!sourceSelected && !mirrorSelected)
                    continue;
                var (authorityId, partnerId) = mirrorSelected && !sourceSelected
                    ? (link.MirrorId, link.SourceId)
                    : (link.SourceId, link.MirrorId);
                if (_linkedPlacementStart.ContainsKey(partnerId))
                    continue;
                var authority = garment.FindPiece(authorityId);
                var partner = garment.FindPiece(partnerId);
                if (authority == null || partner == null)
                    continue;
                if (authority.Drape == null)
                    partner.ClearDrape();
                else if (partner.Drape == null)
                    MirrorDrape(garment, authority, partner, garment.SymmetryAxisX ?? 0);
                _linkedPlacementStart[partnerId] = partner.Drape;
            }
        }
        return true;
    }

    /// <summary>
    /// Moves the pieces being dragged to "where they started, turned by <paramref name="rotation"/> about the
    /// selection centre, then shifted by <paramref name="translation"/>". A draped piece keeps its draped shape.
    /// With a <paramref name="snapStep"/> (metres), the selection is moved to the nearest multiple of that step
    /// along each axis it is being moved on.
    /// </summary>
    public void ApplyPlacementEdit(Vector3 translation, Quaternion rotation, float snapStep = 0)
    {
        if (_colliderEditing)
        {
            if (SelectedColliderId is not { } colliderId || Document.FindCollider(colliderId) is not { } form)
                return;
            if (snapStep > 0)
            {
                float Snap(float origin, float offset)
                    => offset == 0 ? 0 : MathF.Round((origin + offset) / snapStep) * snapStep - origin;
                translation = new Vector3(Snap(_placementSnapOrigin.X, translation.X), Snap(_placementSnapOrigin.Y, translation.Y),
                    Snap(_placementSnapOrigin.Z, translation.Z));
            }
            _placementMoved |= translation != Vector3.Zero || !rotation.IsIdentity;
            form.Position = _placementPivot + Vector3.Transform(_colliderStartPosition - _placementPivot, rotation) + translation;
            if (!rotation.IsIdentity)
                form.Rotation = ToEuler(EulerMatrix(_colliderStartRotation) * Matrix4x4.CreateFromQuaternion(rotation));
            History.NotifyLiveChange();
            return;
        }
        if (_placementStart == null)
            return;
        if (snapStep > 0)
        {
            float Snap(float origin, float offset)
                => offset == 0 ? 0 : MathF.Round((origin + offset) / snapStep) * snapStep - origin;
            translation = new Vector3(Snap(_placementSnapOrigin.X, translation.X), Snap(_placementSnapOrigin.Y, translation.Y),
                Snap(_placementSnapOrigin.Z, translation.Z));
        }
        _placementMoved |= translation != Vector3.Zero || !rotation.IsIdentity;
        var turn = Matrix4x4.CreateFromQuaternion(rotation);
        foreach (var piece in Document.AllPieces())
        {
            if (!_placementStart.TryGetValue(piece.Id, out var start))
                continue;
            piece.Placement.Position = _placementPivot + Vector3.Transform(start.Position - _placementPivot, rotation) + translation;
            piece.Placement.Rotation = rotation.IsIdentity ? start.Rotation : ToEuler(EulerMatrix(start.Rotation) * turn);
            if (start.Drape != null)
            {
                var moved = new float[start.Drape.Length];
                for (int i = 0; i + 2 < moved.Length; i += 3)
                {
                    var p = new Vector3(start.Drape[i], start.Drape[i + 1], start.Drape[i + 2]);
                    p = _placementPivot + Vector3.Transform(p - _placementPivot, rotation) + translation;
                    moved[i] = p.X;
                    moved[i + 1] = p.Y;
                    moved[i + 2] = p.Z;
                }
                piece.Drape = moved;
            }
        }
        ApplyLinkedPlacement(translation, rotation);
        History.NotifyLiveChange();
    }

    /// <summary>
    /// Moves each linked partner's arrangement and drape so it stays the mirror of the side being dragged in 3D.
    /// </summary>
    private void ApplyLinkedPlacement(Vector3 translation, Quaternion rotation)
    {
        if (_placementStart == null || _linkedPlacementStart == null)
            return;
        foreach (var garment in Document.Garments)
        {
            foreach (var link in garment.SymmetryLinks)
            {
                bool sourceSelected = _placementStart.ContainsKey(link.SourceId);
                bool mirrorSelected = _placementStart.ContainsKey(link.MirrorId);
                if (!sourceSelected && !mirrorSelected)
                    continue;
                var (authorityId, partnerId) = mirrorSelected && !sourceSelected
                    ? (link.MirrorId, link.SourceId)
                    : (link.SourceId, link.MirrorId);
                var authority = garment.FindPiece(authorityId);
                var partner = garment.FindPiece(partnerId);
                if (authority == null || partner == null)
                    continue;
                MirrorPlacement(authority, partner);
                if (authority.Drape == null)
                {
                    partner.ClearDrape();
                    continue;
                }
                if (_linkedPlacementStart.TryGetValue(partnerId, out var startDrape) && startDrape != null)
                    partner.Drape = TransformMirroredDrape(startDrape, _placementPivot, rotation, translation);
            }
        }
    }

    /// <summary>
    /// Scales the pieces being dragged to <paramref name="factor"/> times the size they started at: their patterns
    /// grow or shrink, and with several pieces selected they also move apart or together about the selection
    /// centre. <paramref name="axis"/> is the world axis to scale along, or zero to scale evenly; a piece is only
    /// changed along an axis as far as it actually lies along it, so the handle that points out of a flat piece
    /// does nothing to it. A scaled piece goes back to its flat arrangement, since its mesh is no longer the same.
    /// </summary>
    public void ApplyPlacementScale(Vector3 axis, float factor)
    {
        if (_colliderEditing)
        {
            if (SelectedColliderId is not { } colliderId || Document.FindCollider(colliderId) is not { } form)
                return;
            factor = MathF.Max(factor, 0.05f);
            _placementMoved |= factor != 1;
            var start = _colliderStartSize;
            if (axis == Vector3.Zero || form.Shape == CollisionShape.Sphere)
            {
                form.Size = new Vector3(
                    Math.Clamp(start.X * factor, 0.001f, 20f),
                    Math.Clamp(start.Y * factor, 0.001f, 20f),
                    Math.Clamp(start.Z * factor, 0.001f, 20f));
            }
            else
            {
                var local = Vector3.TransformNormal(axis, Matrix4x4.Transpose(CollisionForm.RotationMatrix(_colliderStartRotation)));
                if (form.Shape == CollisionShape.Capsule)
                {
                    float radial = 1 + (factor - 1) * MathF.Max(MathF.Abs(local.X), MathF.Abs(local.Z));
                    float axial = 1 + (factor - 1) * MathF.Abs(local.Y);
                    form.Size = new Vector3(
                        Math.Clamp(start.X * radial, 0.001f, 20f),
                        Math.Clamp(start.Y * axial, 0.001f, 20f),
                        Math.Clamp(start.Z * radial, 0.001f, 20f));
                }
                else
                {
                    form.Size = new Vector3(
                        Math.Clamp(start.X * (1 + (factor - 1) * MathF.Abs(local.X)), 0.001f, 20f),
                        Math.Clamp(start.Y * (1 + (factor - 1) * MathF.Abs(local.Y)), 0.001f, 20f),
                        Math.Clamp(start.Z * (1 + (factor - 1) * MathF.Abs(local.Z)), 0.001f, 20f));
                }
            }
            History.NotifyLiveChange();
            return;
        }
        if (_placementStart == null)
            return;
        factor = MathF.Max(factor, 0.05f);
        _placementMoved |= factor != 1;
        bool uniform = axis == Vector3.Zero;
        float Along(float share) => uniform ? factor : 1 + (factor - 1) * MathF.Abs(share);
        foreach (var piece in Document.AllPieces())
        {
            if (!_placementStart.TryGetValue(piece.Id, out var start) || start.Points.Length != piece.PointCount)
                continue;
            var rotation = EulerMatrix(start.Rotation);
            var scale = new Vector2(Along(Vector3.Dot(axis, Vector3.TransformNormal(Vector3.UnitX, rotation))),
                Along(Vector3.Dot(axis, Vector3.TransformNormal(Vector3.UnitY, rotation))));
            int i = 0;
            foreach (var point in piece.AllPoints())
            {
                point.Position = start.Centre + (start.Points[i].Position - start.Centre) * scale;
                point.Curve = start.Points[i].Curve is { } curve ? start.Centre + (curve - start.Centre) * scale : null;
                i++;
            }
            var spread = new Vector3(Along(axis.X), Along(axis.Y), Along(axis.Z));
            piece.Placement.Position = _placementPivot + (start.Position - _placementPivot) * spread;
            piece.ClearDrape();
        }
        var edited = _placementStart.Keys.ToHashSet();
        SyncSymmetry(edited);
        SyncSymmetryPlacement(Document, edited, clearDrape: true);
        History.NotifyLiveChange();
    }

    /// <summary>Gives any linked partner without a simulated shape the authoritative side's mirrored drape.</summary>
    private void FinishLinkedPlacement()
    {
        if (_placementStart == null)
            return;
        foreach (var garment in Document.Garments)
        {
            foreach (var link in garment.SymmetryLinks)
            {
                bool sourceSelected = _placementStart.ContainsKey(link.SourceId);
                bool mirrorSelected = _placementStart.ContainsKey(link.MirrorId);
                if (!sourceSelected && !mirrorSelected)
                    continue;
                var (authorityId, partnerId) = mirrorSelected && !sourceSelected
                    ? (link.MirrorId, link.SourceId)
                    : (link.SourceId, link.MirrorId);
                var authority = garment.FindPiece(authorityId);
                var partner = garment.FindPiece(partnerId);
                if (authority == null || partner == null)
                    continue;
                if (authority.Drape == null)
                    partner.ClearDrape();
                else if (partner.Drape == null)
                    MirrorDrape(garment, authority, partner, garment.SymmetryAxisX ?? 0);
            }
        }
    }

    public void EndPlacementEdit()
    {
        if (_colliderEditing)
        {
            _colliderEditing = false;
            if (_placementMoved)
                History.Commit();
            else
                History.Cancel();
            return;
        }
        if (_placementStart == null)
            return;
        if (_placementMoved)
            FinishLinkedPlacement();
        _placementStart = null;
        _linkedPlacementStart = null;
        if (_placementMoved)
            History.Commit();
        else
            History.Cancel();
    }

    /// <summary>Rotation matrix for Euler angles in degrees, applied X then Y then Z (as <see cref="Placement"/> stores them).</summary>
    public static Matrix4x4 EulerMatrix(Vector3 degrees)
        => Matrix4x4.CreateRotationX(degrees.X * MathF.PI / 180f)
         * Matrix4x4.CreateRotationY(degrees.Y * MathF.PI / 180f)
         * Matrix4x4.CreateRotationZ(degrees.Z * MathF.PI / 180f);

    /// <summary>Inverse of <see cref="EulerMatrix"/>.</summary>
    public static Vector3 ToEuler(Matrix4x4 m)
    {
        float sinY = Math.Clamp(-m.M13, -1f, 1f);
        float x, y = MathF.Asin(sinY), z;
        if (MathF.Abs(sinY) > 0.9999f)
        {
            // Looking straight along the Y rotation: X and Z turn about the same axis, so put it all in X.
            x = MathF.Atan2(-m.M32, m.M22);
            z = 0;
        }
        else
        {
            x = MathF.Atan2(m.M23, m.M33);
            z = MathF.Atan2(m.M12, m.M11);
        }
        const float toDegrees = 180f / MathF.PI;
        return new Vector3(MathF.Round(x * toDegrees, 2), MathF.Round(y * toDegrees, 2), MathF.Round(z * toDegrees, 2));
    }

    // ---------------------------------------------------------------- materials

    private FabricMaterial? EditableMaterial(Document doc, HashSet<string> pieceIds)
    {
        var piece = doc.AllPieces().FirstOrDefault(p => pieceIds.Contains(p.Id));
        return piece == null ? null : doc.FindMaterial(piece.MaterialId);
    }

    public void SetMaterialValue(string key, float value)
    {
        var ids = SelectedPieces.ToHashSet();
        var current = EditableMaterial(Document, ids);
        if (current == null || float.IsNaN(value))
            return;
        History.Execute(Lang.T("Change material"), doc =>
        {
            var m = EditableMaterial(doc, ids)!;
            switch (key)
            {
                case "repeat": m.Repeat = Math.Clamp(value, 0.01f, 1000); break;
                case "roughness": m.Roughness = Math.Clamp(value, 0, 1); break;
                case "metallic": m.Metallic = Math.Clamp(value, 0, 1); break;
                case "opacity": m.Opacity = Math.Clamp(value, 0, 1); break;
            }
        }, "material:" + key + ":" + current.Id);
    }

    public void SetMaterialColor(string color)
    {
        var ids = SelectedPieces.ToHashSet();
        var current = EditableMaterial(Document, ids);
        if (current == null)
            return;
        History.Execute(Lang.T("Change colour"), doc => EditableMaterial(doc, ids)!.Color = color, "material:color:" + current.Id);
    }

    public void SetMaterialTexture(string? path) => SetMaterialMap("base", path);

    /// <summary>Sets or clears one of the material's texture maps: base, normal, roughness, metallic or opacity.</summary>
    public void SetMaterialMap(string kind, string? path)
    {
        kind = kind.ToLowerInvariant();
        if (kind is not ("base" or "normal" or "roughness" or "metallic" or "opacity"))
            return;
        var ids = SelectedPieces.ToHashSet();
        if (EditableMaterial(Document, ids) is not { } current)
            return;
        path = string.IsNullOrEmpty(path) ? null : path;
        History.Execute(path == null ? Lang.T("Remove texture") : Lang.T("Set texture"), doc =>
        {
            var material = EditableMaterial(doc, ids)!;
            switch (kind)
            {
                case "base": material.Texture = path; break;
                case "normal": material.NormalTexture = path; break;
                case "roughness": material.RoughnessTexture = path; break;
                case "metallic": material.MetallicTexture = path; break;
                case "opacity": material.OpacityTexture = path; break;
            }
        }, "material:" + kind + ":" + current.Id);
    }

    public void RenameMaterial(string name)
    {
        var ids = SelectedPieces.ToHashSet();
        if (EditableMaterial(Document, ids) == null || string.IsNullOrWhiteSpace(name))
            return;
        History.Execute(Lang.T("Rename material"), doc => EditableMaterial(doc, ids)!.Name = name.Trim());
    }

    /// <summary>Gives the selected pieces their own new material (a copy of the first piece's current one).</summary>
    public void NewMaterialForSelection()
    {
        var ids = SelectedPieces.ToHashSet();
        if (ids.Count == 0)
            return;
        History.Execute(Lang.T("New material"), doc =>
        {
            var source = EditableMaterial(doc, ids);
            var material = source?.Clone() ?? new FabricMaterial();
            material.Id = Document.NewId();
            material.Name = doc.UniqueName(source?.Name ?? Lang.T("Fabric"));
            doc.Materials.Add(material);
            foreach (var piece in doc.AllPieces().Where(p => ids.Contains(p.Id)))
                piece.MaterialId = material.Id;
        });
    }

    public void AssignMaterial(string materialId)
    {
        var ids = SelectedPieces.ToHashSet();
        if (ids.Count == 0 || Document.FindMaterial(materialId) == null)
            return;
        History.Execute(Lang.T("Assign material"), doc =>
        {
            foreach (var piece in doc.AllPieces().Where(p => ids.Contains(p.Id)))
                piece.MaterialId = materialId;
        });
    }

    // ---------------------------------------------------------------- 2D reference images

    /// <summary>Adds a picture behind the pattern and selects it. Width and height are in pattern centimetres.</summary>
    public ReferenceImage AddReference(string path, string name, Vector2 position, float width, float height)
    {
        var reference = new ReferenceImage
        {
            Path = path,
            Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name.Trim(),
            Position = position,
            Width = Math.Clamp(width, 0.1f, 100000f),
            Height = Math.Clamp(height, 0.1f, 100000f),
        };
        History.Execute(Lang.T("Add reference image"), doc => doc.References.Add(reference));
        SelectReference(reference.Id);
        return reference;
    }

    public void RemoveReference(string referenceId)
    {
        var reference = Document.References.FirstOrDefault(r => r.Id == referenceId);
        if (reference == null || reference.Locked)
            return;
        History.Execute(Lang.T("Delete reference image"), doc => doc.References.RemoveAll(r => r.Id == referenceId));
    }

    public void RemoveAllReferences()
    {
        if (!Document.References.Any(r => !r.Locked))
            return;
        History.Execute(Lang.T("Remove reference images"), doc => doc.References.RemoveAll(r => !r.Locked));
    }

    /// <summary>Changes a value of the selected reference image: x, y, width, height, rotation or opacity.</summary>
    public void SetReferenceValue(string key, float value)
    {
        if (SelectedReferenceId is not { } id || !float.IsFinite(value))
            return;
        // A lock holds the picture in place; its opacity can still be changed for tracing.
        if (key != "opacity" && Document.References.FirstOrDefault(r => r.Id == id) is { Locked: true })
            return;
        History.Execute(ReferenceValueName(key), doc =>
        {
            var reference = doc.References.FirstOrDefault(r => r.Id == id);
            if (reference != null)
                ApplyReferenceValue(reference, key, value);
        }, "reference:" + id + ":" + key);
    }

    public void SetReferenceLocked(string referenceId, bool locked)
    {
        var reference = Document.References.FirstOrDefault(r => r.Id == referenceId);
        if (reference == null || reference.Locked == locked)
            return;
        History.Execute(locked ? Lang.T("Lock reference") : Lang.T("Unlock reference"), doc =>
        {
            var target = doc.References.FirstOrDefault(r => r.Id == referenceId);
            if (target != null)
                target.Locked = locked;
        });
    }

    public void SetReferenceVisible(string referenceId, bool visible)
    {
        var reference = Document.References.FirstOrDefault(r => r.Id == referenceId);
        if (reference == null || reference.Visible == visible)
            return;
        History.Execute(visible ? Lang.T("Show") : Lang.T("Hide"), doc =>
        {
            var target = doc.References.FirstOrDefault(r => r.Id == referenceId);
            if (target != null)
                target.Visible = visible;
        });
    }

    private static string ReferenceValueName(string key) => key switch
    {
        "x" or "y" => Lang.T("Change position"),
        "width" or "height" => Lang.T("Change reference size"),
        "rotation" => Lang.T("Change rotation"),
        "opacity" => Lang.T("Change reference opacity"),
        _ => Lang.T("Change reference image"),
    };

    private static void ApplyReferenceValue(ReferenceImage reference, string key, float value)
    {
        switch (key)
        {
            case "x": reference.Position = reference.Position with { X = value }; break;
            case "y": reference.Position = reference.Position with { Y = value }; break;
            case "width": reference.Width = Math.Clamp(value, 0.1f, 100000f); break;
            case "height": reference.Height = Math.Clamp(value, 0.1f, 100000f); break;
            case "rotation": reference.Rotation = value; break;
            case "opacity": reference.Opacity = Math.Clamp(value, 0, 1); break;
        }
    }
}
