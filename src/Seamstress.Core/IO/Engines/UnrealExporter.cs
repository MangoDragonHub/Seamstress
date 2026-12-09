using System.Text;
using System.Text.Json;
using Seamstress.Core.Model;

namespace Seamstress.Core.IO.Engines;

/// <summary>Writes an experimental Unreal Engine 5 bundle: FBX, textures, a Python import helper and a README.</summary>
internal static class UnrealExporter
{
    private const string ImportHelperTemplate = "SeamstressImport.py";

    public static EngineExportResult Export(ExportScene scene, string bundleFolder, string bundleName)
    {
        var files = new List<string>();
        var textures = EngineTexturePlan.Build(scene);
        files.AddRange(textures.CopyTo(bundleFolder));

        string fbxPath = Path.Combine(bundleFolder, bundleName + ".fbx");
        FbxExporter.Export(scene, fbxPath, textures.ByMaterial, portableTexturePaths: true, normalRelativePaths: textures.NormalByMaterial);
        files.Add(fbxPath);

        var materialNames = ObjExporter.MaterialNames(scene);
        string manifestPath = Path.Combine(bundleFolder, "seamstress-garment.json");
        files.Add(EngineBundle.WriteText(manifestPath, EngineMaterialManifest.Build(scene, materialNames, textures)));

        string scriptPath = Path.Combine(bundleFolder, "SeamstressImport.py");
        files.Add(EngineBundle.WriteText(scriptPath, BuildImportScript(bundleName)));

        string readmePath = Path.Combine(bundleFolder, "README.md");
        files.Add(EngineBundle.WriteText(readmePath, BuildReadme(scene, bundleName)));

        return new EngineExportResult(
            EngineTarget.Unreal,
            bundleFolder,
            files,
            scene.Meshes.Count,
            EngineBundle.TriangleCount(scene),
            EngineBundle.FaceCount(scene));
    }

    private static string BuildImportScript(string bundleName)
    {
        string script = ReadTemplate(ImportHelperTemplate);
        return script.Replace("__BUNDLE__", JsonSerializer.Serialize(bundleName), StringComparison.Ordinal);
    }

    private static string BuildReadme(ExportScene scene, string bundleName)
    {
        string fbx = bundleName + ".fbx";
        var sb = new StringBuilder();
        sb.Append("# ").Append(EngineBundle.DisplayName(EngineBundle.SceneName(scene)))
          .Append(" — Unreal Engine (Experimental)\n\n");
        sb.Append("> **Experimental.** This bundle has not been tested in Unreal Editor. Keep the original project ");
        sb.Append("file and verify the imported mesh, materials and textures before using it in production.\n\n");
        sb.Append("Exported from Seamstress. This is a static draped garment; it has no skeleton or animation.\n\n");
        sb.Append("## Files\n\n");
        sb.Append("- `").Append(fbx).Append("` — mesh, normals, UVs, material slots and relative texture paths.\n");
        sb.Append("- `Textures/` — fabric textures used by the FBX and the generated materials.\n");
        sb.Append("- `seamstress-garment.json` — material and texture settings read by the Python helper.\n");
        sb.Append("- `SeamstressImport.py` — an Unreal Editor Python helper that imports the FBX and textures ");
        sb.Append("and creates double-sided materials.\n\n");
        sb.Append("## Import\n\n");
        sb.Append("1. Use Unreal Engine 5.x and enable the **Python Editor Script Plugin** in ");
        sb.Append("**Edit ▸ Plugins**.\n");
        sb.Append("2. In Unreal Editor choose **Tools ▸ Execute Python Script** and select `SeamstressImport.py`. ");
        sb.Append("The helper uses the folder containing the script as the bundle root.\n");
        sb.Append("3. The helper imports into `/Game/Seamstress/").Append(bundleName).Append("`, creates materials ");
        sb.Append("under `Materials/` and assigns them to matching material slots.\n");
        sb.Append("4. Drag the imported static meshes into a level. If a material slot did not match, assign the ");
        sb.Append("generated material manually.\n\n");
        sb.Append("If you run the helper from the Python console instead of **Execute Python Script**, set ");
        sb.Append("`BUNDLE_DIR` at the top of the script to this folder.\n\n");
        sb.Append("The garment is exported at its simulated size in metres. Unreal converts the FBX to its ");
        sb.Append("Z-up, centimetre world. Materials keep their colour, opacity, metallic, roughness, normal and ");
        sb.Append("opacity maps, texture repeat and double-sided rendering. The helper has only been syntax-checked, ");
        sb.Append("not run in Unreal.\n");
        return sb.ToString();
    }

    private static string ReadTemplate(string fileName)
    {
        string resource = "Seamstress.Core.IO.Engines.Templates.Unreal." + fileName;
        using Stream stream = typeof(UnrealExporter).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing embedded Unreal template '{resource}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
