using System.Numerics;
using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Objects.Core.Math;

namespace MapForge.Core.Conversion;

internal static class SplineBender
{
    /// <summary>Bends a mesh along its spline segment. Unreal does this in the vertex shader.</summary>
    public static Surface Bend(Surface surface, USplineMeshComponent spline)
    {
        var slices = new Dictionary<float, FTransform>();
        var positions = new Vector3[surface.Positions.Length];
        var normals = new Vector3[positions.Length];

        for (var i = 0; i < positions.Length; i++)
        {
            var position = ToUnreal(surface.Positions[i] / Space.Centimetre);
            var along = USplineMeshComponent.GetAxisValueRef(position, spline.ForwardAxis);
            if (!slices.TryGetValue(along, out var slice))
                slices[along] = slice = spline.CalcSliceTransform(along);
            USplineMeshComponent.SetAxisValueRef(ref position, spline.ForwardAxis, 0);

            positions[i] = Space.Point(slice.TransformPosition(position));
            var normal = slice.TransformVectorNoScale(ToUnreal(surface.Normals[i]));
            normals[i] = Surface.Direction(new Vector3(normal.X, normal.Z, normal.Y));
        }
        return surface with { Positions = positions, Normals = normals };
    }

    private static FVector ToUnreal(Vector3 v) => new(v.X, v.Z, v.Y);
}
