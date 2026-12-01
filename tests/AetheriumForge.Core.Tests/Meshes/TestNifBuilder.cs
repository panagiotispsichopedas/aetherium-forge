using System.Numerics;
using System.Text;

namespace AetheriumForge.Core.Tests.Meshes;

/// <summary>
/// One synthetic vertex for <see cref="TestNifBuilder.TriShape"/>.
/// </summary>
internal sealed record TestVertex(Vector3 Position, Vector2 Uv = default, Vector3 Normal = default, Vector3 Tangent = default, Vector3 Bitangent = default, Vector4 Color = default);

/// <summary>
/// Which attributes a synthetic <c>BSTriShape</c> stores, in the Skyrim SE vertex order (position, UV, normal, tangent, colour, skin).
/// </summary>
internal sealed record TestVertexLayout(bool FullPrecision = false, bool Uvs = true, bool Normals = true, bool Tangents = false, bool Colors = false, bool Skinned = false)
{
    /// <summary>Gets a value indicating whether the Full_Precision flag is set with float positions (vanilla Skyrim SE meshes leave it clear).</summary>
    public bool FullPrecisionFlag { get; init; } = true;

    public int PositionSize => FullPrecision ? 16 : 8;

    public int UvOffset => PositionSize;

    public int NormalOffset => UvOffset + (Uvs ? 4 : 0);

    public int TangentOffset => NormalOffset + (Normals ? 4 : 0);

    public int ColorOffset => TangentOffset + (Normals && Tangents ? 4 : 0);

    public int SkinOffset => ColorOffset + (Colors ? 4 : 0);

    public int VertexSize => SkinOffset + (Skinned ? 12 : 0);

    public ulong Descriptor
    {
        get
        {
            ulong attributes = 0x001;
            attributes |= Uvs ? 0x002UL : 0;
            attributes |= Normals ? 0x008UL : 0;
            attributes |= Tangents ? 0x010UL : 0;
            attributes |= Colors ? 0x020UL : 0;
            attributes |= Skinned ? 0x040UL : 0;
            attributes |= FullPrecision && FullPrecisionFlag ? 0x400UL : 0;
            return (ulong)(uint)(VertexSize / 4)
                | ((ulong)(uint)(Uvs ? UvOffset / 4 : 0) << 8)
                | ((ulong)(uint)(Normals ? NormalOffset / 4 : 0) << 16)
                | ((ulong)(uint)(Tangents ? TangentOffset / 4 : 0) << 20)
                | ((ulong)(uint)(Colors ? ColorOffset / 4 : 0) << 24)
                | ((ulong)(uint)(Skinned ? SkinOffset / 4 : 0) << 28)
                | (attributes << 44);
        }
    }
}

/// <summary>
/// Writes minimal Skyrim SE NIFs (20.2.0.7, user version 12, BS version 100) for the reader tests. Layouts follow niftools <c>nif.xml</c>.
/// </summary>
internal sealed class TestNifBuilder
{
    private readonly List<(string Type, byte[] Data)?> _blocks = [];
    private readonly List<string> _strings = [];

    public uint UserVersion { get; init; } = 12;

    public uint BsVersion { get; init; } = 100;

    public List<int> Roots { get; } = [0];

    public static float[] Identity { get; } = [1, 0, 0, 0, 1, 0, 0, 0, 1];

    /// <summary>Reserves a block index to fill later with <see cref="Set"/>.</summary>
    public int Reserve()
    {
        _blocks.Add(null);
        return _blocks.Count - 1;
    }

    public int Add(string type, byte[] data)
    {
        _blocks.Add((type, data));
        return _blocks.Count - 1;
    }

    public void Set(int index, string type, byte[] data) => _blocks[index] = (type, data);

    public int String(string value)
    {
        var index = _strings.IndexOf(value);
        if (index >= 0)
        {
            return index;
        }

        _strings.Add(value);
        return _strings.Count - 1;
    }

    public byte[] Node(string name, Vector3 translation, float[] rotation, float scale, params int[] children) =>
        Write(w =>
        {
            WriteAvObject(w, String(name), translation, rotation, scale);
            w.Write(children.Length);
            foreach (var child in children)
            {
                w.Write(child);
            }

            w.Write(0); // effects
        });

