using Seamstress.Core;
using Seamstress.Core.IO.Engines;

namespace Seamstress.App;

public partial class AppController
{
    /// <summary>Writes a ready-to-import bundle for "unity", "godot", "o3de" or "unreal".</summary>
    public bool ExportToEngine(string engine, string pathUrl, bool weld, bool activeOnly)
    {
        EngineTarget target;
        switch (engine)
        {
            case "unity": target = EngineTarget.Unity; break;
            case "godot": target = EngineTarget.Godot; break;
            case "o3de": target = EngineTarget.O3de; break;
            case "unreal": target = EngineTarget.Unreal; break;
            default: throw new InvalidOperationException($"Unknown engine '{engine}'.");
        }

        string path = LocalPath(pathUrl);
        AppLog.Write($"Exporting {engine} bundle to {path} (weld seams: {weld}; active garment only: {activeOnly})");
        try
        {
            var scene = BuildExport(weld, activeOnly, engine: true);
            string bundleName = target == EngineTarget.Unity
                ? Path.GetFileNameWithoutExtension(path)
                : activeOnly && _workspace.ActiveGarment is { } active
                    ? active.Name
                    : Path.GetFileNameWithoutExtension(SuggestedFileName(""));
            var options = new EngineExportOptions { BundleName = bundleName };
            var result = EngineExport.Export(scene, target, path, options);
            StatusText = Lang.F("Exported {0} garment(s), {1:N0} faces to {2}",
                scene.Meshes.Count, result.TriangleCount, result.OutputPath);
            AppLog.Write($"Exported {scene.Meshes.Count} garment(s), {result.TriangleCount} triangles to {result.OutputPath}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            Fail(Lang.T("Export failed."), e);
            return false;
        }
    }
}
