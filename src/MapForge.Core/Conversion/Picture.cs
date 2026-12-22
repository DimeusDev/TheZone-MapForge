using System.Numerics;
using System.Runtime.InteropServices;
using AssetRipper.TextureDecoder.Bc;
using AssetRipper.TextureDecoder.Rgb.Formats;
using CUE4Parse.UE4.Assets.Exports.Texture;
using SkiaSharp;

namespace MapForge.Core.Conversion;

/// <summary>8-bit RGBA pixels, not premultiplied.</summary>
internal sealed record Picture(int Width, int Height, byte[] Pixels)
{
    public static Picture Solid(Vector3 srgb, float alpha = 1, int size = 4)
    {
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            Write(pixels, i, srgb * 255);
            pixels[i + 3] = (byte)(alpha * 255);
        }
        return new Picture(size, size, pixels);
    }

    public static Picture? FromFile(string path) => Decode(SKCodec.Create(path));

    public static Picture? FromBytes(byte[] encoded) => Decode(SKCodec.Create(new SKMemoryStream(encoded)));

    private static Picture? Decode(SKCodec? codec)
    {
        using var _ = codec;
        if (codec is null)
            return null;
        using var bitmap = SKBitmap.Decode(codec, codec.Info.WithColorType(SKColorType.Rgba8888).WithAlphaType(SKAlphaType.Unpremul));
        return bitmap is null ? null : new Picture(bitmap.Width, bitmap.Height, bitmap.Bytes);
    }

    public static Picture? FromTexture(GameFiles files, string path, int maxSize) =>
        files.Load<UTexture2D>(path) is { } texture ? FromTexture(texture, maxSize) : null;

    public static Picture? FromTexture(UTexture2D texture, int maxSize)
    {
        var mips = texture.PlatformData.Mips.Where(m => m.BulkData?.Data is { Length: > 0 }).ToList();
        var mip = mips.FirstOrDefault(m => Math.Max(m.SizeX, m.SizeY) <= maxSize) ?? mips.LastOrDefault();
        if (mip is null || Decode(mip.BulkData!.Data!, mip.SizeX, mip.SizeY, texture.Format) is not { } pixels)
            return null;
        return new Picture(mip.SizeX, mip.SizeY, pixels).Fit(maxSize);
    }

    public byte Alpha(int x, int y) => Pixels[(y * Width + x) * 4 + 3];

    public Vector3 Rgb(int offset) => new(Pixels[offset], Pixels[offset + 1], Pixels[offset + 2]);

    /// <summary>Rewrites every pixel; colours are 0-255.</summary>
    public Picture Map(Func<Vector3, byte, (Vector3 Rgb, byte Alpha)> change)
    {
        var pixels = new byte[Pixels.Length];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var (rgb, alpha) = change(Rgb(i), Pixels[i + 3]);
            Write(pixels, i, rgb);
            pixels[i + 3] = alpha;
        }
        return this with { Pixels = pixels };
    }

    public Vector3 Average()
    {
        var sum = Vector3.Zero;
        for (var i = 0; i < Pixels.Length; i += 4)
            sum += Rgb(i);
        return sum / (Width * Height);
    }

    /// <summary>How much of the picture is neither opaque nor fully transparent.</summary>
    public float SoftAlpha()
    {
        var soft = 0;
        for (var i = 3; i < Pixels.Length; i += 4)
            if (Pixels[i] is > 10 and < 245)
                soft++;
        return soft / (float)(Width * Height);
    }

    public bool HasAlphaBelow(int value)
    {
        for (var i = 3; i < Pixels.Length; i += 4)
            if (Pixels[i] < value)
                return true;
        return false;
    }

    public Picture Fit(int maxSize)
    {
        var scale = (float)maxSize / Math.Max(Width, Height);
        return scale >= 1 ? this : Resize(Math.Max(1, (int)(Width * scale)), Math.Max(1, (int)(Height * scale)));
    }

    public Picture Resize(int width, int height)
    {
        if (width == Width && height == Height)
            return this;
        using var source = Bitmap(SKAlphaType.Unpremul);
        using var resized = source.Resize(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return new Picture(width, height, resized.Bytes);
    }

    public byte[] Jpeg()
    {
        using var bitmap = Bitmap(SKAlphaType.Opaque);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    public byte[] Png(bool opaque = false)
    {
        using var bitmap = Bitmap(opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static Vector3 ToSrgb(Vector3 linear) => new(ToSrgb(linear.X), ToSrgb(linear.Y), ToSrgb(linear.Z));

    private static float ToSrgb(float c)
    {
        c = Math.Clamp(c, 0, 1);
        return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
    }

    public static void Write(byte[] pixels, int offset, Vector3 rgb)
    {
        rgb = Vector3.Clamp(rgb, Vector3.Zero, new Vector3(255));
        (pixels[offset], pixels[offset + 1], pixels[offset + 2]) = ((byte)rgb.X, (byte)rgb.Y, (byte)rgb.Z);
    }

    private SKBitmap Bitmap(SKAlphaType alpha)
    {
        var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, alpha));
        Marshal.Copy(Pixels, 0, bitmap.GetPixels(), Pixels.Length);
        return bitmap;
    }

    private static byte[]? Decode(byte[] data, int width, int height, EPixelFormat format)
    {
        byte[] pixels;
        switch (format)
        {
            case EPixelFormat.PF_DXT1:
                Bc1.Decompress<ColorRGBA<byte>, byte>(data, width, height, out pixels);
                break;
            case EPixelFormat.PF_DXT3:
                Bc2.Decompress<ColorRGBA<byte>, byte>(data, width, height, out pixels);
                break;
            case EPixelFormat.PF_DXT5:
                Bc3.Decompress<ColorRGBA<byte>, byte>(data, width, height, out pixels);
                break;
            case EPixelFormat.PF_BC4:
                Bc4.Decompress<ColorRGBA<byte>, byte>(data, width, height, out pixels);
                break;
            case EPixelFormat.PF_BC5:
                Bc5.Decompress<ColorRGBA<byte>, byte>(data, width, height, out pixels);
                RebuildNormalZ(pixels);
                break;
            case EPixelFormat.PF_BC7:
                Bc7.Decompress<ColorRGBA<byte>, byte>(data, width, height, out pixels);
                break;
            case EPixelFormat.PF_B8G8R8A8:
                pixels = new byte[width * height * 4];
                for (var i = 0; i < pixels.Length; i += 4)
                    (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (data[i + 2], data[i + 1], data[i], data[i + 3]);
                break;
            case EPixelFormat.PF_G8:
                pixels = new byte[width * height * 4];
                for (var i = 0; i < width * height; i++)
                {
                    pixels.AsSpan(i * 4, 3).Fill(data[i]);
                    pixels[i * 4 + 3] = 255;
                }
                break;
            default:
                return null;
        }
        return pixels;
    }

    // BC5 only stores X and Y.
    private static void RebuildNormalZ(byte[] pixels)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var x = pixels[i] / 127.5f - 1;
            var y = pixels[i + 1] / 127.5f - 1;
            pixels[i + 2] = (byte)((MathF.Sqrt(Math.Max(0, 1 - x * x - y * y)) + 1) * 127.5f);
            pixels[i + 3] = 255;
        }
    }
}
