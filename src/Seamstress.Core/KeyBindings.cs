namespace Seamstress.Core;

/// <summary>The input kinds a command can answer to.</summary>
[Flags]
public enum KeyInput
{
    Keyboard = 1,
    Mouse = 2,
    Wheel = 4,
}

/// <summary>A command that can be given shortcuts, with the keys it has until the user changes them.</summary>
public sealed record KeyCommand(string Id, string Group, string Name, string[] Defaults,
    KeyInput Inputs = KeyInput.Keyboard | KeyInput.Mouse, string? Scope = null);

/// <summary>
/// Every command with a shortcut, and the user's changes to them. Keys are written the way Qt reads them,
/// e.g. "Ctrl+Shift+S", "Delete" or "Num+5", with the modifiers in the order Ctrl, Alt, Shift, Meta, Num.
/// Mouse gestures use "MouseLeft", "MouseMiddle" or "MouseRight"; wheel gestures use "Wheel", "WheelUp" or
/// "WheelDown". A scope ("2D" or "3D") keeps view gestures from clashing with the other view's defaults.
/// </summary>
public static class KeyBindings
{
    public static readonly IReadOnlyList<KeyCommand> Commands = new KeyCommand[]
    {
        new("file.new", "File", "New", new[] { "Ctrl+N" }),
        new("file.open", "File", "Open", new[] { "Ctrl+O" }),
        new("file.save", "File", "Save", new[] { "Ctrl+S" }),
        new("file.saveAs", "File", "Save As", new[] { "Ctrl+Shift+S" }),
        new("file.preferences", "File", "Preferences", new[] { "Ctrl+," }),
        new("file.quit", "File", "Quit", new[] { "Ctrl+Q" }),

        new("edit.undo", "Edit", "Undo", new[] { "Ctrl+Z" }),
        new("edit.redo", "Edit", "Redo", new[] { "Ctrl+Shift+Z", "Ctrl+Y" }),
        new("edit.selectAll", "Edit", "Select All", new[] { "Ctrl+A" }),
        new("edit.duplicate", "Edit", "Duplicate", new[] { "Ctrl+D" }),
        new("edit.delete", "Edit", "Delete", new[] { "Delete", "Backspace" }),
        new("edit.mirror", "Edit", "Mirror Piece", Array.Empty<string>()),
        new("edit.symmetryLink", "Edit", "Link Symmetry", Array.Empty<string>()),
        new("edit.symmetryBreak", "Edit", "Break Symmetry Link", Array.Empty<string>()),
        new("edit.mirrorNewPieces", "Edit", "Mirror New Pieces", Array.Empty<string>()),
        new("edit.rotateLeft", "Edit", "Rotate 90° Left", Array.Empty<string>()),
        new("edit.rotateRight", "Edit", "Rotate 90° Right", Array.Empty<string>()),
        new("edit.straighten", "Edit", "Straighten Curved Edges", Array.Empty<string>()),
        new("edit.invertNormals", "Edit", "Invert Normals", Array.Empty<string>()),
        new("edit.cutHole", "Edit", "Cut Hole", Array.Empty<string>()),
        new("edit.group", "Edit", "Group Selected Pieces", new[] { "Ctrl+G" }),
        new("edit.reverseSeam", "Edit", "Reverse Seam Direction", Array.Empty<string>()),

        new("tool.select", "Tools", "Select", new[] { "V" }),
        new("tool.editPoints", "Tools", "Edit Points", new[] { "A" }),
        new("tool.transformPoints", "Tools", "Transform Points", new[] { "T" }),
        new("tool.sew", "Tools", "Sew", new[] { "S" }),
        new("tool.insetBand", "Tools", "Inset Band", new[] { "I" }),
        new("tool.cut", "Tools", "Cut", new[] { "C" }),
        new("tool.internalLine", "Tools", "Internal Line", new[] { "L" }),
        new("tool.polygon", "Tools", "Polygon", new[] { "P" }),
        new("tool.rectangle", "Tools", "Rectangle", new[] { "B" }),
        new("tool.ellipse", "Tools", "Ellipse", new[] { "O" }),
        new("tool.ruler", "Tools", "Ruler", new[] { "M" }),
        new("tool.symmetry", "Tools", "Symmetry", new[] { "Y" }),
        new("tool.confirm", "Tools", "Finish (polygon)", new[] { "Return", "Enter" }),
        new("tool.cancel", "Tools", "Cancel", new[] { "Escape" }),

        new("handles.full", "Handles", "Move, Rotate and Scale", new[] { "Q" }),
        new("handles.move", "Handles", "Move", new[] { "W" }),
        new("handles.rotate", "Handles", "Rotate", new[] { "E" }),
        new("handles.scale", "Handles", "Scale", new[] { "R" }),

        new("view.uv", "View", "Pattern / UV Layout", new[] { "U" }),
        new("view.frame", "View", "Frame All in 2D", new[] { "F" }),
        new("view.avatar2d", "View", "2D: Show Avatar", Array.Empty<string>()),
        // View gestures are scoped so the 2D and 3D defaults can share buttons without clashing. Plain left
        // drag always belongs to the active tool; only modified left drags can navigate.
        new("view.pan2d", "View", "2D: Pan",
            new[] { "Alt+MouseLeft", "MouseMiddle", "MouseRight" }, KeyInput.Mouse, "2D"),
        new("view.zoom2d", "View", "2D: Zoom", new[] { "Wheel" }, KeyInput.Wheel, "2D"),
        new("view.orbit", "View", "3D: Orbit", new[] { "Ctrl+MouseLeft" }, KeyInput.Mouse, "3D"),
        new("view.pan3d", "View", "3D: Pan",
            new[] { "Shift+MouseLeft", "MouseMiddle", "MouseRight" }, KeyInput.Mouse, "3D"),
        new("view.zoom3d", "View", "3D: Zoom", new[] { "Wheel" }, KeyInput.Wheel, "3D"),
        new("view.dolly3d", "View", "3D: Dolly Zoom", new[] { "Ctrl+Wheel" }, KeyInput.Mouse | KeyInput.Wheel, "3D"),
        new("view.ortho", "View", "3D: Orthographic", new[] { "5", "Num+5" }),
        new("view.front", "View", "3D: Front", new[] { "1", "Num+1" }),
        new("view.side", "View", "3D: Side", new[] { "3", "Num+3" }),
        new("view.back", "View", "3D: Back", new[] { "Ctrl+1", "Ctrl+Num+1" }),
        new("view.checker", "View", "3D: Checker", Array.Empty<string>()),
        new("view.wireframe", "View", "3D: Wireframe", Array.Empty<string>()),
        new("view.normals", "View", "3D: Normal Direction", Array.Empty<string>()),
        new("view.pinch", "View", "3D: Pinch Cloth", new[] { "G" }),
        new("view.pinchSmaller", "View", "3D: Smaller Pinch Area", new[] { "[" }),
        new("view.pinchLarger", "View", "3D: Larger Pinch Area", new[] { "]" }),
        new("view.rip", "View", "3D: Rip Cloth", new[] { "X" }),
        new("view.pinBrush", "View", "3D: Pin Vertices", Array.Empty<string>()),
        new("view.handles", "View", "3D: Show Handles", Array.Empty<string>()),
        new("view.avatar", "View", "3D: Show Avatar", Array.Empty<string>()),

        new("sim.toggle", "Simulation", "Simulate / Stop", new[] { "Space" }),
        new("sim.reset", "Simulation", "Reset Arrangement", Array.Empty<string>()),
    };

