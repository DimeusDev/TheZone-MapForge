using System.Numerics;
using CUE4Parse.UE4.Objects.Core.Math;

namespace MapForge.Core.Conversion;

/// <summary>
/// Unreal is left-handed, Z up, in centimetres. glTF is right-handed, Y up, in metres.
/// Swapping Y and Z is the mirror that takes one to the other.
/// </summary>
internal static class Space
{
    public const float Centimetre = 0.01f;

    public static Vector3 Point(FVector v) => new Vector3(v.X, v.Z, v.Y) * Centimetre;

    public static Matrix4x4 Transform(FTransform t) => Transform(
        new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W),
        new Vector3(t.Translation.X, t.Translation.Y, t.Translation.Z),
        new Vector3(t.Scale3D.X, t.Scale3D.Y, t.Scale3D.Z));

    public static Matrix4x4 Transform(Quaternion rotation, Vector3 translation, Vector3 scale)
    {
        var turned = new Quaternion(-rotation.X, -rotation.Z, -rotation.Y, rotation.W);
        return Matrix4x4.CreateScale(scale.X, scale.Z, scale.Y)
               * Matrix4x4.CreateFromQuaternion(turned.LengthSquared() > 0 ? Quaternion.Normalize(turned) : Quaternion.Identity)
               * Matrix4x4.CreateTranslation(new Vector3(translation.X, translation.Z, translation.Y) * Centimetre);
    }

    /// <summary>False when the matrix mirrors or shears, which a glTF node can't express.</summary>
    public static bool TryDecompose(Matrix4x4 m, out Vector3 scale, out Quaternion rotation, out Vector3 translation)
    {
        if (!Matrix4x4.Decompose(m, out scale, out rotation, out translation) || m.GetDeterminant() <= 0)
            return false;

        var x = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13));
        var y = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23));
        var z = Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33));
        return Math.Abs(Vector3.Dot(x, y)) < 1e-3f
               && Math.Abs(Vector3.Dot(y, z)) < 1e-3f
               && Math.Abs(Vector3.Dot(x, z)) < 1e-3f;
    }
}
