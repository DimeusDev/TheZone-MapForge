using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MapForge.Core.Conversion;

internal enum AlphaMode { Opaque, Mask, Blend }

internal sealed class GlbWriter
{
    private const int Float = 5126, UInt = 5125, VertexBuffer = 34962, IndexBuffer = 34963;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly List<byte[]> _data = [];
    private readonly List<object> _views = [], _accessors = [], _images = [], _textures = [], _materials = [], _meshes = [], _nodes = [];
    private readonly Dictionary<string, int> _textureByHash = [];
    private readonly HashSet<string> _materialNames = [];
    private readonly List<int> _imageViews = [], _albedos = [];
    private readonly List<string> _names = [];
    private long _length;

    public int Texture(byte[] encoded, string mimeType)
    {
        var hash = Convert.ToHexString(SHA256.HashData(encoded));
        if (_textureByHash.TryGetValue(hash, out var existing))
            return existing;

        _imageViews.Add(View(encoded, null));
        _images.Add(new { bufferView = _imageViews[^1], mimeType });
        _textures.Add(new { sampler = 0, source = _images.Count - 1 });
        return _textureByHash[hash] = _textures.Count - 1;
    }

    public int Material(string name, int albedo, int? normal, float roughness, AlphaMode alpha, Vector3? emissive = null)
    {
        _albedos.Add(albedo);
        _names.Add(name);
        _materials.Add(new
        {
            name = UniqueName(name),
            pbrMetallicRoughness = new
            {
                baseColorTexture = new { index = albedo },
                metallicFactor = 0f,
                roughnessFactor = roughness,
            },
            normalTexture = normal is { } n ? new { index = n } : null,
            emissiveFactor = emissive is { } e ? new[] { e.X, e.Y, e.Z } : null,
            alphaMode = alpha.ToString().ToUpperInvariant(),
            alphaCutoff = alpha == AlphaMode.Mask ? 0.5f : (float?)null,
        });
        return _materials.Count - 1;
    }

    public string NameOf(int material) => _names[material];

    public byte[] AlbedoOf(int material) => _data[_imageViews[_albedos[material]]];

    public int Mesh(string name, IEnumerable<(Surface Surface, int Material)> parts)
    {
        _meshes.Add(new
        {
            name,
            primitives = parts.Select(part =>
            {
                var (min, max) = part.Surface.Bounds();
                return new
                {
                    attributes = new
                    {
                        POSITION = Accessor(part.Surface.Positions, "VEC3", Float, VertexBuffer, min, max),
                        NORMAL = Accessor(part.Surface.Normals, "VEC3", Float, VertexBuffer),
                        TEXCOORD_0 = Accessor(part.Surface.Uvs, "VEC2", Float, VertexBuffer),
                    },
                    indices = Accessor(part.Surface.Indices, "SCALAR", UInt, IndexBuffer),
                    material = part.Material,
                };
            }).ToArray(),
        });
        return _meshes.Count - 1;
    }

    public void Node(string name, int mesh) => _nodes.Add(new { name, mesh });

    public void Node(string name, int mesh, Vector3 scale, Quaternion rotation, Vector3 translation) =>
        _nodes.Add(new
        {
            name,
            mesh,
            translation = new[] { translation.X, translation.Y, translation.Z },
            rotation = new[] { rotation.X, rotation.Y, rotation.Z, rotation.W },
            scale = new[] { scale.X, scale.Y, scale.Z },
        });

    public void Save(string path, string mapName)
    {
        var root = _nodes.Count;
        _nodes.Add(new { name = mapName, children = Enumerable.Range(0, root).ToArray() });

        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            asset = new { version = "2.0", generator = "MapForge" },
            scene = 0,
            scenes = new[] { new { nodes = new[] { root } } },
            nodes = _nodes,
            meshes = _meshes,
            materials = _materials,
            textures = _textures,
            images = _images,
            samplers = new[] { new { magFilter = 9729, minFilter = 9987, wrapS = 10497, wrapT = 10497 } },
            accessors = _accessors,
            bufferViews = _views,
            buffers = new[] { new { byteLength = _length } },
        }, Json);
        var jsonPadding = Padding(json.Length);

        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("glTF"u8);
        writer.Write(2);
        writer.Write(checked((uint)(28 + json.Length + jsonPadding + _length)));
        writer.Write(json.Length + jsonPadding);
        writer.Write("JSON"u8);
        writer.Write(json);
        writer.Write("   "u8[..jsonPadding]);
        writer.Write(checked((uint)_length));
        writer.Write("BIN\0"u8);
        foreach (var block in _data)
        {
            writer.Write(block);
            writer.Write("\0\0\0"u8[..Padding(block.Length)]);
        }
    }

    private int Accessor<T>(T[] values, string type, int componentType, int target, Vector3? min = null, Vector3? max = null)
        where T : unmanaged
    {
        _accessors.Add(new
        {
            bufferView = View(MemoryMarshal.AsBytes(values.AsSpan()).ToArray(), target),
            componentType,
            count = values.Length,
            type,
            min = min is { } a ? new[] { a.X, a.Y, a.Z } : null,
            max = max is { } b ? new[] { b.X, b.Y, b.Z } : null,
        });
        return _accessors.Count - 1;
    }

    private int View(byte[] data, int? target)
    {
        _views.Add(new { buffer = 0, byteOffset = _length, byteLength = data.Length, target });
        _data.Add(data);
        _length += data.Length + Padding(data.Length);
        return _views.Count - 1;
    }

    private static int Padding(int length) => (4 - length % 4) % 4;

    // The Zone merges materials that share a name, and swaps some names for its own materials.
    private string UniqueName(string name)
    {
        var unique = $"src_{name}";
        for (var n = 2; !_materialNames.Add(unique); n++)
            unique = $"src_{name}_{n}";
        return unique;
    }
}
