using System.Numerics;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets.Exports.Material;

namespace MapForge.Core.Conversion;

/// <param name="WorldTile">When set, the surface is mapped from world positions with tiles this many metres wide.</param>
/// <param name="CutOut">The texture whose transparent areas should not be solid.</param>
internal sealed record ZoneMaterial(int Index, bool TwoSided = false, bool Hidden = false, float? WorldTile = null, Picture? CutOut = null);

/// <summary>Turns Unreal materials into ones The Zone's shader shows correctly.</summary>
internal sealed partial class MaterialBank(GameFiles files, GlbWriter glb, int albedoSize, int normalSize, IReadOnlyDictionary<string, string>? replacements = null)
{
    // The Zone's lighting blows out anything glossier.
    private const float DefaultRoughness = 0.85f, WaterRoughness = 0.6f, GroundRoughness = 0.95f;

    private static readonly string[] TintNames =
    [
        "AlbedoColor", "Albedo Color", "ColorTint", "Color Tint", "AlbedoTint", "Albedo Tint", "BaseColor Color Adjust",
        "BaseColorTint", "Base Color Tint", "Tint", "DiffuseTint", "ColorCorrection", "Color Correction",
    ];

    private static readonly string[] FlatColorNames =
        ["ColorPaint", "Color", "BaseColor", "Base Color", "Albedo", "Colour", "Color / opacity", "Diffuse Color", "Param"];

    private static readonly string[] DecalTintNames =
        ["Tint", "AlbedoColor", "PuddleColor", "Colors", "Color", "Decal Color", "Color Overlay"];

    private readonly Dictionary<string, MaterialSource> _sources = [];
    private readonly Dictionary<string, ZoneMaterial> _materials = [];
    private readonly Dictionary<string, ZoneMaterial?> _decals = [];

    public MaterialSource Source(string path)
    {
        if (!_sources.TryGetValue(path, out var source))
            _sources[path] = source = MaterialSource.Read(files, path);
        return source;
    }

    public ZoneMaterial Get(string? path)
    {
        if (!_materials.TryGetValue(path ?? "", out var material))
            _materials[path ?? ""] = material = path is null ? Flat("none", new Vector3(0.5f)) : Build(path);
        return material;
    }

    public Picture? Texture(string path, int maxSize) => Picture.FromTexture(files, path, maxSize);

    /// <param name="path">A game material, or an image file that came with the map.</param>
    public ZoneMaterial? Decal(string path)
    {
        if (!_decals.TryGetValue(path, out var material))
            _decals[path] = material = !Path.IsPathRooted(path) ? BuildDecal(path)
                : Picture.FromFile(path) is { } picture ? Decal(Path.GetFileNameWithoutExtension(path), picture)
                : null;
        return material;
    }

    private ZoneMaterial Decal(string name, Picture picture)
    {
        picture = (Replacement(name) ?? picture).Fit(albedoSize);
        var alpha = picture.SoftAlpha() > 0.12f ? AlphaMode.Blend : AlphaMode.Mask;
        return new ZoneMaterial(glb.Material(name, glb.Texture(picture.Png(), "image/png"), null, 0.9f, alpha));
    }

    public ZoneMaterial Ground(string name, string? albedo, Vector3? tint, string? normal)
    {
        var picture = Replacement(name);
        if (picture is not null)
            return new ZoneMaterial(glb.Material(name, Jpeg(picture), null, GroundRoughness, AlphaMode.Opaque));

        picture = albedo is null ? null : Texture(albedo, albedoSize);
        if (picture is null)
            return Flat(name, Picture.ToSrgb(tint ?? new Vector3(0.25f, 0.3f, 0.2f)), GroundRoughness);
        if (tint is { } t)
            picture = Tint(picture, t);
        return new ZoneMaterial(glb.Material(name, Jpeg(picture), Normal(normal), GroundRoughness, AlphaMode.Opaque));
    }

    public ZoneMaterial FromPicture(string name, Picture picture) =>
        new(glb.Material(name, Jpeg(picture), null, 0.9f, AlphaMode.Opaque));