    public static KeyCommand? Find(string id) => Commands.FirstOrDefault(c => c.Id == id);

    /// <summary>The inputs a command answers to: the user's choice if they made one, otherwise the defaults.</summary>
    public static string[] For(AppSettings settings, string id)
    {
        var command = Find(id);
        if (command == null)
            return Array.Empty<string>();
        bool stored = settings.Shortcuts.TryGetValue(id, out var chosen) && chosen != null;
        var keys = stored ? chosen! : command.Defaults;
        var clean = Clean(keys, command);
        // A non-empty setting that no longer fits the command (for example a keyboard key left on the mouse-only
        // 3D orbit by an older version) falls back to the defaults rather than leaving the command unbound.
        return stored && chosen!.Length > 0 && clean.Length == 0 ? Clean(command.Defaults, command) : clean;
    }

    private static readonly string[] ModifierOrder = { "Ctrl", "Alt", "Shift", "Meta", "Num" };

    /// <summary>
    /// Writes a key the same way whatever order or case it was typed in ("shift+ctrl+s" → "Ctrl+Shift+S"), so two
    /// spellings of one key are seen to be the same. Empty for an empty or unreadable key.
    /// </summary>
    public static string Normalize(string key)
    {
        key = key.Trim();
        if (key.Length == 0)
            return "";
        // The last part is the key itself, which may be "+" ("Ctrl++").
        string main;
        string rest;
        if (key.EndsWith("++"))
        {
            main = "+";
            rest = key[..^2];
        }
        else if (key == "+")
        {
            return "+";
        }
        else
        {
            int split = key.LastIndexOf('+');
            main = key[(split + 1)..];
            rest = split < 0 ? "" : key[..split];
        }
        var modifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in rest.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string name = part.ToLowerInvariant() switch
            {
                "ctrl" or "control" => "Ctrl",
                "alt" => "Alt",
                "shift" => "Shift",
                "meta" or "super" or "win" => "Meta",
                "num" or "keypad" => "Num",
                _ => "",
            };
            if (name.Length == 0)
                return "";
            modifiers.Add(name);
        }
        main = main.Trim();
        if (main.Length == 0)
            return "";
        main = main.Length == 1 ? main.ToUpperInvariant() : char.ToUpperInvariant(main[0]) + main[1..].ToLowerInvariant();
        main = main switch
        {
            "Esc" => "Escape",
            "Del" => "Delete",
            "Pgup" => "PgUp",
            "Pgdown" => "PgDown",
            "Mouseleft" => "MouseLeft",
            "Mousemiddle" => "MouseMiddle",
            "Mouseright" => "MouseRight",
            "Wheelup" => "WheelUp",
            "Wheeldown" => "WheelDown",
            _ => main,
        };
        var ordered = ModifierOrder.Where(modifiers.Contains).Append(main);
        return string.Join('+', ordered);
    }

    /// <summary>
    /// Stores a full set of keys, keeping only the commands whose keys differ from their defaults. Unknown commands,
    /// empty keys and inputs the command does not accept are dropped.
    /// </summary>
    public static void Save(AppSettings settings, IReadOnlyDictionary<string, string[]> keys)
    {
        settings.Shortcuts.Clear();
        foreach (var command in Commands)
        {
            if (!keys.TryGetValue(command.Id, out var chosen))
                continue;
            var clean = Clean(chosen, command);
            if (!clean.SequenceEqual(command.Defaults))
                settings.Shortcuts[command.Id] = clean;
        }
    }

    /// <summary>Keys given to more than one command in the same view (or to global and view commands).</summary>
    public static IReadOnlyList<(string Key, IReadOnlyList<string> Commands)> Conflicts(IReadOnlyDictionary<string, string[]> keys)
    {
        var owners = new Dictionary<string, List<(string Name, string? Scope)>>();
        foreach (var command in Commands)
        {
            if (!keys.TryGetValue(command.Id, out var chosen))
                continue;
            foreach (string key in Clean(chosen, command))
            {
                if (!owners.TryGetValue(key, out var list))
                    owners[key] = list = new List<(string, string?)>();
                list.Add((command.Name, command.Scope));
            }
        }
        return owners.Where(o => ScopesOverlap(o.Value))
            .Select(o => (o.Key, (IReadOnlyList<string>)o.Value.Select(v => v.Name).ToList())).ToList();
    }

    /// <summary>
    /// Whether a key or gesture matches a press. Mouse buttons require the exact modifiers; plain left is never a
    /// shortcut. A wheel gesture matches "Wheel" in either vertical direction, or the named direction.
    /// </summary>
    public static bool Matches(string gesture, string button, bool ctrl, bool alt, bool shift, bool meta,
        int wheelX, int wheelY)
    {
        string normalized = Normalize(gesture);
        if (normalized.Length == 0)
            return false;
        Split(normalized, out string rest, out string main);
        var modifiers = Modifiers(rest);
        if (modifiers.Contains("Ctrl") != ctrl || modifiers.Contains("Alt") != alt
                || modifiers.Contains("Shift") != shift || modifiers.Contains("Meta") != meta)
            return false;
        if (main == "MouseLeft" || main == "MouseMiddle" || main == "MouseRight")
        {
            if (main == "MouseLeft" && modifiers.Count == 0)
                return false;
            return main == button && wheelX == 0 && wheelY == 0;
        }
        if (main == "Wheel" || main == "WheelUp" || main == "WheelDown")
        {
            return main switch
            {
                "Wheel" => wheelY != 0,
                "WheelUp" => wheelY > 0,
                "WheelDown" => wheelY < 0,
                _ => false,
            };
        }
        return false;
    }

    /// <summary>Whether any of a command's keys matches a press.</summary>
    public static bool Matches(IEnumerable<string> gestures, string button, bool ctrl, bool alt, bool shift, bool meta,
        int wheelX, int wheelY)
        => gestures.Any(g => Matches(g, button, ctrl, alt, shift, meta, wheelX, wheelY));

    /// <summary>
    /// The one global command (not a view gesture) bound to a mouse press, or null when none or more than one is.
    /// The interface uses this for shortcuts that work anywhere; the viewports handle their own scoped gestures.
    /// </summary>
    public static string? GlobalMouseCommand(AppSettings settings, string button, bool ctrl, bool alt, bool shift, bool meta)
    {
        string? found = null;
        foreach (var command in Commands)
        {
            if (command.Scope != null || (command.Inputs & KeyInput.Mouse) == 0)
                continue;
            if (!Matches(For(settings, command.Id), button, ctrl, alt, shift, meta, 0, 0))
                continue;
            if (found != null && found != command.Id)
                return null;
            found = command.Id;
        }
        return found;
    }

    /// <summary>The mouse buttons used by global shortcuts, so the interface only intercepts those.</summary>
    public static IReadOnlyList<string> GlobalMouseButtons(AppSettings settings)
    {
        var buttons = new List<string>();
        foreach (var command in Commands)
        {
            if (command.Scope != null || (command.Inputs & KeyInput.Mouse) == 0)
                continue;
            foreach (string key in For(settings, command.Id))
            {
                if (KindOf(key) != KeyInput.Mouse || IsPlainLeft(key))
                    continue;
                string main = MainOf(key);
                if (!buttons.Contains(main))
                    buttons.Add(main);
            }
        }
        return buttons;
    }

    private static string[] Clean(IEnumerable<string>? keys, KeyCommand command)
        => (keys ?? Array.Empty<string>()).Select(Normalize)
            .Where(k => k.Length > 0 && Accepts(command, k))
            .Distinct()
            .ToArray();

    private static bool Accepts(KeyCommand command, string normalized)
        => (command.Inputs & KindOf(normalized)) != 0 && !IsPlainLeft(normalized);

    private static bool ScopesOverlap(IReadOnlyList<(string Name, string? Scope)> owners)
    {
        for (int i = 0; i < owners.Count; i++)
            for (int j = i + 1; j < owners.Count; j++)
                if (ScopesOverlap(owners[i].Scope, owners[j].Scope))
                    return true;
        return false;
    }

    private static bool ScopesOverlap(string? a, string? b) => a is null || b is null || a == b;

    private static KeyInput KindOf(string key)
    {
        string main = MainOf(key);
        if (main.StartsWith("Mouse", StringComparison.Ordinal))
            return KeyInput.Mouse;
        if (main.StartsWith("Wheel", StringComparison.Ordinal))
            return KeyInput.Wheel;
        return KeyInput.Keyboard;
    }

    private static bool IsPlainLeft(string key)
        => MainOf(key) == "MouseLeft" && ModifiersOf(key).Count == 0;

    private static string MainOf(string key)
    {
        Split(key, out _, out string main);
        return main;
    }

    private static HashSet<string> ModifiersOf(string key)
    {
        Split(key, out string rest, out _);
        return Modifiers(rest);
    }

    private static HashSet<string> Modifiers(string rest)
        => rest.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);

    private static void Split(string key, out string rest, out string main)
    {
        if (key == "+")
        {
            rest = "";
            main = "+";
            return;
        }
        if (key.EndsWith("++"))
        {
            rest = key[..^2];
            main = "+";
            return;
        }
        int split = key.LastIndexOf('+');
        rest = split < 0 ? "" : key[..split];
        main = split < 0 ? key : key[(split + 1)..];
    }
}
