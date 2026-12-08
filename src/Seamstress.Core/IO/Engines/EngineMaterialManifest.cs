using System.Text.Json;
using System.Text.Json.Nodes;
using Seamstress.Core.Model;

namespace Seamstress.Core.IO.Engines;

/// <summary>The material manifest shared by the Unity and Unreal bundles.</summary>
internal static class EngineMaterialManifest
{
    public static string Build(ExportScene scene, IReadOnlyDictionary<FabricMaterial, string> names, EngineTexturePlan textures)
    {
        var materials = new JsonArray();
        foreach (var material in scene.Materials())
        {
            var (r, g, b) = ExportScene.ParseColor(material.Color);
            MaterialTextures maps = textures.MapsByMaterial.TryGetValue(material, out var found)
                ? found : new MaterialTextures();
            materials.Add(new JsonObject
            {
                ["name"] = JsonValue.Create(names[material]),
                ["texture"] = JsonValue.Create(maps.Base ?? ""),
                ["normalTexture"] = JsonValue.Create(maps.Normal ?? ""),
                ["roughnessTexture"] = JsonValue.Create(maps.Roughness ?? ""),
                ["metallicTexture"] = JsonValue.Create(maps.Metallic ?? ""),
                ["opacityTexture"] = JsonValue.Create(maps.Opacity ?? ""),
                ["opacityChannel"] = JsonValue.Create(maps.OpacityHasAlpha ? "A" : "R"),
                ["baseAlpha"] = JsonValue.Create(maps.BaseHasAlpha),
                ["repeat"] = JsonValue.Create(material.Repeat),
                ["opacity"] = JsonValue.Create(material.Opacity),
                ["metallic"] = JsonValue.Create(material.Metallic),
                ["roughness"] = JsonValue.Create(material.Roughness),
                ["r"] = JsonValue.Create(r),
                ["g"] = JsonValue.Create(g),
                ["b"] = JsonValue.Create(b),
            });
        }
        var root = new JsonObject { ["materials"] = materials };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }
}
