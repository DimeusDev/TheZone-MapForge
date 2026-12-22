using System.Numerics;

namespace MapForge.Core.Conversion;

/// <summary>
/// Unreal's water is reflection and refraction over a nearly black colour; The Zone has neither
/// and would show a flat dark sheet. So the waves and the sky they catch are painted into the texture.
/// </summary>
internal static class Water
{
    public const int Repeats = 4;

    private const float Brightness = 0.04f, CoarseWaves = 0.8f;
    private static readonly Vector3 Sky = new(0.29f, 0.44f, 0.57f);
    private static readonly Vector3 Light = Vector3.Normalize(new Vector3(-0.45f, 0.35f, 0.82f));

    public static Vector3 BaseColor(Vector3 color)
    {
        var luminance = Vector3.Dot(color, new Vector3(0.2126f, 0.7152f, 0.0722f));
        return luminance < 1e-5f ? new Vector3(Brightness) : (color * 0.9f + new Vector3(luminance * 0.1f)) * (Brightness / luminance);
    }

    public static (Picture Albedo, Picture Normal) Bake(Picture waves, Vector3 color, int size)
    {
        // The fine waves repeat; one large, turned copy on top hides the repetition.
        var fine = Read(waves.Resize(size / Repeats, size / Repeats));
        var coarse = Read(waves.Resize(size, size));
        var baseColor = BaseColor(color);
        var albedo = new byte[size * size * 4];
        var normal = new byte[size * size * 4];

        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var f = fine[y % (size / Repeats) * (size / Repeats) + x % (size / Repeats)];
            var c = coarse[x * size + y];
            var n = Vector3.Normalize(new Vector3(
                f.X + CoarseWaves * c.Y,
                f.Y + CoarseWaves * c.X,
                Math.Clamp(f.Z, 0.2f, 1) * Math.Clamp(c.Z, 0.2f, 1)));

            var reflection = Math.Clamp(0.06f + 0.6f * new Vector2(n.X, n.Y).Length(), 0, 0.3f);
            var shade = 1 + 1.8f * (Vector3.Dot(n, Light) - Light.Z);
            var i = (y * size + x) * 4;
            Picture.Write(albedo, i, Picture.ToSrgb(Vector3.Lerp(baseColor, Sky, reflection) * shade) * 255);
            Picture.Write(normal, i, new Vector3(n.X + 1, 1 - n.Y, n.Z + 1) * 127.5f);
            albedo[i + 3] = normal[i + 3] = 255;
        }
        return (new Picture(size, size, albedo), new Picture(size, size, normal));
    }

    private static Vector3[] Read(Picture picture)
    {
        var normals = new Vector3[picture.Width * picture.Height];
        for (var i = 0; i < normals.Length; i++)
            normals[i] = Surface.Direction(picture.Rgb(i * 4) / 127.5f - Vector3.One);
        return normals;
    }
}
