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
            materials.Add(new JsonObject
            {
                ["name"] = JsonValue.Create(names[material]),
                ["texture"] = JsonValue.Create(textures.ByMaterial.TryGetValue(material, out string? relative) ? relative : ""),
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
