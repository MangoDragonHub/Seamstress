using System.ComponentModel;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Qt.Quick;
using Seamstress.Core;
using Seamstress.Core.Editing;
using Seamstress.Core.Geometry;
using Seamstress.Core.IO;
using Seamstress.Core.Model;
using Seamstress.Core.Simulation;

namespace Seamstress.App;

/// <summary>
/// The single object the QML user interface talks to (as the "App" singleton). It forwards user actions to the
/// workspace and tells the UI when to refresh; structured data crosses the boundary as small JSON strings.
/// </summary>
[QmlElement(Name = "App", Singleton = true)]
public partial class AppController : INotifyPropertyChanged
{
    internal static StartupOptions Startup { get; set; } = new();

    private readonly Workspace _workspace = new();
    private readonly PatternEditor _editor;
    private readonly SimulationController _simulation;
    private readonly ViewportSync _viewport = new();
    private readonly ReferenceImageCache _referenceImages = new();
    private readonly AppSettings _settings = AppSettings.Load();

    private Avatar? _avatar;
    private string _avatarKey = "";
    private Task<Avatar?>? _avatarTask;
    private string _avatarTaskKey = "";
    private int _avatarRevision;
    private Avatar? _outlineAvatar;
    private string _outlineJson = "[]";
    private bool _showBodyOutline = true;

    private int _sceneRevision, _layersRevision, _selectionRevision, _viewportRevision, _errorRevision;
    private string _status = "";
    private string _simInfo = "";
    private string _lastError = "";
    private bool _simulateAll;
    private bool _pinBrush;
    private bool _refreshQueued;
    private bool _startWhenAvatarReady;

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppController()
    {
        Lang.Current = Startup.Language ?? _settings.Language;
        AppLog.Write($"Interface language: {Lang.Current}");
        AppLog.Write($"Theme: {_settings.Theme}; units: {_settings.Units}");
        _status = Lang.T("Ready");
        _editor = new PatternEditor(_workspace);
        // Bands start a round width in the units shown: 3 cm or 1¼ in.
        _editor.InsetWidth = Imperial ? 3.175f : PatternEditor.DefaultInsetWidth;
        _editor.MirrorNewPieces = _settings.MirrorNewPieces;
        _simulation = new SimulationController(_workspace, () => _avatar);
        _simulation.SetPinchSymmetry(PinchMirrorAxes);
        // The OpenGL compute solver handles the no-self-collision case by default and leaves cloth-to-cloth contact
        // on the CPU. Set SEAMSTRESS_GPU=1 to also let it try contacts (experimental) or SEAMSTRESS_GPU=0 to disable it.
        string gpu = Environment.GetEnvironmentVariable("SEAMSTRESS_GPU") ?? "";
        ClothSolver.UseGpu = gpu != "0";
        ClothSolver.GpuWithSelfCollision = gpu == "1";
        _workspace.History.Changed += OnDocumentChanged;
        _workspace.SelectionChanged += OnDocumentChanged;
        _editor.Changed += () => SceneRevision++;
        _editor.CutMade += outcome =>
        {
            StatusText = outcome.Problem ?? (outcome.SourcePieces == 1
                ? Lang.F("Cut the piece into {0} pieces.", outcome.Pieces.Count)
                : Lang.F("Cut {0} pieces into {1} pieces.", outcome.SourcePieces, outcome.Pieces.Count));
        };
        _editor.SewMade += count => StatusText = count switch
        {
            0 => Lang.T("Select at least two edges or internal lines to sew."),
            1 => Lang.T("Sewed one pair of edges."),
            _ => Lang.F("Sewed {0} pairs of edges.", count),
        };
        _editor.InternalLineMade += problem => StatusText = problem ?? Lang.T("Added an internal line.");
        if (_settings.DetectMakeHuman())
            TrySaveSettings();
        InitTheme();
        ApplyStartupOptions();
        EnsureAvatar();
    }