    private ZoneMaterial Build(string path)
    {
        var source = Source(path);
        var name = path.AssetName();
        if (Replacement(name) is { } replacement)
            return Replaced(name, source, replacement);
        if (IsWater(source))
            return BuildWater(name, source);

        var names = source.AllNames;
        var leafy = FoliageName().IsMatch(names);
        var skipBark = leafy && !names.Contains("bark", StringComparison.OrdinalIgnoreCase);

        var albedoPath = Pick(source, AlbedoParameter(), AlbedoTexture(), NotAlbedoTexture(), skipBark)
                         ?? Pick(source, AlbedoParameter(), BaseTexture(), NotAlbedoTexture(), skipBark);
        var normal = Normal(Pick(source, NormalParameter(), NormalTexture(), NotNormalTexture(), skipBark));
        Picture? picture = null;
        Vector3? flat = null;

        if (albedoPath is null)
        {
            picture = PaintedMask(source);
            flat = FlatColor(source);
            if (picture is null && flat is null)
            {
                var plain = source.References.Where(r => !r.IsEngineAsset() && !NotAlbedoTexture().IsMatch(r.AssetName())).ToList();
                albedoPath = plain.Count == 1 ? plain[0] : null;
            }
            if (albedoPath is null)
                picture ??= SplatMap(source);
        }
        if (albedoPath is not null)
            picture = Texture(albedoPath, albedoSize);

        var alpha = AlphaMode.Opaque;
        int albedo;
        if (picture is not null)
        {
            // Alpha is often a paint or roughness mask, so it only counts as opacity on cut-out materials.
            var paintMask = source.Switches.GetValueOrDefault("Use alpha as Color mask");
            var cutOut = source.Blend is EBlendMode.BLEND_Masked or EBlendMode.BLEND_Translucent
                         && !paintMask
                         && (leafy || source.Foliage || source.Switches.Any(s => s.Value && s.Key.Contains("opacity", StringComparison.OrdinalIgnoreCase)))
                         && picture.HasAlphaBelow(128);

            if (Find(source.Colors, TintNames) is { } tint)
                picture = Tint(picture, tint);
            if (source.Switches.GetValueOrDefault("Add Color Settings") && source.Colors.TryGetValue("diffuse color", out var paint))
            {
                var color = Picture.ToSrgb(paint);
                picture = picture.Map((rgb, a) => (rgb * Vector3.Lerp(Vector3.One, color, paintMask ? a / 255f : 1), a));
            }

            if (cutOut)
                alpha = source.Blend == EBlendMode.BLEND_Masked || picture.SoftAlpha() < 0.15f ? AlphaMode.Mask : AlphaMode.Blend;
            albedo = alpha == AlphaMode.Opaque ? Jpeg(picture) : glb.Texture(picture.Png(), "image/png");
        }
        else
        {
            // Never baseColorFactor: The Zone shows it too bright.
            var glass = source.Blend == EBlendMode.BLEND_Translucent;
            alpha = glass ? AlphaMode.Blend : AlphaMode.Opaque;
            albedo = glb.Texture(Picture.Solid(flat is { } f ? Picture.ToSrgb(f) : new Vector3(0.5f), glass ? 0.3f : 1).Png(opaque: !glass), "image/png");
        }

        var emissive = source.Unlit || names.Contains("emissive", StringComparison.OrdinalIgnoreCase)
            ? Picture.ToSrgb(flat ?? Vector3.One)
            : (Vector3?)null;
        var roughness = Find(source.Scalars, ["Roughness", "Roughness Multiplier", "RoughnessValue"]) is { } r
            ? Math.Clamp(r, 0.5f, 1)
            : DefaultRoughness;

        return new ZoneMaterial(
            glb.Material(name, albedo, normal, roughness, alpha, emissive),
            source.TwoSided || alpha == AlphaMode.Mask,
            Hidden: source.Blend == EBlendMode.BLEND_Additive || NotSolid().IsMatch(names),
            CutOut: alpha == AlphaMode.Mask ? picture : null);
    }

    private static bool IsWater(MaterialSource source) =>
        source.Names.Any(n => WaterName().IsMatch(n) && !NotWaterName().IsMatch(n));

    private Picture? Replacement(string name) =>
        replacements?.GetValueOrDefault(name) is { } file ? Picture.FromFile(file) : null;

    // The old normal map would show through as the old surface's bumps, so it goes too.
    private ZoneMaterial Replaced(string name, MaterialSource source, Picture picture)
    {
        picture = picture.Fit(albedoSize);
        var cutOut = picture.HasAlphaBelow(128);
        return new ZoneMaterial(
            glb.Material(name, cutOut ? glb.Texture(picture.Png(), "image/png") : Jpeg(picture), null, DefaultRoughness, cutOut ? AlphaMode.Mask : AlphaMode.Opaque),
            source.TwoSided || cutOut,
            WorldTile: IsWater(source) ? 4 : null,
            CutOut: cutOut ? picture : null);
    }