    public byte[] TriShape(
        string name,
        TestVertexLayout layout,
        IReadOnlyList<TestVertex> vertices,
        IReadOnlyList<int> indices,
        int shader = -1,
        int alpha = -1,
        int skin = -1,
        Vector3 translation = default,
        float[]? rotation = null,
        float scale = 1f,
        bool omitData = false,
        byte[]? trailing = null) =>
        Write(w =>
        {
            WriteAvObject(w, String(name), translation, rotation ?? Identity, scale);
            w.Write(Vector3.Zero.X);
            w.Write(0f);
            w.Write(0f);
            w.Write(1f); // bounding sphere
            w.Write(skin);
            w.Write(shader);
            w.Write(alpha);
            w.Write(layout.Descriptor);
            w.Write((ushort)(indices.Count / 3));
            w.Write((ushort)vertices.Count);
            if (omitData)
            {
                w.Write(0u);
            }
            else
            {
                w.Write((uint)((layout.VertexSize * vertices.Count) + (indices.Count * 2)));
                foreach (var vertex in vertices)
                {
                    WriteVertex(w, layout, vertex);
                }

                foreach (var index in indices)
                {
                    w.Write((ushort)index);
                }
            }

            w.Write(0u); // particle data size (BS version 100)
            if (trailing is not null)
            {
                w.Write(trailing);
            }
        });

    public static byte[] LightingShader(
        int textureSet,
        uint flags1 = 0,
        uint flags2 = 0,
        Vector2? uvOffset = null,
        Vector2? uvScale = null,
        Vector3 emissive = default,
        float emissiveMultiple = 1f,
        float alpha = 1f,
        float glossiness = 50f,
        Vector3? specular = null,
        float specularStrength = 1f) =>
        Write(w =>
        {
            w.Write(1u); // shader type: environment map
            w.Write(-1); // name
            w.Write(0u); // extra data
            w.Write(-1); // controller
            w.Write(flags1);
            w.Write(flags2);
            WriteVector2(w, uvOffset ?? Vector2.Zero);
            WriteVector2(w, uvScale ?? Vector2.One);
            w.Write(textureSet);
            WriteVector3(w, emissive);
            w.Write(emissiveMultiple);
            w.Write(3u); // clamp mode
            w.Write(alpha);
            w.Write(0f); // refraction
            w.Write(glossiness);
            WriteVector3(w, specular ?? Vector3.One);
            w.Write(specularStrength);
            w.Write(0.3f); // lighting effect 1
            w.Write(2.0f); // lighting effect 2
            w.Write(1f); // environment map scale (shader type 1)
        });

    public static byte[] EffectShader(string source) =>
        Write(w =>
        {
            w.Write(-1);
            w.Write(0u);
            w.Write(-1);
            w.Write(0u);
            w.Write(0u);
            WriteVector2(w, Vector2.Zero);
            WriteVector2(w, Vector2.One);
            WriteSizedString(w, source);
            w.Write(new byte[4]); // clamp, lighting influence, env LOD, unknown
            w.Write(new byte[16]); // falloff
            w.Write(new byte[16]); // base colour
            w.Write(1f); // base colour scale
            w.Write(100f); // soft falloff depth
            WriteSizedString(w, string.Empty); // greyscale texture
        });

    public static byte[] TextureSet(params string[] paths) =>
        Write(w =>
        {
            w.Write(paths.Length);
            foreach (var path in paths)
            {
                WriteSizedString(w, path);
            }
        });

    public static byte[] Alpha(ushort flags, byte threshold) =>
        Write(w =>
        {
            w.Write(-1);
            w.Write(0u);
            w.Write(-1);
            w.Write(flags);
            w.Write(threshold);
        });

    public static byte[] SkinInstance(int partition) =>
        Write(w =>
        {
            w.Write(-1); // skin data
            w.Write(partition);
            w.Write(-1); // skeleton root
            w.Write(0u); // bones
        });

    /// <summary>Writes an <c>NiSkinPartition</c> with the global vertex buffer and one partition holding all triangles (identity vertex map).</summary>
    public static byte[] SkinPartition(TestVertexLayout layout, IReadOnlyList<TestVertex> vertices, IReadOnlyList<int> indices) =>
        Write(w =>
        {
            w.Write(1u); // partitions
            w.Write((uint)(layout.VertexSize * vertices.Count));
            w.Write((uint)layout.VertexSize);
            w.Write(layout.Descriptor);
            foreach (var vertex in vertices)
            {
                WriteVertex(w, layout, vertex);
            }

            w.Write((ushort)vertices.Count);
            w.Write((ushort)(indices.Count / 3));
            w.Write((ushort)1); // bones
            w.Write((ushort)0); // strips
            w.Write((ushort)1); // weights per vertex
            w.Write((ushort)0); // bone list
            w.Write((byte)1); // has vertex map
            for (var i = 0; i < vertices.Count; i++)
            {
                w.Write((ushort)i);
            }

            w.Write((byte)0); // has weights
            w.Write((byte)1); // has faces
            foreach (var index in indices)
            {
                w.Write((ushort)index);
            }

            w.Write((byte)0); // has bone indices
            w.Write((ushort)0); // unknown short
            w.Write(layout.Descriptor);
            foreach (var index in indices)
            {
                w.Write((ushort)index);
            }
        });