    private void Notify([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void OnDocumentChanged()
    {
        // Several model events often arrive for one user action; the UI re-reads everything once.
        if (_refreshQueued)
            return;
        _refreshQueued = true;
        try
        {
            SceneRevision++;
            LayersRevision++;
            SelectionRevision++;
            ViewportRevision++;
            Notify(nameof(WindowTitle));
            Notify(nameof(CanUndo));
            Notify(nameof(CanRedo));
            Notify(nameof(UndoText));
            Notify(nameof(RedoText));
            Notify(nameof(Dirty));
            Notify(nameof(Simulating));
            Notify(nameof(HasFile));
            Notify(nameof(AvatarType));
            Notify(nameof(PinSelectionCount));
            Notify(nameof(SymmetryAxis));
            EnsureAvatar();
        }
        finally
        {
            _refreshQueued = false;
        }
    }

    // ---------------------------------------------------------------- observable state

    public int SceneRevision { get => _sceneRevision; private set { _sceneRevision = value; Notify(); } }
    public int LayersRevision { get => _layersRevision; private set { _layersRevision = value; Notify(); } }
    public int SelectionRevision { get => _selectionRevision; private set { _selectionRevision = value; Notify(); } }
    public int ViewportRevision { get => _viewportRevision; private set { _viewportRevision = value; Notify(); } }
    public int ErrorRevision { get => _errorRevision; private set { _errorRevision = value; Notify(); } }

    /// <summary>Goes up when the avatar was built or replaced, so the 2D view reads its outline again.</summary>
    public int AvatarRevision { get => _avatarRevision; private set { _avatarRevision = value; Notify(); } }

    public string WindowTitle
    {
        get
        {
            string name = _workspace.FilePath != null ? Path.GetFileName(_workspace.FilePath) : Lang.T("Untitled");
            return (_workspace.History.IsDirty ? "● " : "") + name + " — Seamstress";
        }
    }

    public bool Dirty => _workspace.History.IsDirty;
    public bool HasFile => _workspace.FilePath != null;
    public bool CanUndo => _workspace.History.CanUndo || _simulation.IsRunning;
    public bool CanRedo => _workspace.History.CanRedo;
    public string UndoText => _workspace.History.CanUndo ? Lang.F("Undo {0}", _workspace.History.UndoName) : Lang.T("Undo");
    public string RedoText => _workspace.History.CanRedo ? Lang.F("Redo {0}", _workspace.History.RedoName) : Lang.T("Redo");
    public bool Simulating => _simulation.IsRunning;

    public string StatusText { get => _status; private set { _status = value; Notify(); } }
    public string SimInfo { get => _simInfo; private set { if (_simInfo != value) { _simInfo = value; Notify(); } } }
    public string LastError { get => _lastError; private set { _lastError = value; Notify(); } }

    public string Tool
    {
        get => _editor.Tool.ToString();
        set
        {
            if (Enum.TryParse<PatternTool>(value, out var tool) && tool != _editor.Tool)
            {
                _editor.Tool = tool;
                Notify();
                StatusText = _editor.Hint;
            }
        }
    }

    public bool UvMode
    {
        get => _editor.UvMode;
        set
        {
            if (_editor.UvMode == value)
                return;
            _editor.UvMode = value;
            Notify();
            StatusText = _editor.Hint;
        }
    }

    /// <summary>When set, the Simulate button drives every visible garment instead of only the active one.</summary>
    public bool SimulateAll
    {
        get => _simulateAll;
        set { if (_simulateAll != value) { _simulateAll = value; Notify(); } }
    }

    /// <summary>The 3D pin brush: clicks and drags choose cloth vertices instead of pieces.</summary>
    public bool PinBrush
    {
        get => _pinBrush;
        set
        {
            if (_pinBrush == value)
                return;
            _pinBrush = value;
            if (!value)
                _workspace.ClearPinSelection();
            Notify();
            StatusText = value
                ? Lang.T("Pin: click cloth vertices, or drag a box around them  ·  Right-click: Pin menu")
                : _editor.Hint;
        }
    }

    public int PinSelectionCount => _workspace.PinSelectionCount;

    public string CheckerTexture => _viewport.CheckerUrl;
    public string GizmoArrow => _viewport.ArrowUrl;
    public string GizmoRing => _viewport.RingUrl;

    /// <summary>Topology overlay in the 3D view: draws the outline of every face.</summary>
    public bool ShowWire
    {
        get => _viewport.ShowWire;
        set
        {
            if (_viewport.ShowWire == value)
                return;
            _viewport.ShowWire = value;
            Notify();
            ViewportRevision++;
        }
    }
    public string Renderer => Lang.T(Startup.RendererDescription);

    /// <summary>The application version from Directory.Build.props, without the source revision the SDK appends.</summary>
    public string Version { get; } = (System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(AppController).Assembly)?.InformationalVersion ?? "").Split('+')[0];
    public string StartupScreenshot => Startup.Screenshot ?? "";
    public string StartupView => Startup.View;
    public bool StartupSmoke => Startup.Smoke;
    public int StartupWidth => Startup.Width;
    public int StartupHeight => Startup.Height;

    /// <summary>Writes a line to standard error and to this session's log; used by the automated UI check.</summary>
    public void Log(string message)
    {
        Console.Error.WriteLine(message);
        AppLog.Write(message);
    }

    private void Fail(string action, Exception e)
    {
        LastError = $"{action}\n\n{e.Message}";
        StatusText = action;
        ErrorRevision++;
        AppLog.Write($"{action}\n{e}");
    }

    private void Fail(string message)
    {
        LastError = message;
        ErrorRevision++;
        AppLog.Write(message);
    }

    private void TrySaveSettings()
    {
        try
        {
            _settings.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusText = Lang.F("Could not save preferences: {0}", e.Message);
            AppLog.Write($"Could not save preferences: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- keyboard shortcuts

    private int _keysRevision;
    /// <summary>Goes up whenever the shortcuts change, so the interface reads them again.</summary>
    public int KeysRevision { get => _keysRevision; private set { _keysRevision = value; Notify(); } }

    /// <summary>Every command as {id, group, name, keys, defaults, keyboard, mouse, wheel, scope}, in menu order.</summary>
    public string KeyBindingsJson()
        => JsonSerializer.Serialize(KeyBindings.Commands.Select(c => new
        {
            id = c.Id,
            group = Lang.T(c.Group),
            name = Lang.T(c.Name),
            keys = KeyBindings.For(_settings, c.Id),
            defaults = c.Defaults,
            keyboard = (c.Inputs & KeyInput.Keyboard) != 0,
            mouse = (c.Inputs & KeyInput.Mouse) != 0,
            wheel = (c.Inputs & KeyInput.Wheel) != 0,
            scope = c.Scope ?? "",
        }));

    /// <summary>The first key of a command, for menus and tooltips; empty when it has none.</summary>
    public string KeyText(string id) => KeyBindings.For(_settings, id).FirstOrDefault() ?? "";

    /// <summary>Every key of a command, as a JSON array; the views read their camera gestures with it.</summary>
    public string KeysJson(string id) => JsonSerializer.Serialize(KeyBindings.For(_settings, id));

    /// <summary>Whether a command answers to a mouse press or wheel turn, with the exact modifiers.</summary>
    public bool GestureMatches(string id, string button, bool ctrl, bool alt, bool shift, bool meta,
        int wheelX, int wheelY)
        => KeyBindings.Matches(KeyBindings.For(_settings, id), button, ctrl, alt, shift, meta, wheelX, wheelY);

    /// <summary>The one global command bound to a mouse press, or empty when none or more than one is.</summary>
    public string GlobalMouseCommand(string button, bool ctrl, bool alt, bool shift, bool meta)
        => KeyBindings.GlobalMouseCommand(_settings, button, ctrl, alt, shift, meta) ?? "";

    /// <summary>The mouse buttons global shortcuts use, as a JSON array, so the interface intercepts only those.</summary>
    public string GlobalMouseButtonsJson() => JsonSerializer.Serialize(KeyBindings.GlobalMouseButtons(_settings));

    private static Dictionary<string, string[]> ParseKeys(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string[]>>(json) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    /// <summary>Keys given to more than one command in a set of choices ({id: [keys]}), as [{key, names}].</summary>
    public string KeyConflicts(string json)
        => JsonSerializer.Serialize(KeyBindings.Conflicts(ParseKeys(json)).Select(c => new { key = c.Key, names = c.Commands.Select(Lang.T) }));

    /// <summary>Stores the shortcuts chosen in Preferences ({id: [keys]}).</summary>
    public void SaveKeyBindings(string json)
    {
        KeyBindings.Save(_settings, ParseKeys(json));
        TrySaveSettings();
        KeysRevision++;
    }

    // ---------------------------------------------------------------- 2D viewport

    public string PatternScene() => _editor.SceneJson(_settings.TextureResolution);

    /// <summary>Whether the faded front view of the avatar is drawn behind the pattern.</summary>
    public bool ShowBodyOutline
    {
        get => _showBodyOutline;
        set
        {
            if (_showBodyOutline == value)
                return;
            _showBodyOutline = value;
            Notify();
        }
    }

    /// <summary>Whether reference images are drawn behind the pattern.</summary>
    public bool ShowReferences
    {
        get => _editor.ShowReferences;
        set
        {
            if (_editor.ShowReferences == value)
                return;
            _editor.ShowReferences = value;
            Notify();
        }
    }

    /// <summary>Whether pieces drawn with the shape tools are created with a linked mirrored copy.</summary>
    public bool MirrorNewPieces
    {
        get => _editor.MirrorNewPieces;
        set
        {
            if (_editor.MirrorNewPieces == value)
                return;
            _editor.MirrorNewPieces = value;
            _settings.MirrorNewPieces = value;
            TrySaveSettings();
            Notify();
            StatusText = value
                ? Lang.T("New pieces will be mirrored across the garment's symmetry axis.")
                : Lang.T("New pieces will no longer be mirrored.");
        }
    }

    /// <summary>Adds a picture behind the pattern, centred where the 2D view is looking; sizes are in pattern centimetres.</summary>
    public void AddReferenceImage(string fileUrl, double centreX, double centreY, double maxWidth, double maxHeight)
    {
        string path = LocalPath(fileUrl);
        string name = Path.GetFileName(path);
        if (!File.Exists(path) || ImageSize.TryRead(path) is not { } pixels)
        {
            Fail(Lang.F("Could not read the image {0}.", name));
            return;
        }
        float fitWidth = float.IsFinite((float)maxWidth) ? Math.Clamp((float)maxWidth, 1, 500) : 60;
        float fitHeight = float.IsFinite((float)maxHeight) ? Math.Clamp((float)maxHeight, 1, 500) : 60;
        float scale = MathF.Min(fitWidth / pixels.Width, fitHeight / pixels.Height);
        // The window is already showing the pattern, so make sure the new reference can be positioned right away.
        if (_editor.UvMode)
            UvMode = false;
        if (_editor.Tool != PatternTool.Select)
            Tool = "Select";
        _referenceImages.Url(path); // WebP pictures are decoded to a PNG cache before the view first asks for them.
        _workspace.AddReference(path, Path.GetFileNameWithoutExtension(path),
            new Vector2((float)centreX, (float)centreY), pixels.Width * scale, pixels.Height * scale);
        StatusText = Lang.T("Reference image added.");
    }

    public void SelectReference(string referenceId)
    {
        // The handles only appear with the Select tool; choosing a reference from the menu should show them.
        if (_editor.Tool != PatternTool.Select)
            Tool = "Select";
        _workspace.SelectReference(referenceId);
    }

    public void RemoveAllReferences() => _workspace.RemoveAllReferences();

    public void SetReferenceValue(string key, double value) => _workspace.SetReferenceValue(key, (float)value);

    public void SetReferenceVisible(string referenceId, bool visible) => _workspace.SetReferenceVisible(referenceId, visible);

    public void SetReferenceLocked(string referenceId, bool locked) => _workspace.SetReferenceLocked(referenceId, locked);

    /// <summary>URL the 2D canvas loads a reference image from.</summary>
    public string ReferenceUrl(string path)
    {
        if (string.IsNullOrEmpty(path))
            return "";
        try
        {
            return _referenceImages.Url(Path.GetFullPath(LocalPath(path)));
        }
        catch (Exception e) when (e is UriFormatException or ArgumentException or NotSupportedException)
        {
            return "";
        }
    }

    /// <summary>
    /// The current avatar's outline as seen from the front, in pattern centimetres: a list of loops
    /// ([[x,y,…],…]), the first one outermost. The outline is traced once per avatar.
    /// </summary>
    public string BodyOutline()
    {
        if (ReferenceEquals(_avatar, _outlineAvatar))
            return _outlineJson;
        _outlineAvatar = _avatar;
        _outlineJson = _avatar == null ? "[]" : OutlineJson(Silhouette.FrontOutline(_avatar.Mesh));
        return _outlineJson;
    }

    private static string OutlineJson(List<Vector2[]> loops)
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < loops.Count; i++)
        {
            if (i > 0)
                sb.Append(',');
            sb.Append('[');
            for (int k = 0; k < loops[i].Length; k++)
            {
                if (k > 0)
                    sb.Append(',');
                sb.Append(loops[i][k].X.ToString("0.##", CultureInfo.InvariantCulture)).Append(',');
                sb.Append(loops[i][k].Y.ToString("0.##", CultureInfo.InvariantCulture));
            }
            sb.Append(']');
        }
        return sb.Append(']').ToString();
    }

    /// <summary>Shift is held in the 2D view: the drawing tools keep their proportions and moving points or pieces snaps to the grid (see PatternEditor.Constrain).</summary>
    public bool Constrain
    {
        get => _editor.Constrain;
        set
        {
            if (_editor.Constrain == value)
                return;
            // Constrained polygon sides come out as round numbers in the units being shown: 1 cm or 1/4 in.
            _editor.LengthStep = Imperial ? 0.635f : 1f;
            _editor.Constrain = value;
            Notify();
        }
    }

    /// <summary>Size in centimetres of the squares the 2D grid is showing at its current zoom (see PatternEditor.GridStep).</summary>
    public double PatternGridStep
    {
        get => _editor.GridStep;
        set
        {
            if (Math.Abs(_editor.GridStep - value) < 1e-6)
                return;
            _editor.GridStep = (float)value;
            Notify();
        }
    }

    public void PointerDown(double x, double y, double tolerance, bool additive)
        => _editor.PointerDown(new Vector2((float)x, (float)y), (float)tolerance, additive);

    public void PointerMove(double x, double y, double tolerance)
        => _editor.PointerMove(new Vector2((float)x, (float)y), (float)tolerance);

    public void PointerUp(double x, double y) => _editor.PointerUp(new Vector2((float)x, (float)y));

    public void DoubleClick(double x, double y, double tolerance, bool additive)
    {
        var before = _editor.Tool;
        _editor.DoubleClick(new Vector2((float)x, (float)y), (float)tolerance, additive);
        // Double-clicking a piece switches to Transform Points.
        if (_editor.Tool != before)
        {
            Notify(nameof(Tool));
            StatusText = _editor.Hint;
        }
    }

    /// <summary>
    /// Right-click in the 2D view: the piece under the pointer becomes the selection unless it already belongs to
    /// it; with no piece there, a reference image behind the pattern is selected instead.
    /// </summary>
    public void ContextSelect(double x, double y)
    {
        var point = new Vector2((float)x, (float)y);
        if (_editor.HitPiece(point) is { } piece)
        {
            if (_editor.HitInternalLine(point, 0.5f) is { } line)
            {
                _workspace.SelectInternalLine(line.Piece.Id, line.Line.Id);
                return;
            }
            if (!_workspace.SelectedPieces.Contains(piece.Id))
                _workspace.SelectPiece(piece.Id);
            return;
        }
        _editor.SelectReferenceAt(point);
    }

    /// <summary>Right-click in the 3D view, as <see cref="ContextSelect"/>.</summary>
    public void ContextSelectIn3D(string pieceId)
    {
        if (!string.IsNullOrEmpty(pieceId) && !_workspace.SelectedPieces.Contains(pieceId))
            _workspace.SelectPiece(pieceId);
    }

    public void CancelTool()
    {
        _editor.Cancel();
        StatusText = _editor.Hint;
    }

    public void ConfirmTool()
    {
        if (_editor.Tool == PatternTool.InsetBand)
            ApplyInset();
        else
            _editor.Confirm();
    }

    /// <summary>Width of the bands the Inset Band tool cuts, in centimetres.</summary>
    public double InsetWidth
    {
        get => _editor.InsetWidth;
        set
        {
            _editor.InsetWidth = (float)value;
            Notify();
        }
    }

    /// <summary>Inset Band: cuts the bands previewed in the 2D view off their pieces, or says why it cannot.</summary>
    public void ApplyInset()
    {
        var edges = _editor.InsetEdges;
        if (edges.Count == 0)
        {
            StatusText = Lang.T("Click the edges to cut a band from.");
            return;
        }
        if (_editor.InsetProblem is { } problem)
        {
            StatusText = problem;
            return;
        }
        string name = _workspace.Document.FindPiece(edges[0].PieceId)?.Name ?? "";
        var created = _editor.ApplyInset();
        StatusText = created.Count switch
        {
            0 => _editor.Hint,
            1 => Lang.F("Cut the band “{0}” from “{1}”; it is sewn to it along the cut.", created[0].Name, name),
            _ => Lang.F("Cut {0} bands; each is sewn to the piece it was cut from.", created.Count),
        };
    }

    /// <summary>While a rip stroke is drawn, a running simulation lets the grabbed cloth follow the hand.</summary>
    public bool RipPullBegin(double x, double y, double z)
    {
        if (!_simulation.IsRunning)
            return false;
        _simulation.BeginPinch(new Vector3((float)x, (float)y, (float)z));
        return true;
    }

    public void RipPullMove(double x, double y, double z)
    {
        if (_simulation.IsRunning)
            _simulation.MovePinch(new Vector3((float)x, (float)y, (float)z));
    }

    public void RipPullEnd()
    {
        if (_simulation.IsRunning)
            _simulation.EndPinch();
    }

    /// <summary>Rips a piece along a stroke drawn on its 3D surface; the points are [x, y, z] triples in metres.</summary>
    public void Rip(string pieceId, string pointsJson)
    {
        var points = new List<Vector3>();
        try
        {
            using var json = JsonDocument.Parse(pointsJson);
            if (json.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var point in json.RootElement.EnumerateArray())
                {
                    if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() < 3)
                        continue;
                    points.Add(new Vector3(point[0].GetSingle(), point[1].GetSingle(), point[2].GetSingle()));
                }
            }
        }
        catch (JsonException)
        {
            return;
        }
        if (points.Count < 2)
        {
            StatusText = Lang.T("Drag across a piece of cloth to rip it.");
            return;
        }
        var outcome = _workspace.RipPiece(pieceId, points);
        StatusText = outcome.Problem ?? Lang.F("Ripped the piece into {0} pieces.", outcome.Pieces.Count);
    }

    // ---------------------------------------------------------------- 3D viewport

    public string ViewportModels() => _viewport.Sync(_workspace, _avatar);

    public void SelectIn3D(string pieceId, bool additive)
    {
        if (string.IsNullOrEmpty(pieceId))
            _workspace.ClearSelection();
        else
            _workspace.SelectPiece(pieceId, additive);
    }

    /// <summary>Makes the garment under the pointer the one Simulate acts on, without clearing a brush selection.</summary>
    public void Activate3D(string pieceId)
    {
        if (_workspace.Document.GarmentOfPiece(pieceId) is { } garment)
            _workspace.SetActiveGarment(garment.Id);
    }

    // ---------------------------------------------------------------- pinning

    /// <summary>Brush click: selects the cloth vertex nearest to the point picked in the 3D view.</summary>
    public void PinClick(string pieceId, double x, double y, double z, bool additive)
    {
        if (!_pinBrush)
            return;
        var garment = _workspace.Document.GarmentOfPiece(pieceId);
        if (garment == null)
            return;
        var piece = garment.FindPiece(pieceId);
        var mesh = _workspace.MeshFor(garment).Find(pieceId);
        if (piece == null || mesh == null)
            return;
        var positions = Mesher.CurrentPositions(piece, mesh);
        var point = new Vector3((float)x, (float)y, (float)z);
        int nearest = -1;
        float best = float.MaxValue;
        for (int i = 0; i < positions.Length; i++)
        {
            float distance = Vector3.DistanceSquared(positions[i], point);
            if (distance < best)
            {
                best = distance;
                nearest = i;
            }
        }
        if (nearest < 0)
        {
            if (!additive)
                _workspace.ClearPinSelection();
            return;
        }
        _workspace.SetActiveGarment(garment.Id);
        if (additive)
            _workspace.TogglePinVertex(pieceId, nearest);
        else
            _workspace.SelectPinVertices(pieceId, new[] { nearest }, false);
    }

    /// <summary>The vertices of one piece as [x,y,z,nx,ny,nz,...], for the brush's box selection.</summary>
    public string PinVertices(string pieceId)
    {
        var garment = _workspace.Document.GarmentOfPiece(pieceId);
        if (garment == null)
            return "[]";
        var piece = garment.FindPiece(pieceId);
        var mesh = _workspace.MeshFor(garment).Find(pieceId);
        if (piece == null || mesh == null)
            return "[]";
        var positions = Mesher.CurrentPositions(piece, mesh);
        var normals = Mesher.ComputeNormals(positions, mesh.ShownTriangles(piece.FlipNormals));
        var sb = new StringBuilder(positions.Length * 64);
        sb.Append('[');
        for (int i = 0; i < positions.Length; i++)
        {
            if (i > 0)
                sb.Append(',');
            var p = positions[i];
            var n = normals[i];
            sb.Append(p.X.ToString("0.#####", CultureInfo.InvariantCulture)).Append(',')
              .Append(p.Y.ToString("0.#####", CultureInfo.InvariantCulture)).Append(',')
              .Append(p.Z.ToString("0.#####", CultureInfo.InvariantCulture)).Append(',')
              .Append(n.X.ToString("0.#####", CultureInfo.InvariantCulture)).Append(',')
              .Append(n.Y.ToString("0.#####", CultureInfo.InvariantCulture)).Append(',')
              .Append(n.Z.ToString("0.#####", CultureInfo.InvariantCulture));
        }
        return sb.Append(']').ToString();
    }

    public void PinBoxSelect(string pieceId, string indices, bool additive)
    {
        if (!_pinBrush)
            return;
        var garment = _workspace.Document.GarmentOfPiece(pieceId);
        var mesh = garment == null ? null : _workspace.MeshFor(garment).Find(pieceId);
        if (garment == null || mesh == null)
            return;
        var vertices = new List<int>();
        foreach (string part in indices.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                && index >= 0 && index < mesh.VertexCount)
                vertices.Add(index);
        }
        _workspace.SetActiveGarment(garment.Id);
        _workspace.SelectPinVertices(pieceId, vertices, additive);
    }