    public float TriplanarTile(string? material)
    {
        if (material is null)
            return 4;
        var tiling = Source(material).Scalars.FirstOrDefault(s => TilingParameter().IsMatch(s.Key) && s.Value is > 0 and < 0.05f).Value;
        return tiling > 0 ? Space.Centimetre / tiling : 4;
    }

    private ZoneMaterial BuildDecal(string path)
    {
        var source = Source(path);
        var colorPath = source.Textures.FirstOrDefault(t => DecalColorParameter().IsMatch(t.Key) && !t.Value.IsEngineAsset()).Value
                        ?? Pick(source, AlbedoParameter(), AlbedoTexture(), NotAlbedoTexture(), false);
        var opacityPath = source.Textures.FirstOrDefault(t => DecalOpacityParameter().IsMatch(t.Key) && !t.Value.IsEngineAsset()).Value;
        if (colorPath is not null && opacityPath is null && MaskTexture().IsMatch(colorPath.AssetName()))
            (colorPath, opacityPath) = (null, colorPath);
        opacityPath ??= source.References.FirstOrDefault(r => !r.IsEngineAsset() && MaskTexture().IsMatch(r.AssetName()));

        var tint = source.Colors
            .Where(c => DecalTintNames.Contains(c.Key, StringComparer.OrdinalIgnoreCase))
            .Where(c => !c.Key.Equals("Color Overlay", StringComparison.OrdinalIgnoreCase) || Vector3.Distance(c.Value, new Vector3(0.5f)) > 0.02f)
            .Select(c => (Vector3?)c.Value)
            .FirstOrDefault();

        // A puddle makes the ground wet, which The Zone can't do; a dark see-through film is the closest.
        var wet = WetName().IsMatch(source.AllNames);
        if (wet)
        {
            colorPath = null;
            if (tint is not { } t || Math.Max(t.X, Math.Max(t.Y, t.Z)) > 0.2f)
                tint = new Vector3(0.03f, 0.035f, 0.04f);
        }

        var color = colorPath is null ? null : Texture(colorPath, albedoSize);
        var opacity = opacityPath is null ? null : Texture(opacityPath, albedoSize);
        var ownAlpha = color is not null && color.HasAlphaBelow(200);
        var size = ownAlpha ? color : opacity ?? color;
        if (size is null)
            return Decal(path.AssetName(), Picture.Solid(Picture.ToSrgb(tint ?? Vector3.One)));

        color = color?.Resize(size.Width, size.Height);
        var pixels = new byte[size.Pixels.Length];
        var shade = Picture.ToSrgb(tint ?? Vector3.One);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            Picture.Write(pixels, i, (color?.Rgb(i) ?? new Vector3(255)) * shade);
            var a = ownAlpha ? color!.Pixels[i + 3] : opacity?.Pixels[i] ?? 255;
            pixels[i + 3] = wet ? (byte)(a * 0.6f) : a;
        }
        return Decal(path.AssetName(), new Picture(size.Width, size.Height, pixels));
    }

    private ZoneMaterial BuildWater(string name, MaterialSource source)
    {
        var color = source.Colors
            .Where(c => WaterColorParameter().IsMatch(c.Key)
                        && Math.Max(c.Value.X, Math.Max(c.Value.Y, c.Value.Z)) > 1e-4f
                        && Math.Min(c.Value.X, Math.Min(c.Value.Y, c.Value.Z)) < 0.8f)
            .Select(c => c.Value)
            .FirstOrDefault(new Vector3(0.012f, 0.02f, 0.022f));

        var wavesPath = source.Textures
                            .FirstOrDefault(t => t.Key.Contains("normal", StringComparison.OrdinalIgnoreCase)
                                                 && !t.Value.IsEngineAsset() && !NotWaveTexture().IsMatch(t.Value.AssetName())).Value
                        ?? source.References
                            .Where(r => NormalTexture().IsMatch(r.AssetName()) && !NotWaveTexture().IsMatch(r.AssetName()))
                            .OrderBy(r => r.IsEngineAsset())
                            .ThenByDescending(r => WaveTexture().IsMatch(r))
                            .FirstOrDefault();

        var tiling = source.Scalars.FirstOrDefault(s => WaterTiling().IsMatch(s.Key) && s.Value is > 0 and < 0.05f).Value;
        var tile = Math.Clamp(tiling > 0 ? Space.Centimetre / tiling : 4, 2, 12) * Water.Repeats;

        var waves = wavesPath is null ? null : Texture(wavesPath, albedoSize);
        if (waves is null)
            return Flat(name, Picture.ToSrgb(Water.BaseColor(color)), WaterRoughness) with { WorldTile = tile };

        var (albedo, normal) = Water.Bake(waves, color, albedoSize * 2);
        return new ZoneMaterial(
            glb.Material(name, Jpeg(albedo, albedoSize * 2), glb.Texture(normal.Png(opaque: true), "image/png"), WaterRoughness, AlphaMode.Opaque),
            WorldTile: tile);
    }

    private ZoneMaterial Flat(string name, Vector3 srgb, float roughness = DefaultRoughness) =>
        new(glb.Material(name, glb.Texture(Picture.Solid(srgb).Png(opaque: true), "image/png"), null, roughness, AlphaMode.Opaque));

    private int Jpeg(Picture picture, int? size = null) => glb.Texture(picture.Fit(size ?? albedoSize).Jpeg(), "image/jpeg");

    private int? Normal(string? path)
    {
        if (path is null || Texture(path, normalSize) is not { } picture)
            return null;
        // Unreal's green points the other way.
        return glb.Texture(picture.Map((rgb, _) => (rgb with { Y = 255 - rgb.Y }, 255)).Png(opaque: true), "image/png");
    }

    private static Picture Tint(Picture picture, Vector3 linear)
    {
        var tint = Picture.ToSrgb(linear);
        return picture.Map((rgb, alpha) => (rgb * tint, alpha));
    }

    private static string? Pick(MaterialSource source, Regex parameter, Regex texture, Regex skip, bool skipBark)
    {
        bool Allowed(string path) => !path.IsEngineAsset()
                                     && !(skipBark && path.AssetName().Contains("bark", StringComparison.OrdinalIgnoreCase));

        return source.Textures.FirstOrDefault(t => parameter.IsMatch(t.Key) && Allowed(t.Value)).Value
               ?? source.Textures.Values.Concat(source.References)
                   .FirstOrDefault(path => Allowed(path) && texture.IsMatch(path.AssetName()) && !skip.IsMatch(path.AssetName()));
    }

    private static Vector3? FlatColor(MaterialSource source)
    {
        if (Find(source.Colors, FlatColorNames) is { } color)
            return color;
        foreach (var (name, value) in source.Colors)
            if (ColorParameter().IsMatch(name) && !NotSurfaceColor().IsMatch(name))
                return value;
        return null;
    }

    // A mask whose channels choose between up to three colour parameters.
    private Picture? PaintedMask(MaterialSource source)
    {
        var colors = source.Colors.Where(c => NumberedAlbedo().IsMatch(c.Key)).OrderBy(c => c.Key)
            .Take(3).Select(c => Picture.ToSrgb(c.Value) * 255).ToArray();
        return colors.Length >= 2 && source.Textures.TryGetValue("mask", out var mask)
            ? BlendByChannel(mask, colors)
            : null;
    }

    // The horizon meshes: one texture per layer, tiled far finer than a map needs, so each becomes its average colour.
    private Picture? SplatMap(MaterialSource source)
    {
        var splat = source.References.FirstOrDefault(r => r.Contains("splat", StringComparison.OrdinalIgnoreCase));
        if (splat is null)
            return null;
        var colors = source.References
            .Where(r => r != splat && AlbedoTexture().IsMatch(r.AssetName()) && !NormalTexture().IsMatch(r.AssetName()))
            .Take(4)
            .Select(r => Texture(r, 64)?.Average())
            .OfType<Vector3>()
            .ToArray();
        return colors.Length >= 2 ? BlendByChannel(splat, colors) : null;
    }

    private Picture? BlendByChannel(string maskPath, Vector3[] colors)
    {
        if (Texture(maskPath, albedoSize) is not { } mask)
            return null;
        var pixels = new byte[mask.Pixels.Length];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var sum = Vector3.Zero;
            float total = 0;
            for (var c = 0; c < colors.Length; c++)
            {
                sum += colors[c] * mask.Pixels[i + c];
                total += mask.Pixels[i + c];
            }
            Picture.Write(pixels, i, sum / Math.Max(total, 1));
            pixels[i + 3] = 255;
        }
        return mask with { Pixels = pixels };
    }

    private static T? Find<T>(Dictionary<string, T> values, string[] names) where T : struct
    {
        foreach (var name in names)
            if (values.TryGetValue(name, out var value))
                return value;
        return null;
    }

    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase;

    [GeneratedRegex(@"^((main|first)[_ ])?(albedo|base ?colou?r|base_colou?r|diffuse|t_basecolor|bark basecolor|base ?texture|base|colou?r ?(map|texture)?|texture|tex|main ?te?x(ture)?|bc|d|albedo ?map|diffuse ?map|leaf basecolor|trunk basecolor)$", IgnoreCase)]
    private static partial Regex AlbedoParameter();

    [GeneratedRegex(@"(^|[_\- ])(d\d?|bc|basecolou?r|albedo|col|diff(use)?|c|colou?r|dif)([_\- ]|png|tga|$)|basecolor|albedo|diffuse", IgnoreCase)]
    private static partial Regex AlbedoTexture();

    [GeneratedRegex("_b$", IgnoreCase)]
    private static partial Regex BaseTexture();

    [GeneratedRegex(@"normal|_n$|_nrm|_nm$|mask|_msk|rough|_r$|_orm|_rma|_srm|srmh|_arm|metallic|metalness|_metal$|_m$|_ao$|height|_h$|opacity|_alpha|emiss|detail|noise|ripple|dripping|particlecloud|pivotpos|xvector|variation|placeholder|default|^t_?white|^t_?black|flatten|_spec|gradient|lut|cube|hdri|puddle|foam|wetness|splat", IgnoreCase)]
    private static partial Regex NotAlbedoTexture();

    [GeneratedRegex(@"^((main|first)[_ ])?(normal ?(map)?|t_normal|bark normal|nrm|normal texture)$", IgnoreCase)]
    private static partial Regex NormalParameter();

    [GeneratedRegex(@"(^|[_\- ])(n|nrm|nm|norm)([_\- ]|png|tga|$)|normal", IgnoreCase)]
    private static partial Regex NormalTexture();

    [GeneratedRegex("detail|default|flatten|flat_normal|noise|ripple|placeholder|water", IgnoreCase)]
    private static partial Regex NotNormalTexture();

    [GeneratedRegex("leaf|leaves|leafs|branch|bush|grass|foliage|flora|fern|ivy|plant|imposter|impostor|fence|chain|grid|decal|hedge|flower|vine|weed|reed|net", IgnoreCase)]
    private static partial Regex FoliageName();

    [GeneratedRegex(@"axis_.*collision|_collision($| )|_collision_inst($| )|sphereHide|decaldraw|icn_preview|selection|FakeProjector", IgnoreCase)]
    private static partial Regex NotSolid();

    [GeneratedRegex("colou?r", IgnoreCase)]
    private static partial Regex ColorParameter();

    [GeneratedRegex("dirt|emiss|sss|subsurface|fresnel|spec|fog|edge|rim|glow|light|shadow|wind|fade|fuzz|sheen|ao|ambient|blend_|overlay", IgnoreCase)]
    private static partial Regex NotSurfaceColor();

    [GeneratedRegex(@"^albedo_?colou?r_?\d$", IgnoreCase)]
    private static partial Regex NumberedAlbedo();

    [GeneratedRegex("water|ocean", IgnoreCase)]
    private static partial Regex WaterName();

    [GeneratedRegex("tank|depot|bottle|gauge|plant|leak|_can|fall|drop|splash|footprint|particle|board|tower|heater|cooler|pipe|pump|meter", IgnoreCase)]
    private static partial Regex NotWaterName();

    [GeneratedRegex(@"^(colou?r ?/ ?opacity|water ?colou?r ?a?|water colou?r 1|colou?r|base ?colou?r|shallow ?colou?r)$", IgnoreCase)]
    private static partial Regex WaterColorParameter();

    [GeneratedRegex("foam|algae|leaves|leaf|dirt|splash|drop|tile_normal|default|flat|noise|particle|plant", IgnoreCase)]
    private static partial Regex NotWaveTexture();

    [GeneratedRegex("water|wave", IgnoreCase)]
    private static partial Regex WaveTexture();

    [GeneratedRegex(@"^tiles? ?world$", IgnoreCase)]
    private static partial Regex WaterTiling();

    [GeneratedRegex(@"^(decaltexture|texture|albedo|base ?colou?r|colou?r|bc|diffuse|tex|decal)$", IgnoreCase)]
    private static partial Regex DecalColorParameter();

    [GeneratedRegex(@"^(opacity|opacity ?mask|mask|alpha ?texture|alpha|puddle map)$", IgnoreCase)]
    private static partial Regex DecalOpacityParameter();

    [GeneratedRegex("_msk|mask|_a$|opacity|alpha", IgnoreCase)]
    private static partial Regex MaskTexture();

    [GeneratedRegex("^(param|tiles?|tiling|uv ?scale|world ?scale|scale)$", IgnoreCase)]
    private static partial Regex TilingParameter();

    [GeneratedRegex("puddle|wet|water", IgnoreCase)]
    private static partial Regex WetName();
}
