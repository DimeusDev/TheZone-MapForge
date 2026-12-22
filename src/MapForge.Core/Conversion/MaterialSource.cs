using System.Numerics;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace MapForge.Core.Conversion;

/// <summary>
/// What a material and the parents it inherits from declare. The shader graph itself isn't readable,
/// but the parameters it was given are usually enough to tell what a surface looks like.
/// </summary>
internal sealed class MaterialSource
{
    public Dictionary<string, string> Textures { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Vector3> Colors { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, float> Scalars { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, bool> Switches { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> References { get; } = [];
    public List<string> Names { get; } = [];
    public EBlendMode Blend { get; private set; }
    public bool TwoSided { get; private set; }
    public bool Unlit { get; private set; }
    public bool Foliage { get; private set; }

    public string AllNames => string.Join(' ', Names);

    public static MaterialSource Read(GameFiles files, string? path)
    {
        var source = new MaterialSource();
        EBlendMode? blend = null;
        bool? twoSided = null;
        string? shading = null;

        for (var depth = 0; path is not null && depth < 12; depth++)
        {
            source.Names.Add(path.AssetName());
            switch (files.Load<UMaterialInterface>(path))
            {
                case UMaterialInstanceConstant instance:
                    source.AddParameters(files, instance);
                    if (instance.BasePropertyOverrides is { } overrides)
                    {
                        if (overrides.bOverride_BlendMode)
                            blend ??= overrides.BlendMode;
                        if (overrides.bOverride_TwoSided)
                            twoSided ??= overrides.TwoSided;
                    }
                    path = instance.Parent.Path();
                    break;

                case UMaterial material:
                    blend ??= material.BlendMode;
                    twoSided ??= material.TwoSided;
                    // CUE4Parse reports a missing shading model as Unlit, but Unreal only omits the default, lit one.
                    shading = files.Get<FName>(material, "ShadingModel").Text;
                    source.AddReferences(material.ReferencedTextures);
                    source.AddDefaults(material.CachedExpressionData);
                    path = null;
                    break;

                default:
                    path = null;
                    break;
            }
        }

        source.Blend = blend ?? EBlendMode.BLEND_Opaque;
        source.TwoSided = twoSided ?? false;
        source.Unlit = shading == "MSM_Unlit";
        source.Foliage = shading == "MSM_TwoSidedFoliage";
        return source;
    }

    private void AddParameters(GameFiles files, UMaterialInstanceConstant instance)
    {
        foreach (var p in instance.TextureParameterValues ?? [])
            if (p.ParameterValue.Path() is { } texture)
                Textures.TryAdd(p.Name.Trim(), texture);
        foreach (var p in instance.VectorParameterValues ?? [])
            if (p.ParameterValue is { } color)
                Colors.TryAdd(p.Name.Trim(), new Vector3(color.R, color.G, color.B));
        foreach (var p in instance.ScalarParameterValues ?? [])
            Scalars.TryAdd(p.Name.Trim(), p.ParameterValue);
        foreach (var p in instance.StaticParameters?.StaticSwitchParameters ?? [])
            Switches.TryAdd(p.Name.Trim(), p.Value);
        AddReferences(files.Get<FPackageIndex[]>(instance, "CachedReferencedTextures") ?? []);
    }

    private void AddReferences(IEnumerable<FPackageIndex?> textures)
    {
        foreach (var texture in textures)
            if (texture.Path() is { } path && !References.Contains(path))
                References.Add(path);
    }

    // The base material's own values, for parameters no instance overrides.
    private void AddDefaults(FStructFallback? cached)
    {
        if (cached is null || !cached.TryGetValue(out FStructFallback parameters, "Parameters"))
            return;

        string[] Names(int kind) => parameters.Properties
            .Where(p => p.Name.Text == "RuntimeEntries" && p.ArrayIndex == kind)
            .Select(p => p.Tag?.GetValue(typeof(FStructFallback)))
            .OfType<FStructFallback>()
            .SelectMany(entry => entry.GetOrDefault<FStructFallback[]>("ParameterInfos") ?? [])
            .Select(info => info.GetOrDefault<FName>("Name").Text.Trim())
            .ToArray();

        foreach (var (name, value) in Names(0).Zip(parameters.GetOrDefault<float[]>("ScalarValues") ?? []))
            Scalars.TryAdd(name, value);
        foreach (var (name, value) in Names(1).Zip(parameters.GetOrDefault<FLinearColor[]>("VectorValues") ?? []))
            Colors.TryAdd(name, new Vector3(value.R, value.G, value.B));
        foreach (var (name, value) in Names(2).Zip(parameters.GetOrDefault<FPackageIndex[]>("TextureValues") ?? []))
            if (value.Path() is { } texture)
                Textures.TryAdd(name, texture);
    }
}