    public void ClearPinSelection() => _workspace.ClearPinSelection();

    public void PinSelectedVertices()
    {
        int count = _workspace.PinSelectedVertices();
        StatusText = count == 0 ? Lang.T("No vertices selected")
            : count == 1 ? Lang.T("Pinned 1 vertex")
            : Lang.F("Pinned {0} vertices", count);
    }

    public void UnpinSelectedVertices()
    {
        bool hadSelection = PinSelectionCount > 0;
        int count = _workspace.UnpinSelectedVertices();
        StatusText = count == 0 ? (hadSelection ? Lang.T("No pins to remove") : Lang.T("No vertices selected"))
            : count == 1 ? Lang.T("Unpinned 1 vertex")
            : Lang.F("Unpinned {0} vertices", count);
    }

    public void UnpinAll()
    {
        int count = _workspace.UnpinAll();
        StatusText = count == 0 ? Lang.T("No pins to remove")
            : count == 1 ? Lang.T("Unpinned 1 vertex")
            : Lang.F("Unpinned {0} vertices", count);
    }

    // Move/rotate handles in the 3D view. Offsets and angles are totals since the drag began.
    public bool GizmoBegin()
    {
        if (_simulation.IsRunning)
            StopSimulation();
        return _workspace.BeginPlacementEdit();
    }

