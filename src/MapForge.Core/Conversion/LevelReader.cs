using System.Numerics;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;

namespace MapForge.Core.Conversion;

internal sealed record Placement(
    string Mesh,
    Matrix4x4 World,
    string?[] Overrides,
    bool Triplanar = false,
    bool Foliage = false,
    bool Scenery = false,
    bool RaceGate = false,
    USplineMeshComponent? Spline = null);

internal sealed record DecalPlacement(Matrix4x4 World, Vector3 HalfSize, string Material);

internal sealed record Level(
    List<Placement> Meshes,
    List<ALandscapeProxy> Landscapes,
    List<string> Sublevels,
    Matrix4x4? PlayerStart);

internal sealed record BlueprintParts(List<Placement> Meshes, List<(Matrix4x4 World, Vector3 HalfSize, string? Material)> Decals);

internal sealed partial class LevelReader(GameFiles files)
{
    public Level Read(string path, Action<double> progress)
    {
        var level = new Level([], [], [], null);
        var world = new Dictionary<UObject, Matrix4x4>();
        var objects = files.LoadAll(path, progress);
        var lightingLevels = objects
            .Where(o => o.ExportType.EndsWith("_C"))
            .SelectMany(o => files.Get<FName[]>(o, "LightLevelName") ?? [])
            .Select(name => name.Text)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var o in objects)
        {
            switch (o)
            {
                case ALandscapeProxy landscape:
                    level.Landscapes.Add(landscape);
                    break;

                case ULevelStreaming streaming when streaming.WorldAsset is { } asset:
                    var name = asset.AssetPathName.Text.AssetName();
                    var lighting = lightingLevels.Contains(name)
                                   || o.ExportType != "LevelStreamingAlwaysLoaded" && LightingVariant().IsMatch(name);
                    if (!lighting)
                        level.Sublevels.Add(name);
                    break;

                case UStaticMeshComponent component when !IsHidden(component):
                    AddMeshes(level, component, World(component, world));
                    break;

                case var _ when o.ExportType == "PlayerStart" && level.PlayerStart is null:
                    if (files.Get<FPackageIndex>(o, "RootComponent")?.Load() is { } root)
                        level = level with { PlayerStart = World(root, world) };
                    break;
            }
        }
        return level;
    }

    public BlueprintParts ReadBlueprint(string path)
    {
        var parts = new BlueprintParts([], []);
        var script = files.LoadAll(path).FirstOrDefault(o => o.ExportType == "SimpleConstructionScript");
        foreach (var node in Nodes(script, "RootNodes"))
            AddNode(parts, node, Matrix4x4.Identity);

        // The decal item's meshes are only its handles in the map editor.
        if (parts.Decals.Count > 0)
            parts.Meshes.Clear();
        return parts;
    }

    public string? LayerName(string? layerInfo) =>
        layerInfo is null ? null : files.LoadAll(layerInfo)
            .Where(o => o.ExportType == "LandscapeLayerInfoObject")
            .Select(o => files.Get<FName>(o, "LayerName").Text)
            .FirstOrDefault() ?? layerInfo.AssetName();

    private void AddNode(BlueprintParts parts, UObject node, Matrix4x4 parent)
    {
        var component = files.Get<FPackageIndex>(node, "ComponentTemplate")?.Load();
        var world = component is null ? parent : Relative(component) * parent;

        if (component is not null && IsShown(component))
        {
            if (component.ExportType == "StaticMeshComponent" && files.Get<FPackageIndex>(component, "StaticMesh").Path() is { } mesh)
                parts.Meshes.Add(new Placement(mesh, world, Overrides(component)));
            else if (component.ExportType == "DecalComponent")
            {
                var size = files.Get(component, "DecalSize", new FVector(128, 256, 256));
                parts.Decals.Add((world, new Vector3(size.X, size.Y, size.Z), files.Get<FPackageIndex>(component, "DecalMaterial").Path()));
            }
        }
        foreach (var child in Nodes(node, "ChildNodes"))
            AddNode(parts, child, world);
    }

    private IEnumerable<UObject> Nodes(UObject? owner, string property) =>
        owner is null ? [] : (files.Get<FPackageIndex[]>(owner, property) ?? []).Select(node => node.Load()).OfType<UObject>();

    private void AddMeshes(Level level, UStaticMeshComponent component, Matrix4x4 world)
    {
        if (files.Get<FPackageIndex>(component, "StaticMesh").Path() is not { } mesh)
            return;

        var placement = new Placement(mesh, world, Overrides(component));
        switch (component)
        {
            case UInstancedStaticMeshComponent instanced:
                // Painted plants without collision are ground cover; The Zone would make every blade solid.
                var foliage = component is UFoliageInstancedStaticMeshComponent;
                if (foliage && HasNoCollision(component))
                    break;
                level.Meshes.AddRange(instanced.GetInstances().Select(i => placement with
                {
                    World = Space.Transform(i.TransformData) * world,
                    Foliage = foliage,
                }));
                break;

            case USplineMeshComponent spline:
                level.Meshes.Add(placement with { Spline = spline });
                break;

            default:
                level.Meshes.Add(placement);
                break;
        }
    }

    private string?[] Overrides(UObject component) =>
        (files.Get<FPackageIndex[]>(component, "OverrideMaterials") ?? []).Select(MaterialPath).ToArray();

    // Materials a Blueprint made at runtime live inside the level; the asset they were made from has the look.
    private string? MaterialPath(FPackageIndex material) =>
        material is { IsNull: false, ResolvedObject.Class.Name.Text: "MaterialInstanceDynamic" } && material.Load() is { } dynamic
            ? files.Get<FPackageIndex>(dynamic, "Parent").Path()
            : material.Path();

    private bool IsShown(UObject component) =>
        !files.Get<bool>(component, "bHiddenInGame")
        && files.Get(component, "bVisible", true)
        && !files.Get<bool>(component, "bIsEditorOnly");

    private bool IsHidden(UObject component)
    {
        if (!IsShown(component))
            return true;
        return component.Outer?.Load() is { } actor
               && (actor.ExportType is "LODActor" or "WorldSettings"
                   || files.Get<bool>(actor, "bHidden")
                   || files.Get<bool>(actor, "bIsEditorOnlyActor"));
    }

    private bool HasNoCollision(UObject component) =>
        files.Get<FStructFallback>(component, "BodyInstance") is { } body
        && (body.GetOrDefault<FName>("CollisionEnabled").Text.Contains("NoCollision")
            || body.GetOrDefault<FName>("CollisionProfileName").Text == "NoCollision");

    private Matrix4x4 World(UObject component, Dictionary<UObject, Matrix4x4> known)
    {
        if (known.TryGetValue(component, out var world))
            return world;
        world = Relative(component);
        if (files.Get<FPackageIndex>(component, "AttachParent") is { IsExport: true } parent && parent.Load() is { } p && p != component)
            world *= World(p, known);
        return known[component] = world;
    }

    private Matrix4x4 Relative(UObject component)
    {
        var rotation = files.Get(component, "RelativeRotation", new FRotator(0f, 0f, 0f));
        var location = files.Get(component, "RelativeLocation", new FVector(0, 0, 0));
        var scale = files.Get(component, "RelativeScale3D", new FVector(1, 1, 1));
        return Space.Transform(new FTransform(rotation.Quaternion(), location, scale));
    }

    [GeneratedRegex("_sun|_after|_rain|_cloud|_night|_light|daylight|_snow|_fog|_dawn|_sunset|_storm|_lme_", RegexOptions.IgnoreCase)]
    private static partial Regex LightingVariant();
}
