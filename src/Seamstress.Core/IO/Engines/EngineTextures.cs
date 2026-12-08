using Seamstress.Core.Model;

namespace Seamstress.Core.IO.Engines;

public enum MaterialTextureKind
{
    Base,
    Normal,
    Roughness,
    Metallic,
    Opacity,
}

/// <summary>The bundle-relative image paths assigned to one material.</summary>
public sealed class MaterialTextures
{
    public string? Base { get; init; }
    public string? Normal { get; init; }
    public string? Roughness { get; init; }
    public string? Metallic { get; init; }
    public string? Opacity { get; init; }

    /// <summary>Whether the base image itself carries transparency.</summary>
    public bool BaseHasAlpha { get; init; }

    /// <summary>Whether the opacity image has an alpha channel; otherwise its red channel is used.</summary>
    public bool OpacityHasAlpha { get; init; }

    public string? this[MaterialTextureKind kind] => kind switch
    {
        MaterialTextureKind.Base => Base,
        MaterialTextureKind.Normal => Normal,
        MaterialTextureKind.Roughness => Roughness,
        MaterialTextureKind.Metallic => Metallic,
        MaterialTextureKind.Opacity => Opacity,
        _ => null,
    };
}

/// <summary>
/// Textures a bundle copies beside its meshes. Equal source files are shared across materials and map slots, and
/// different files with the same file name get distinct names, so every material keeps the texture it was given.
/// </summary>
public sealed class EngineTexturePlan
{
    public sealed record Entry(string SourcePath, string RelativePath);

    private readonly Dictionary<FabricMaterial, string> _byMaterial;
    private readonly Dictionary<FabricMaterial, MaterialTextures> _mapsByMaterial;

    private EngineTexturePlan(List<Entry> entries, Dictionary<FabricMaterial, string> byMaterial,
        Dictionary<FabricMaterial, MaterialTextures> mapsByMaterial)
    {
        Entries = entries;
        _byMaterial = byMaterial;
        _mapsByMaterial = mapsByMaterial;
    }

    /// <summary>Every distinct copied texture, in the order the materials were first met.</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>The path of each textured material's base image, relative to the bundle folder.</summary>
    public IReadOnlyDictionary<FabricMaterial, string> ByMaterial => _byMaterial;

    /// <summary>All bundle-relative map paths assigned to each material.</summary>
    public IReadOnlyDictionary<FabricMaterial, MaterialTextures> MapsByMaterial => _mapsByMaterial;

    /// <summary>The path of each material's normal map, for formats that write it into their own material data.</summary>
    public IReadOnlyDictionary<FabricMaterial, string> NormalByMaterial
        => _mapsByMaterial.Where(pair => pair.Value.Normal != null)
            .ToDictionary(pair => pair.Key, pair => pair.Value.Normal!);

    public static EngineTexturePlan Build(ExportScene scene)
    {
        var entries = new List<Entry>();
        var byMaterial = new Dictionary<FabricMaterial, string>();
        var mapsByMaterial = new Dictionary<FabricMaterial, MaterialTextures>();
        var bySource = new Dictionary<string, string>(StringComparer.Ordinal);
        var alphaBySource = new Dictionary<string, bool>(StringComparer.Ordinal);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? Add(string? source)
        {
            if (string.IsNullOrEmpty(source) || !File.Exists(source))
                return null;

            string full = Path.GetFullPath(source);
            if (!bySource.TryGetValue(full, out string? relative))
            {
                string extension = Path.GetExtension(full).ToLowerInvariant();
                string stem = ExportScene.SafeName(Path.GetFileNameWithoutExtension(full));
                string name = stem + extension;
                for (int i = 2; !usedNames.Add(name); i++)
                    name = $"{stem}_{i}{extension}";
                relative = "Textures/" + name;
                bySource[full] = relative;
                entries.Add(new Entry(full, relative));
            }
            return relative;
        }

        bool HasAlpha(string? source)
        {
            if (string.IsNullOrEmpty(source) || !File.Exists(source))
                return false;
            string full = Path.GetFullPath(source);
            if (!alphaBySource.TryGetValue(full, out bool alpha))
            {
                alpha = ImageAlpha.HasAlpha(full);
                alphaBySource[full] = alpha;
            }
            return alpha;
        }

        foreach (var material in scene.Materials())
        {
            string? basePath = Add(material.Texture);
            if (basePath != null)
                byMaterial[material] = basePath;
            mapsByMaterial[material] = new MaterialTextures
            {
                Base = basePath,
                Normal = Add(material.NormalTexture),
                Roughness = Add(material.RoughnessTexture),
                Metallic = Add(material.MetallicTexture),
                Opacity = Add(material.OpacityTexture),
                BaseHasAlpha = HasAlpha(material.Texture),
                OpacityHasAlpha = HasAlpha(material.OpacityTexture),
            };
        }

        return new EngineTexturePlan(entries, byMaterial, mapsByMaterial);
    }

    /// <summary>Copies the plan's textures under <paramref name="bundleFolder"/> and returns the copied paths.</summary>
    public IReadOnlyList<string> CopyTo(string bundleFolder)
    {
        var copied = new List<string>(Entries.Count);
        foreach (var entry in Entries)
        {
            string target = Path.Combine(bundleFolder, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            string? folder = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);
            if (!string.Equals(Path.GetFullPath(entry.SourcePath), Path.GetFullPath(target), StringComparison.Ordinal))
                File.Copy(entry.SourcePath, target, overwrite: true);
            copied.Add(target);
        }
        return copied;
    }
}