    public void GizmoMove(double x, double y, double z, bool snap)
        => _workspace.ApplyPlacementEdit(new Vector3((float)x, (float)y, (float)z), Quaternion.Identity, snap ? (float)(SnapStepCm / 100) : 0);

    public void GizmoRotate(string axis, double degrees)
    {
        var direction = axis == "x" ? Vector3.UnitX : axis == "y" ? Vector3.UnitY : Vector3.UnitZ;
        _workspace.ApplyPlacementEdit(Vector3.Zero, Quaternion.CreateFromAxisAngle(direction, (float)(degrees * Math.PI / 180)));
    }

    public bool GizmoBeginScale()
    {
        if (_simulation.IsRunning)
            StopSimulation();
        return _workspace.BeginPlacementEdit(_workspace.SelectedColliderId != null ? null
            : _workspace.SelectedPieces.Count == 1 ? Lang.T("Scale piece") : Lang.T("Scale pieces"));
    }

    /// <summary>Scale handles: <paramref name="axis"/> is "x", "y" or "z", or anything else to scale evenly.</summary>
    public void GizmoScale(string axis, double factor, bool snap)
    {
        if (snap)
            factor = Math.Round(factor * 10) / 10;
        var direction = axis == "x" ? Vector3.UnitX : axis == "y" ? Vector3.UnitY : axis == "z" ? Vector3.UnitZ : Vector3.Zero;
        _workspace.ApplyPlacementScale(direction, (float)factor);
    }

    public void GizmoEnd() => _workspace.EndPlacementEdit();

    /// <summary>Which handles the gizmos in both views show: "Full", "Move", "Rotate" or "Scale".</summary>
    public string GizmoMode
    {
        get => _editor.GizmoMode.ToString();
        set
        {
            if (!Enum.TryParse<Seamstress.Core.Editing.GizmoMode>(value, out var mode) || mode == _editor.GizmoMode)
                return;
            _editor.GizmoMode = mode;
            Notify();
            StatusText = mode switch
            {
                Seamstress.Core.Editing.GizmoMode.Move => Lang.T("Handles: move"),
                Seamstress.Core.Editing.GizmoMode.Rotate => Lang.T("Handles: rotate"),
                Seamstress.Core.Editing.GizmoMode.Scale => Lang.T("Handles: scale"),
                _ => Lang.T("Handles: move, rotate and scale"),
            };
        }
    }

    // Pinching cloth in the 3D view. If no simulation is running, one is started for the garment that was grabbed
    // and stopped again shortly after the cloth is let go, so the whole pinch is a single undo step.
    private bool _pinchStartedSimulation;
    private bool _pinching;
    private long _pinchStopFrame = -1;
    private const int PinchSettleFrames = 45;

    public bool PinchBegin(string pieceId, double x, double y, double z)
    {
        var garment = _workspace.Document.GarmentOfPiece(pieceId);
        if (garment == null)
            return false;
        if (!_simulation.IsRunning)
        {
            if (_avatarTask != null)
            {
                StatusText = Lang.T("The avatar is still being prepared — try again in a moment.");
                return false;
            }
            if (_workspace.ActiveGarmentId != garment.Id)
                _workspace.SelectPiece(pieceId);
            string? problem = _simulation.Start(_simulateAll, Lang.T("Pinch cloth"));
            if (problem != null)
            {
                StatusText = problem;
                return false;
            }
            _pinchStartedSimulation = true;
            Notify(nameof(Simulating));
            Notify(nameof(CanUndo));
        }
        else if (!_simulation.SimulatedGarments.Contains(garment.Id))
        {
            StatusText = Lang.F("“{0}” is not part of the running simulation, so it cannot be pinched right now.", garment.Name);
            return false;
        }
        _pinching = true;
        _pinchStopFrame = -1;
        _simulation.BeginPinch(new Vector3((float)x, (float)y, (float)z), (float)(PinchRadiusCm / 100));
        StatusText = Lang.T("Pinching — drag to pull the cloth, release to let it settle.");
        return true;
    }

    public void PinchMove(double x, double y, double z)
    {
        if (_pinching)
            _simulation.MovePinch(new Vector3((float)x, (float)y, (float)z));
    }

    public void PinchEnd()
    {
        if (!_pinching)
            return;
        _pinching = false;
        _simulation.EndPinch();
        if (_pinchStartedSimulation)
            _pinchStopFrame = _simulation.Frame + PinchSettleFrames;
        else
            StatusText = Lang.T("Simulating — press Space to stop.");
    }

    /// <summary>Called by a UI timer: applies the newest simulation frame and finishes background avatar loading.</summary>
    public void Tick()
    {
        if (_avatarTask is { IsCompleted: true } task)
        {
            _avatarTask = null;
            if (task.IsCompletedSuccessfully)
            {
                _avatar = task.Result;
                _avatarKey = _avatarTaskKey;
                StatusText = _avatar == null ? Lang.T("No avatar")
                    : _avatar.MakeHuman is { Shaped: false }
                        ? Lang.T("Avatar ready: MakeHuman base mesh as it is on disk (MakeHuman's targets folder was not found next to it, so body shape cannot be changed)")
                        : Lang.F("Avatar ready: {0}", Lang.T(_avatar.Name));
            }
            else
            {
                _avatar = null;
                _avatarKey = _avatarTaskKey;
                Fail(Lang.T("Could not load the avatar."), task.Exception?.GetBaseException() ?? new Exception(Lang.T("Unknown error")));
            }
            ViewportRevision++;
            AvatarRevision++;
            EnsureAvatar();
            if (_startWhenAvatarReady && _avatarTask == null)
            {
                _startWhenAvatarReady = false;
                StartSimulation();
            }
        }

        if (!_simulation.IsRunning)
        {
            _pinchStartedSimulation = false;
            _pinchStopFrame = -1;
            return;
        }
        if (_pinchStartedSimulation && !_pinching && _pinchStopFrame >= 0 && _simulation.Frame >= _pinchStopFrame)
        {
            // The cloth has had a moment to settle after the pinch that started this run.
            _simulation.Pump();
            StopSimulation();
            StatusText = Lang.T("Pinch applied. Ctrl+Z undoes it.");
            return;
        }
        if (_simulation.Pump())
        {
            ViewportRevision++;
            SimInfo = Lang.F("Simulating · {0:N0} particles · {1:0.0} ms/step", _simulation.ParticleCount, _simulation.StepMilliseconds);
        }
    }

    // ---------------------------------------------------------------- avatar

    private string AvatarKeyFor(AvatarSettings a) => a.Kind switch
    {
        AvatarKind.None => "none",
        AvatarKind.Mannequin => "mannequin",
        AvatarKind.MakeHuman => $"makehuman|{_settings.MakeHumanBaseMesh}|{a.Gender}|{a.Age}|{a.Muscle}|{a.Weight}|{a.Height}|{a.Proportions}",
        _ => $"obj|{a.Path}|{a.Scale}",
    };