    public byte[] Build()
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.Latin1, leaveOpen: true))
        {
            w.Write(Encoding.Latin1.GetBytes("Gamebryo File Format, Version 20.2.0.7\n"));
            w.Write(0x14020007u);
            w.Write((byte)1);
            w.Write(UserVersion);
            w.Write((uint)_blocks.Count);
            w.Write(BsVersion);
            WriteExportString(w, "tests");
            WriteExportString(w, string.Empty);
            WriteExportString(w, string.Empty);

            var blocks = _blocks.Select((b, i) => b ?? throw new InvalidOperationException($"Block {i} was reserved but never set.")).ToList();
            var types = blocks.Select(b => b.Type).Distinct().ToList();
            w.Write((ushort)types.Count);
            foreach (var type in types)
            {
                WriteSizedString(w, type);
            }

            foreach (var block in blocks)
            {
                w.Write((ushort)types.IndexOf(block.Type));
            }

            foreach (var block in blocks)
            {
                w.Write((uint)block.Data.Length);
            }

            w.Write((uint)_strings.Count);
            w.Write((uint)(_strings.Count == 0 ? 0 : _strings.Max(s => s.Length)));
            foreach (var value in _strings)
            {
                WriteSizedString(w, value);
            }

            w.Write(0u); // groups
            foreach (var block in blocks)
            {
                w.Write(block.Data);
            }

            w.Write((uint)Roots.Count);
            foreach (var root in Roots)
            {
                w.Write(root);
            }
        }

        return stream.ToArray();
    }

    public static byte PackByte(float value) => (byte)Math.Round((value + 1f) / 2f * 255f);

    private static void WriteVertex(BinaryWriter w, TestVertexLayout layout, TestVertex vertex)
    {
        if (layout.FullPrecision)
        {
            WriteVector3(w, vertex.Position);
            w.Write(vertex.Bitangent.X);
        }
        else
        {
            w.Write((Half)vertex.Position.X);
            w.Write((Half)vertex.Position.Y);
            w.Write((Half)vertex.Position.Z);
            w.Write((Half)vertex.Bitangent.X);
        }

        if (layout.Uvs)
        {
            w.Write((Half)vertex.Uv.X);
            w.Write((Half)vertex.Uv.Y);
        }

        if (layout.Normals)
        {
            w.Write(PackByte(vertex.Normal.X));
            w.Write(PackByte(vertex.Normal.Y));
            w.Write(PackByte(vertex.Normal.Z));
            w.Write(PackByte(vertex.Bitangent.Y));
            if (layout.Tangents)
            {
                w.Write(PackByte(vertex.Tangent.X));
                w.Write(PackByte(vertex.Tangent.Y));
                w.Write(PackByte(vertex.Tangent.Z));
                w.Write(PackByte(vertex.Bitangent.Z));
            }
        }

        if (layout.Colors)
        {
            w.Write((byte)Math.Round(vertex.Color.X * 255));
            w.Write((byte)Math.Round(vertex.Color.Y * 255));
            w.Write((byte)Math.Round(vertex.Color.Z * 255));
            w.Write((byte)Math.Round(vertex.Color.W * 255));
        }

        if (layout.Skinned)
        {
            w.Write(new byte[12]);
        }
    }

    private static void WriteAvObject(BinaryWriter w, int name, Vector3 translation, float[] rotation, float scale)
    {
        w.Write(name);
        w.Write(0u); // extra data
        w.Write(-1); // controller
        w.Write(14u); // flags
        WriteVector3(w, translation);
        foreach (var value in rotation)
        {
            w.Write(value);
        }

        w.Write(scale);
        w.Write(-1); // collision
    }

    private static void WriteVector2(BinaryWriter w, Vector2 value)
    {
        w.Write(value.X);
        w.Write(value.Y);
    }

    private static void WriteVector3(BinaryWriter w, Vector3 value)
    {
        w.Write(value.X);
        w.Write(value.Y);
        w.Write(value.Z);
    }

    private static void WriteSizedString(BinaryWriter w, string value)
    {
        w.Write((uint)value.Length);
        w.Write(Encoding.Latin1.GetBytes(value));
    }

    private static void WriteExportString(BinaryWriter w, string value)
    {
        w.Write((byte)(value.Length + 1));
        w.Write(Encoding.Latin1.GetBytes(value));
        w.Write((byte)0);
    }

    private static byte[] Write(Action<BinaryWriter> body)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.Latin1, leaveOpen: true))
        {
            body(w);
        }

        return stream.ToArray();
    }
}