    /// <summary>Starts loading the document's avatar in the background if it is not the one currently shown.</summary>
    private void EnsureAvatar()
    {
        var wanted = _workspace.Document.Avatar.Clone();
        string key = AvatarKeyFor(wanted);
        if (key == _avatarKey || _avatarTask != null)
            return;
        _avatarTaskKey = key;
        string baseMesh = _settings.MakeHumanBaseMesh;
        if (wanted.Kind != AvatarKind.None)
            StatusText = Lang.T("Preparing avatar…");
        _avatarTask = Task.Run(() => wanted.Kind switch
        {
            AvatarKind.None => null,
            AvatarKind.Mannequin => Avatar.CreateMannequin(),
            AvatarKind.MakeHuman => File.Exists(baseMesh)
                ? Avatar.FromMakeHumanBase(baseMesh, wanted)
                : throw new FileNotFoundException(Lang.T("The MakeHuman base mesh was not found. Set its location in Preferences.")),
            _ => Avatar.FromObj(wanted.Path ?? throw new FileNotFoundException(Lang.T("No avatar file is set.")), wanted.Scale),
        });
    }

    public string AvatarType => _workspace.Document.Avatar.Kind.ToString();

    /// <summary>The MakeHuman body sliders (0-1 each) as JSON, plus the resulting height once the avatar is loaded.</summary>
    public string AvatarShape()
    {
        var a = _workspace.Document.Avatar;
        float height = _avatar?.MakeHuman != null ? _avatar.Mesh.Bounds().Max.Y * 100f : 0;
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            gender = a.Gender, age = a.Age, muscle = a.Muscle, weight = a.Weight, height = a.Height, proportions = a.Proportions,
            heightCm = MathF.Round(height, 1),
            shaped = _avatar?.MakeHuman?.Shaped ?? true,
            loading = _avatarTask != null,
        });
    }

    public void SetAvatarShape(string key, double value) => _workspace.SetAvatarShape(key, (float)value);
    public void ResetAvatarShape() => _workspace.ResetAvatarShape();

    public void SetAvatar(string kind, string fileUrl, double scale)
    {
        if (!Enum.TryParse<AvatarKind>(kind, out var parsed))
            return;
        if (parsed == AvatarKind.MakeHuman && !File.Exists(_settings.MakeHumanBaseMesh))
        {
            Fail(Lang.T("The MakeHuman base mesh is not linked yet.\n\nOpen File ▸ Preferences and point Seamstress at MakeHuman's base.obj (inside its data/3dobjs folder)."));
            return;
        }
        _workspace.SetAvatar(parsed, string.IsNullOrEmpty(fileUrl) ? null : LocalPath(fileUrl), scale <= 0 ? 1f : (float)scale);
        Notify(nameof(AvatarType));
    }

    // ---------------------------------------------------------------- editing commands

    public void Undo()
    {
        if (_simulation.IsRunning)
        {
            StopSimulation();
            return;
        }
        if (_workspace.History.Undo())
            StatusText = Lang.T("Undone");
    }

    public void Redo()
    {
        if (_workspace.History.Redo())
            StatusText = Lang.T("Redone");
    }

    public void DeleteSelection()
    {
        // With the Transform Points tool, Delete removes the selected points rather than the piece.
        if (!_editor.DeleteSelectedPoints())
            _workspace.DeleteSelection();
    }
    public void Duplicate() => _workspace.DuplicateSelection();
    public void Mirror() => _workspace.MirrorSelection();
    public void InvertNormals() => _workspace.InvertNormals();

    /// <summary>Makes a mirrored copy of each selected piece and keeps the pair linked while either side is edited.</summary>
    public void LinkSymmetry()
    {
        if (_editor.UvMode)
            return;
        var created = _workspace.LinkSymmetry(_workspace.SelectedPieces.ToList(),
            _workspace.ActiveGarment?.SymmetryAxisX ?? 0);
        StatusText = created.Count switch
        {
            0 => Lang.T("Select a piece that is not linked yet to make it a mirrored copy."),
            1 => Lang.T("Linked the piece to a mirrored copy."),
            _ => Lang.F("Linked {0} pieces to mirrored copies.", created.Count),
        };
    }

    /// <summary>Stops syncing the selected pieces with their mirrored copies; both pieces stay.</summary>
    public void BreakSymmetry()
    {
        int linked = _workspace.Document.Garments
            .SelectMany(g => g.SymmetryLinks)
            .Count(l => _workspace.SelectedPieces.Contains(l.SourceId) || _workspace.SelectedPieces.Contains(l.MirrorId));
        if (linked == 0)
        {
            StatusText = Lang.T("Select a linked piece to break its symmetry link.");
            return;
        }
        _workspace.BreakSymmetry(_workspace.SelectedPieces.ToList());
        StatusText = linked == 1
            ? Lang.T("Broke the symmetry link.")
            : Lang.F("Broke {0} symmetry links.", linked);
    }

    /// <summary>The active garment's vertical symmetry axis, in pattern centimetres.</summary>
    public double SymmetryAxis
    {
        get => _workspace.ActiveGarment?.SymmetryAxisX ?? 0;
        set
        {
            if (_workspace.ActiveGarment is { } garment)
                _workspace.SetSymmetryAxis(garment.Id, (float)value);
        }
    }

    /// <summary>Cuts a hole in one selected piece in the shape of another selected piece lying inside it.</summary>
    public void CutHole()
    {
        if (_workspace.PlanCutHole(out var problem) is not { } plan)
        {
            StatusText = problem ?? "";
            return;
        }
        string name = plan.Target.Name;
        var created = _workspace.CutHole();
        StatusText = created.Count == 1
            ? Lang.F("Cut a hole in “{0}”. The cut-out is the new piece “{1}”; sew either it or the piece you cut with to the hole's edges.", name, created[0].Name)
            : Lang.F("Cut {0} holes in “{1}”. The cut-outs are new pieces; sew them or the pieces you cut with to the holes' edges.", created.Count, name);
    }
    public void Rotate(double degrees) => _workspace.RotateSelection((float)degrees);
    public void SelectAll()
    {
        if (_editor.SelectAllPoints())
            return;
        if (_workspace.ActiveGarment is { } garment)
            _workspace.SelectLayer(garment.Id);
    }

    public void AddGarment() => _workspace.AddGarment();

    public void AddTemplate(string name)
    {
        _workspace.AddTemplate(name, _avatar?.Mesh.Bounds().Max.Y ?? Templates.ReferenceBodyHeight);
        StatusText = Lang.F("Added {0}. Press Simulate to sew and drape it.", Lang.T(name));
    }

    public string TemplateNames() => string.Join("|", Templates.Names);

    public void AddCollisionForm(string shape)
    {
        if (Enum.TryParse<CollisionShape>(shape, true, out var kind))
            _workspace.AddCollisionForm(kind);
    }

    public void SelectCollider(string id) => _workspace.SelectCollider(id);

    public void UpdateCollisionForm(string id, string name, double x, double y, double z,
        double rx, double ry, double rz, double sx, double sy, double sz, double friction, string garmentId, bool visible, bool collides)
        => _workspace.UpdateCollisionForm(id, name, new Vector3((float)x, (float)y, (float)z),
            new Vector3((float)rx, (float)ry, (float)rz), new Vector3((float)sx, (float)sy, (float)sz),
            (float)friction, string.IsNullOrEmpty(garmentId) ? null : garmentId, visible, collides);

    public void FitCollisionForm(string id) => _workspace.FitCollisionForm(id);

    public void DeleteCollisionForm(string id) => _workspace.DeleteCollisionForm(id);

    public void AddGroup() => _workspace.AddGroup();
    public void GroupSelection()
    {
        if (_workspace.GroupSelection() == null)
            StatusText = Lang.T("Select one or more pieces of the same garment to group them.");
    }

    public void Ungroup(string groupId) => _workspace.Ungroup(groupId);
    public void MoveToGroup(string id, string groupId) => _workspace.MoveToGroup(id, string.IsNullOrEmpty(groupId) ? null : groupId);
    /// <summary>Moves a layer, and the rest of the selected pieces when it is one of them.</summary>
    public void MoveLayer(string id, string garmentId, string groupId, string beforeId) => _workspace.MoveLayers(
        _workspace.LayersToMove(id), string.IsNullOrEmpty(garmentId) ? null : garmentId,
        string.IsNullOrEmpty(groupId) ? null : groupId, string.IsNullOrEmpty(beforeId) ? null : beforeId);
    public int LayersToMoveCount(string id) => _workspace.LayersToMove(id).Count;
    public void Rename(string id, string name) => _workspace.Rename(id, name);
    public void SetVisible(string id, bool visible) => _workspace.SetVisible(id, visible);
    public void SetExpanded(string id, bool expanded) => _workspace.SetExpanded(id, expanded);
    public void SelectLayer(string id, bool additive) => _workspace.SelectLayer(id, additive);
    public void DeleteLayer(string id) => _workspace.DeleteLayer(id);

    public void ReverseSeam()
    {
        if (_workspace.SelectedSeamId is { } id)
            _workspace.ReverseSeam(id);
    }

    public void StraightenEdges()
    {
        foreach (var piece in _workspace.SelectedPieceObjects().ToList())
        {
            for (int e = 0; e < piece.EdgeCount; e++)
            {
                if (piece.PointAt(e).Curve != null)
                    _workspace.StraightenEdge(piece.Id, e);
            }
        }
    }

    // ---------------------------------------------------------------- properties

    public void SetPieceValue(string key, double value) => _workspace.SetPieceValue(key, (float)value);
    public void SetPreset(string preset) => _workspace.SetPhysicsPreset(preset);

    public void SetParticleDistance(double value)
    {
        if (_workspace.ActiveGarment is { } garment)
            _workspace.SetGarmentParticleDistance(garment.Id, (float)value);
    }

    public void SetSubdivided(bool value)
    {
        if (_workspace.ActiveGarment is { } garment)
            _workspace.SetGarmentSubdivided(garment.Id, value);
    }

    public void SetSimulateWithOthers(string garmentId, bool value) => _workspace.SetSimulateWithOthers(garmentId, value);
    public void SetGarmentInflation(double value)
    {
        if (_workspace.ActiveGarment is { } garment)
            _workspace.SetGarmentInflation(garment.Id, (float)value);
    }
    public void SetGarmentThicknessEnabled(string garmentId, bool enabled) => _workspace.SetGarmentThicknessEnabled(garmentId, enabled);
    public void SetGarmentThickness(string garmentId, double millimetres) => _workspace.SetGarmentThickness(garmentId, (float)millimetres);

    public void SetTopology(string topology)
    {
        if (_workspace.ActiveGarment is { } garment)
            _workspace.SetTopology(garment.Id, topology == "Quads" ? MeshTopology.Quads : MeshTopology.Triangles);
    }
    public void SetSimulationValue(string key, double value) => _workspace.SetSimulationValue(key, (float)value);
    public void SetMaterialValue(string key, double value) => _workspace.SetMaterialValue(key, (float)value);
    public void SetMaterialColor(string color) => _workspace.SetMaterialColor(color.Length > 7 ? "#" + color[^6..] : color);
    public void SetMaterialTexture(string fileUrl) => _workspace.SetMaterialTexture(string.IsNullOrEmpty(fileUrl) ? null : LocalPath(fileUrl));
    public void SetMaterialMap(string kind, string fileUrl) => _workspace.SetMaterialMap(kind, string.IsNullOrEmpty(fileUrl) ? null : LocalPath(fileUrl));
    public void RenameMaterial(string name) => _workspace.RenameMaterial(name);
    public void NewMaterial() => _workspace.NewMaterialForSelection();
    public void AssignMaterial(string id) => _workspace.AssignMaterial(id);

    // ---------------------------------------------------------------- simulation

    public void ToggleSimulation()
    {
        if (_startWhenAvatarReady)
        {
            _startWhenAvatarReady = false;
            StatusText = Lang.T("Simulation cancelled.");
            return;
        }
        if (_simulation.IsRunning)
            StopSimulation();
        else
            StartSimulation();
    }

    private void StartSimulation()
    {
        if (_avatarTask != null)
        {
            // The avatar's collision field is still being built; start as soon as it is ready.
            _startWhenAvatarReady = true;
            StatusText = Lang.T("Preparing the avatar — the simulation starts as soon as it is ready.");
            return;
        }
        string? problem = _simulation.Start(_simulateAll);
        if (problem != null)
        {
            StatusText = problem;
            return;
        }
        var names = _workspace.Document.Garments.Where(g => _simulation.SimulatedGarments.Contains(g.Id)).Select(g => g.Name);
        StatusText = Lang.F("Simulating {0} — press Space to stop.", string.Join(", ", names));
        AppLog.Write($"Simulating: {string.Join(", ", names)}");
        Notify(nameof(Simulating));
        Notify(nameof(CanUndo));
    }

    private void StopSimulation()
    {
        _pinching = false;
        _pinchStartedSimulation = false;
        _pinchStopFrame = -1;
        string? error = _simulation.Stop();
        SimInfo = "";
        Notify(nameof(Simulating));
        if (error != null)
        {
            Fail(Lang.T("The simulation stopped because of an error."), new Exception(error));
        }
        else
        {
            StatusText = Lang.T("Simulation stopped.");
            AppLog.Write("Simulation stopped.");
        }
    }

    public void ResetArrangement()
    {
        if (_simulation.IsRunning)
            StopSimulation();
        _workspace.ResetDrape(wholeGarment: _workspace.SelectedPieces.Count == 0 || _workspace.SelectedLayerId != null);
        StatusText = Lang.T("Pieces returned to their flat arrangement.");
    }

    // ---------------------------------------------------------------- files

    internal static string LocalPath(string urlOrPath)
        => urlOrPath.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? new Uri(urlOrPath).LocalPath : urlOrPath;

    public void NewDocument()
    {
        _workspace.New();
        StatusText = Lang.T("New project");
    }

    public bool Open(string fileUrl)
    {
        string path = LocalPath(fileUrl);
        AppLog.Write($"Opening {path}");
        try
        {
            _workspace.Open(path);
            _settings.AddRecent(path);
            TrySaveSettings();
            StatusText = Lang.F("Opened {0}", Path.GetFileName(path));
            AppLog.Write($"Opened {path}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Fail(Lang.F("Could not open {0}.", Path.GetFileName(path)), e);
            return false;
        }
    }

    public bool Save() => _workspace.FilePath != null && SaveAs(_workspace.FilePath);

    public bool SaveAs(string fileUrl)
    {
        string path = LocalPath(fileUrl);
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            path += GarmentFile.Extension;
        AppLog.Write($"Saving {path}");
        try
        {
            if (_simulation.IsRunning)
                StopSimulation();
            _workspace.Save(path);
            _settings.AddRecent(path);
            TrySaveSettings();
            StatusText = Lang.F("Saved {0}", Path.GetFileName(path));
            AppLog.Write($"Saved {path}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail(Lang.F("Could not save {0}.", Path.GetFileName(path)), e);
            return false;
        }
    }

    public string SuggestedFileName(string extension)
    {
        string name = _workspace.FilePath != null
            ? Path.GetFileName(_workspace.FilePath).Replace(GarmentFile.Extension, "", StringComparison.OrdinalIgnoreCase)
            : (_workspace.ActiveGarment?.Name ?? "garment");
        return ExportScene.SafeName(name) + extension;
    }

    private ExportScene BuildExport(bool weld, bool activeOnly, bool engine = false)
        => BuildExport(weld, activeOnly && _workspace.ActiveGarment is { } active ? new[] { active.Id } : null, engine);

    /// <param name="garmentIds">The garments to export, hidden or not; null exports the visible ones.</param>
    private ExportScene BuildExport(bool weld, IReadOnlyCollection<string>? garmentIds, bool engine = false)
    {
        if (_simulation.IsRunning)
            StopSimulation();
        var options = new ExportOptions
        {
            WeldSeams = weld,
            GarmentIds = garmentIds,
            CorrectInsideOut = engine,
            IncludeThickness = engine,
        };
        var scene = ExportScene.Build(_workspace.Document, _workspace.MeshFor, options);
        if (scene.Meshes.Count == 0)
            throw new InvalidOperationException(Lang.T("There is nothing to export: no visible garment has any pieces."));
        return scene;
    }

    /// <summary>Exports to "obj", "gltf" (.glb or .gltf chosen by the file name) or "fbx".</summary>
    public bool ExportTo(string format, string fileUrl, bool weld, bool activeOnly)
    {
        string path = LocalPath(fileUrl);
        AppLog.Write($"Exporting {format} to {path} (weld seams: {weld}; active garment only: {activeOnly})");
        try
        {
            var scene = BuildExport(weld, activeOnly);
            switch (format)
            {
                case "obj":
                    path = WithExtension(path, ".obj");
                    ObjExporter.Export(scene, path);
                    break;
                case "gltf":
                    path = WithExtension(path, ".glb", ".gltf");
                    GltfExporter.Export(scene, path);
                    break;
                case "fbx":
                    path = WithExtension(path, ".fbx");
                    FbxExporter.Export(scene, path);
                    break;
                default:
                    throw new InvalidOperationException($"Unknown export format '{format}'.");
            }
            int faces = scene.Meshes.Sum(m => format == "gltf" ? m.TriangleCount : m.FaceCount);
            StatusText = Lang.F("Exported {0} garment(s), {1:N0} faces to {2}", scene.Meshes.Count, faces, path);
            AppLog.Write($"Exported {scene.Meshes.Count} garment(s), {faces} faces to {path}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Fail(Lang.T("Export failed."), e);
            return false;
        }
    }

    private static string WithExtension(string path, params string[] allowed)
        => allowed.Any(a => path.EndsWith(a, StringComparison.OrdinalIgnoreCase)) ? path : path + allowed[0];

    // ---------------------------------------------------------------- MakeHuman

    public bool MakeHumanLinked => Directory.Exists(_settings.MakeHumanUserFolder) && File.Exists(_settings.MakeHumanBaseMesh);

    /// <summary>The name the Send to MakeHuman dialog suggests: the active garment's.</summary>
    public string ActiveGarmentName() => _workspace.ActiveGarment?.Name ?? "";

    /// <summary>The name suggested for an asset made of several garments: the project's.</summary>
    public string DocumentName() => _workspace.Document.Name;

    /// <summary>The garments the Send to MakeHuman dialog lists ({id, name, zDepth, visible, active}), in layers order.</summary>
    public string MakeHumanGarmentsJson() => JsonSerializer.Serialize(_workspace.Document.Garments.Select(g => new
    {
        id = g.Id,
        name = g.Name,
        zDepth = g.MakeHumanZDepth,
        visible = g.Visible,
        active = g == _workspace.ActiveGarment,
    }));

    public int MaxMakeHumanZDepth => Garment.MaxMakeHumanZDepth;

    public void SetMakeHumanZDepth(string garmentId, int value) => _workspace.SetMakeHumanZDepth(garmentId, value);

    /// <summary>Where an asset of this name would be written, and whether one is there already ({folder, exists}).</summary>
    public string MakeHumanAssetInfo(string assetName)
    {
        if (_settings.MakeHumanClothesFolder is not { } clothes)
            return JsonSerializer.Serialize(new { folder = "", exists = false });
        string folder = MakeHumanExporter.AssetFolder(clothes, assetName);
        return JsonSerializer.Serialize(new { folder, exists = Directory.Exists(folder) });
    }

    /// <summary>Writes the chosen garments into MakeHuman's clothes library as one asset, bound to the base mesh.</summary>
    /// <param name="assetName">The name MakeHuman lists it under; empty uses the garment's name.</param>
    /// <param name="garmentIds">Ids of the garments to send, separated by "|". The asset takes the highest of their
    /// z_depth values, so it is drawn over anything the outermost of them would be.</param>
    public bool SendToMakeHuman(string assetName, string garmentIds)
    {
        try
        {
            if (_settings.MakeHumanClothesFolder is not { } clothes || !Directory.Exists(_settings.MakeHumanUserFolder))
                throw new InvalidOperationException(Lang.T("MakeHuman is not linked yet. Open File ▸ Preferences and choose MakeHuman's user data folder."));
            var ids = garmentIds.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
            var garments = _workspace.Document.Garments.Where(g => ids.Contains(g.Id)).ToList();
            if (garments.Count == 0)
                throw new InvalidOperationException(Lang.T("Tick at least one garment to send."));
            if (_avatar?.MakeHuman is not { } baseMesh)
                throw new InvalidOperationException(Lang.T("Garments are fitted to MakeHuman's base mesh.\n\nChoose Avatar ▸ MakeHuman Base Mesh, simulate the garment on it, then send it again."));
            var scene = BuildExport(weld: true, garments.Select(g => g.Id).ToArray());
            string name = !string.IsNullOrWhiteSpace(assetName) ? assetName.Trim()
                : garments.Count == 1 ? garments[0].Name : _workspace.Document.Name;
            int zDepth = garments.Max(g => g.MakeHumanZDepth);
            var result = MakeHumanExporter.Export(scene.Meshes, baseMesh, clothes, _settings.Author, _settings.MakeHumanLicense, name, zDepth);
            string launched = "";
            if (!string.IsNullOrWhiteSpace(_settings.MakeHumanCommand) && Startup.AllowLaunch)
                launched = LaunchMakeHuman() ? " " + Lang.T("MakeHuman is starting.") : "";
            StatusText = Lang.F("Sent “{0}” to MakeHuman ({1:N0} vertices): {2}.", name, result.VertexCount, result.Folder) + launched;
            AppLog.Write($"Sent “{name}” to MakeHuman ({string.Join(", ", garments.Select(g => g.Name))}; z_depth {zDepth}; {result.VertexCount} vertices): {result.Folder}");
            LastMakeHumanFolder = result.Folder;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Fail(Lang.T("Could not send the garment to MakeHuman."), e);
            return false;
        }
    }

    public string LastMakeHumanFolder { get; private set; } = "";

    private bool LaunchMakeHuman()
    {
        try
        {
            if (System.Diagnostics.Process.GetProcesses().Any(p => SafeName(p).Contains("makehuman", StringComparison.OrdinalIgnoreCase)))
                return false; // already running; it will pick the garment up on its next start or asset reload
            var info = OperatingSystem.IsWindows()
                ? new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c " + _settings.MakeHumanCommand)
                : new System.Diagnostics.ProcessStartInfo("/bin/sh", new[] { "-c", _settings.MakeHumanCommand });
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            System.Diagnostics.Process.Start(info);
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusText = Lang.F("Could not start MakeHuman: {0}", e.Message);
            return false;
        }
    }

    private static string SafeName(System.Diagnostics.Process p)
    {
        try { return p.ProcessName; }
        catch (InvalidOperationException) { return ""; }
    }

    // ---------------------------------------------------------------- preferences

    public string SettingMakeHumanUserFolder => _settings.MakeHumanUserFolder;
    public string SettingMakeHumanBaseMesh => _settings.MakeHumanBaseMesh;
    public string SettingMakeHumanCommand => _settings.MakeHumanCommand;
    public string SettingRenderer => _settings.Renderer;
    public int SettingTextureResolution => _settings.TextureResolution;
    public string SettingAuthor => _settings.Author;
    public string SettingMakeHumanLicense => _settings.MakeHumanLicense;
    public string SettingUnits => _settings.Units;

    // ---------------------------------------------------------------- language

    private int _languageRevision;
    /// <summary>Goes up whenever the language changes, so every translated text in the interface is read again.</summary>
    public int LanguageRevision { get => _languageRevision; private set { _languageRevision = value; Notify(); } }

    /// <summary>Code of the interface language, e.g. "en" or "ja".</summary>
    public string SettingLanguage => Lang.Current;

    /// <summary>The languages offered in Preferences, as [{code, name}] with each name in its own language.</summary>
    public string LanguagesJson() => JsonSerializer.Serialize(Lang.Languages.Select(l => new { code = l.Code, name = l.NativeName }));

    /// <summary>An English interface text in the current language. QML reads <see cref="LanguageRevision"/> alongside it.</summary>
    public string Tr(string text) => Lang.T(text);

    /// <summary>Shows the interface in a language for this session; Preferences stores the choice before calling it.</summary>
    public void ShowLanguage(string code)
    {
        if (code == Lang.Current)
            return;
        Lang.Current = code;
        // Texts the C# side builds are read again too: titles, undo names, hints, the key list and the panels' JSON.
        Notify(nameof(SettingLanguage));
        Notify(nameof(WindowTitle));
        Notify(nameof(UndoText));
        Notify(nameof(RedoText));
        Notify(nameof(Renderer));
        LanguageRevision++;
        KeysRevision++;
        SceneRevision++;
        LayersRevision++;
        SelectionRevision++;
    }

    /// <summary>The author written into MakeHuman assets when none is set: the login name.</summary>
    public string DefaultAuthor => Environment.UserName;

    /// <summary>Licences offered in Preferences, separated by "|"; any other text can be typed.</summary>
    public string MakeHumanLicenses() => string.Join('|', MakeHumanExporter.Licenses);

    /// <summary>True when lengths are shown in inches. "--units" overrides the saved preference for one run.</summary>
    public bool Imperial => (Startup.Units ?? _settings.Units) == "imperial";

    /// <summary>Spacing of the 3D ground grid, in centimetres.</summary>
    public double GridSizeCm => _settings.GridSize > 0 ? _settings.GridSize : AppSettings.DefaultGridStep(Imperial);

    /// <summary>Step that Shift-dragging a move handle snaps to, in centimetres.</summary>
    public double SnapStepCm => _settings.SnapStep > 0 ? _settings.SnapStep : AppSettings.DefaultGridStep(Imperial);

    /// <summary>Multiplier on how fast the 3D camera follows the mouse (orbiting and panning); 1 is the usual speed.</summary>
    public double MouseSensitivity => _settings.MouseSensitivity;

    public double PinchRadiusCm => Math.Clamp(_settings.PinchRadiusCm, AppSettings.MinPinchRadiusCm, AppSettings.MaxPinchRadiusCm);

    public double MinPinchRadiusCm => AppSettings.MinPinchRadiusCm;

    public double MaxPinchRadiusCm => AppSettings.MaxPinchRadiusCm;

    private PinchSymmetryAxes PinchMirrorAxes
    {
        get
        {
            if (!_settings.PinchSymmetry)
                return PinchSymmetryAxes.None;
            var axes = PinchSymmetryAxes.None;
            if (_settings.PinchSymmetryX)
                axes |= PinchSymmetryAxes.X;
            if (_settings.PinchSymmetryY)
                axes |= PinchSymmetryAxes.Y;
            if (_settings.PinchSymmetryZ)
                axes |= PinchSymmetryAxes.Z;
            return axes;
        }
    }

    /// <summary>Whether Pinch also pulls mirrored patches of cloth.</summary>
    public bool PinchSymmetry
    {
        get => _settings.PinchSymmetry;
        set
        {
            if (_settings.PinchSymmetry == value)
                return;
            _settings.PinchSymmetry = value;
            ApplyPinchSymmetry();
            Notify();
        }
    }

    public bool PinchSymmetryX
    {
        get => _settings.PinchSymmetryX;
        set
        {
            if (_settings.PinchSymmetryX == value)
                return;
            _settings.PinchSymmetryX = value;
            ApplyPinchSymmetry();
            Notify();
        }
    }

    public bool PinchSymmetryY
    {
        get => _settings.PinchSymmetryY;
        set
        {
            if (_settings.PinchSymmetryY == value)
                return;
            _settings.PinchSymmetryY = value;
            ApplyPinchSymmetry();
            Notify();
        }
    }

    public bool PinchSymmetryZ
    {
        get => _settings.PinchSymmetryZ;
        set
        {
            if (_settings.PinchSymmetryZ == value)
                return;
            _settings.PinchSymmetryZ = value;
            ApplyPinchSymmetry();
            Notify();
        }
    }

    private void ApplyPinchSymmetry()
    {
        _simulation.SetPinchSymmetry(PinchMirrorAxes);
        TrySaveSettings();
    }

    /// <summary>The garment's vertical middle, used to place the mirrored Y brush guide.</summary>
    public double PinchMirrorPlaneY(string pieceId)
    {
        var garment = _workspace.Document.GarmentOfPiece(pieceId);
        if (garment == null)
            return 0;
        float min = float.MaxValue;
        float max = float.MinValue;
        foreach (var pieceMesh in _workspace.MeshFor(garment).Pieces)
        {
            var piece = garment.FindPiece(pieceMesh.PieceId);
            if (piece == null)
                continue;
            foreach (var point in Mesher.CurrentPositions(piece, pieceMesh))
            {
                min = MathF.Min(min, point.Y);
                max = MathF.Max(max, point.Y);
            }
        }
        return min <= max ? (min + max) * 0.5f : 0;
    }

    public void StepPinchRadius(int direction)
    {
        double step = Imperial ? 0.25 * 2.54 : 0.5;
        double value = Math.Clamp(PinchRadiusCm + Math.Sign(direction) * step,
            AppSettings.MinPinchRadiusCm, AppSettings.MaxPinchRadiusCm);
        if (Math.Abs(value - PinchRadiusCm) < 1e-9)
            return;
        _settings.PinchRadiusCm = value;
        _simulation.SetPinchRadius((float)(value / 100));
        TrySaveSettings();
        Notify(nameof(PinchRadiusCm));
        string size = Imperial ? (value / 2.54).ToString("0.00") + " in" : value.ToString("0.0") + " cm";
        StatusText = Lang.F("Pinch size: {0}", size);
    }

    public void SavePreferences(string userFolder, string baseMesh, string command, string renderer, int textureResolution, string author, string license,
        string units, double gridSizeCm, double snapStepCm, double pinchRadiusCm, string language, double mouseSensitivity)
    {
        bool baseChanged = _settings.MakeHumanBaseMesh != LocalPath(baseMesh.Trim());
        _settings.MakeHumanUserFolder = LocalPath(userFolder.Trim());
        _settings.MakeHumanBaseMesh = LocalPath(baseMesh.Trim());
        _settings.MakeHumanCommand = command.Trim();
        _settings.Renderer = renderer is "gpu" or "cpu" ? renderer : "auto";
        _settings.TextureResolution = Math.Clamp(textureResolution, 64, 16384);
        _settings.Author = author.Trim();
        _settings.MakeHumanLicense = string.IsNullOrWhiteSpace(license) ? "CC0" : license.Trim();
        _settings.Units = units == "imperial" ? "imperial" : "metric";
        // A value equal to the default is stored as "default", so it follows the units if they change later.
        double standard = AppSettings.DefaultGridStep(_settings.Units == "imperial");
        double Chosen(double cm) => !(cm > 0) || Math.Abs(cm - standard) < 0.01 ? 0 : Math.Clamp(cm, 0.1, 1000);
        _settings.GridSize = Chosen(gridSizeCm);
        _settings.SnapStep = Chosen(snapStepCm);
        _settings.PinchRadiusCm = Math.Clamp(pinchRadiusCm, AppSettings.MinPinchRadiusCm, AppSettings.MaxPinchRadiusCm);
        _simulation.SetPinchRadius((float)(_settings.PinchRadiusCm / 100));
        _settings.MouseSensitivity = Math.Clamp(mouseSensitivity, AppSettings.MinMouseSensitivity, AppSettings.MaxMouseSensitivity);
        Startup.Units = null;
        _settings.Language = Lang.Languages.Any(l => l.Code == language) ? language : Lang.English;
        ShowLanguage(_settings.Language);
        TrySaveSettings();
        NotifySettings();
        if (baseChanged)
            EnsureAvatar();
        SelectionRevision++;
        SceneRevision++;
        StatusText = Lang.T("Preferences saved.");
    }

    /// <summary>Searches the usual locations for MakeHuman and fills in the preferences that are still empty.</summary>
    public bool DetectMakeHuman()
    {
        string user = _settings.MakeHumanUserFolder, mesh = _settings.MakeHumanBaseMesh;
        _settings.MakeHumanUserFolder = "";
        _settings.MakeHumanBaseMesh = "";
        bool found = _settings.DetectMakeHuman();
        if (string.IsNullOrEmpty(_settings.MakeHumanUserFolder))
            _settings.MakeHumanUserFolder = user;
        if (string.IsNullOrEmpty(_settings.MakeHumanBaseMesh))
            _settings.MakeHumanBaseMesh = mesh;
        NotifySettings();
        return found;
    }

    private void NotifySettings()
    {
        Notify(nameof(SettingMakeHumanUserFolder));
        Notify(nameof(SettingMakeHumanBaseMesh));
        Notify(nameof(SettingMakeHumanCommand));
        Notify(nameof(SettingRenderer));
        Notify(nameof(SettingTextureResolution));
        Notify(nameof(SettingAuthor));
        Notify(nameof(SettingMakeHumanLicense));
        Notify(nameof(SettingUnits));
        Notify(nameof(Imperial));
        Notify(nameof(GridSizeCm));
        Notify(nameof(SnapStepCm));
        Notify(nameof(MouseSensitivity));
        Notify(nameof(PinchRadiusCm));
        Notify(nameof(MakeHumanLinked));
    }

    public string RecentFiles() => string.Join("|", _settings.RecentFiles.Where(File.Exists));

    /// <summary>File name without folders, whichever path separator the platform uses.</summary>
    public string FileName(string path) => Path.GetFileName(LocalPath(path));

    /// <summary>Converts a file URL from a dialog into an ordinary path.</summary>
    public string PathFromUrl(string url) => LocalPath(url);

    /// <summary>Folder the automated check writes its files into.</summary>
    public string StartupFolderUrl => Startup.SmokeFolder != null ? ViewportSync.ToUrl(Startup.SmokeFolder)
        : Startup.Screenshot == null ? "" : ViewportSync.ToUrl(Path.GetDirectoryName(Startup.Screenshot)!);

    // ---------------------------------------------------------------- session logs

    /// <summary>The dedicated Seamstress folder logs are written to.</summary>
    public string LogsFolder => AppLog.Folder;

    /// <summary>Shows the logs folder in the system's file manager.</summary>
    public void OpenLogsFolder()
    {
        try
        {
            Directory.CreateDirectory(AppLog.Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppLog.Folder) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Fail(Lang.T("Could not open the logs folder."), e);
        }
    }

    /// <summary>Called when the window closes.</summary>
    public void Shutdown()
    {
        AppLog.Write("Seamstress closed.");
        _simulation.Dispose();
        _viewport.Dispose();
        _referenceImages.Dispose();
        AppLog.Stop();
    }

    /// <summary>
    /// Set once the viewport rendered its first frame. The launcher watches it, because the Qt bridge reports
    /// nothing when the interface fails to load: no window appears and the process would wait for ever.
    /// </summary>
    internal static volatile bool InterfaceDrawn;

    /// <summary>The viewport rendered its first frame, so the chosen renderer works on this machine.</summary>
    public void ViewportReady()
    {
        InterfaceDrawn = true;
        AppLog.Write($"Viewport ready ({Startup.RendererDescription}).");
        Startup.ClearCrashMarker();
    }
}
