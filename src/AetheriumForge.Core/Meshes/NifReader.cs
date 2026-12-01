using System.Numerics;

namespace AetheriumForge.Core.Meshes;

/// <summary>
/// Reads Skyrim SE NIFs (20.2.0.7, user version 12, BS version 100) into a <see cref="PreviewMesh"/> (IMPLEMENTATION_GUIDE §M9a).
/// </summary>
/// <remarks>
/// <para>Field layouts follow the niftools <c>nif.xml</c>. Supported: the node hierarchy (<c>NiNode</c> and its subclasses, flattened to model
/// space), <c>BSTriShape</c> / <c>BSMeshLODTriShape</c> / <c>BSSubIndexTriShape</c> geometry, <c>BSLightingShaderProperty</c> with its
/// <c>BSShaderTextureSet</c>, <c>NiAlphaProperty</c>, and <c>BSEffectShaderProperty</c> (base texture only).</para>
/// <para>Unknown blocks are skipped by their size and listed in <see cref="PreviewMesh.Warnings"/>; the reader never throws on them.
/// Skinned shapes are shown in bind pose without skinning. The reader is stateless and thread-safe.</para>
/// </remarks>
public sealed class NifReader : INifReader
{
    /// <summary>Shader flags 1 bit: the normal map is model-space.</summary>
    public const uint ModelSpaceNormalsFlag = 1u << 12;

    /// <summary>Shader flags 2 bit: back faces are drawn.</summary>
    public const uint DoubleSidedFlag = 1u << 4;

    /// <summary>Shader flags 2 bit: vertex colours are used.</summary>
    public const uint VertexColorsFlag = 1u << 5;

    /// <summary>NiAlphaProperty flag: alpha blending.</summary>
    public const ushort AlphaBlendFlag = 0x0001;

    /// <summary>NiAlphaProperty flag: alpha testing.</summary>
    public const ushort AlphaTestFlag = 0x0200;

    /// <summary>The pseudo block type the texture pass reports for Skyrim LE NIFs, which the preview cannot draw.</summary>
    public const string LegacyFormatWarningType = "(Skyrim LE format)";

    private const int MaxTextureSlots = 8;
    private const int InitialHeadBytes = 16 * 1024;
    private const int MaxHeadBytes = 64 * 1024 * 1024;
    private const int CoalesceGapBytes = 64 * 1024;

    private static readonly MeshMaterial DefaultMaterial = new(
        new Dictionary<TextureSlot, string>(),
        Vector3.One,
        1f,
        80f,
        Vector3.Zero,
        1f,
        1f,
        null,
        false,
        false,
        false);

    /// <inheritdoc />
    public PreviewMesh Read(string meshPath, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(meshPath);

        var header = NifHeader.Parse(data);
        var blocks = new ParsedBlocks(header.BlockCount);
        var warnings = new List<string>();
        var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal);

        for (var i = 0; i < header.BlockCount; i++)
        {
            var type = header.TypeOf(i);
            try
            {
                ParseBlock(header, data, i, type, blocks, skipped);
            }
            catch (InvalidDataException ex)
            {
                warnings.Add($"Block {i} ({type}) could not be read and was skipped: {ex.Message}");
            }
        }

        foreach (var (type, count) in skipped)
        {
            warnings.Add($"Skipped {count} unsupported block(s) of type {type}.");
        }

        var parts = new List<MeshPart>();
        var visited = new HashSet<int>();
        foreach (var root in header.Roots)
        {
            Walk(root, Matrix4x4.Identity, header, data, blocks, visited, parts, warnings);
        }

        var (min, max) = ComputeBounds(parts);
        return new PreviewMesh(meshPath, parts, min, max, warnings);
    }

    /// <summary>
    /// The fast texture pass used by the index: parses the header and only the texture-set and effect-shader blocks.
    /// Skyrim LE NIFs (BS version 83) are accepted here, because their texture sets have the same layout.
    /// </summary>
    /// <param name="data">The NIF bytes.</param>
    /// <returns>The texture bindings and the block types a full read would warn about.</returns>
    /// <exception cref="InvalidDataException">The data is not a NIF the reader understands.</exception>
    public static NifTextureScan ScanTextures(ReadOnlySpan<byte> data)
    {
        var copy = data.ToArray();
        return ScanTextures(
            (offset, destination) =>
            {
                var start = (int)Math.Min(offset, copy.Length);
                var available = Math.Min(destination.Length, copy.Length - start);
                copy.AsSpan(start, available).CopyTo(destination);
                return available;
            },
            randomAccess: true);
    }

    /// <summary>
    /// The fast texture pass over a NIF that is read in ranges: the header first, then only the blocks the pass needs. Geometry is not read
    /// when <paramref name="randomAccess"/> is true, and only up to the last needed block otherwise.
    /// </summary>
    /// <param name="readAt">Reads bytes at an offset into a buffer and returns how many were read (fewer only at the end of the file).</param>
    /// <param name="randomAccess">
    /// Whether <paramref name="readAt"/> can start anywhere cheaply (a loose file). When <see langword="false"/> (an LZ4-compressed archive entry),
    /// it is only called with offset 0, and the pass reads one prefix that ends at the last needed block.
    /// </param>
    /// <returns>The texture bindings and the block types a full read would warn about.</returns>
    /// <exception cref="InvalidDataException">The data is not a NIF the reader understands.</exception>
    public static NifTextureScan ScanTextures(NifRangeReader readAt, bool randomAccess)
    {
        ArgumentNullException.ThrowIfNull(readAt);

        var (head, header) = ReadHeader(readAt);
        var needed = new List<int>();
        var warningTypes = new SortedSet<string>(StringComparer.Ordinal);
        if (header.IsLegacySkyrim)
        {
            warningTypes.Add(LegacyFormatWarningType);
        }

        for (var i = 0; i < header.BlockCount; i++)
        {
            var type = header.TypeOf(i);
            if (NifBlockTypes.ProducesWarning(type))
            {
                warningTypes.Add(type);
            }

            if (type is NifBlockTypes.TextureSet or NifBlockTypes.EffectShader)
            {
                needed.Add(i);
            }
        }

        var blocks = ReadBlocks(readAt, randomAccess, header, head, needed);
        var textures = new List<MeshTextureBinding>();
        var seen = new HashSet<MeshTextureBinding>();
        void Add(string raw, TextureSlot slot)
        {
            var canonical = MeshPaths.CanonicalTexture(raw);
            var binding = new MeshTextureBinding(canonical, slot);
            if (canonical.Length > 0 && seen.Add(binding))
            {
                textures.Add(binding);
            }
        }

        foreach (var i in needed)
        {
            var (buffer, start) = blocks[i];
            var block = buffer.AsSpan(start, header.BlockSizes[i]);
            try
            {
                if (header.TypeOf(i) == NifBlockTypes.TextureSet)
                {
                    var paths = ReadTextureSet(block);
                    for (var slot = 0; slot < paths.Length && slot < MaxTextureSlots; slot++)
                    {
                        Add(paths[slot], (TextureSlot)slot);
                    }
                }
                else
                {
                    Add(ReadEffectShader(block).SourceTexture, TextureSlot.Diffuse);
                }
            }
            catch (InvalidDataException)
            {
                warningTypes.Add(header.TypeOf(i));
            }
        }

        return new NifTextureScan(textures, [.. warningTypes], header.IsLegacySkyrim);
    }

    private static (byte[] Head, NifHeader Header) ReadHeader(NifRangeReader readAt)
    {
        var size = InitialHeadBytes;
        while (true)
        {
            var head = new byte[size];
            var read = readAt(0, head);
            var complete = read < size;
            try
            {
                var header = NifHeader.Parse(head.AsSpan(0, read), complete ? read : long.MaxValue, allowLegacySkyrim: true);
                return (complete ? head[..read] : head, header);
            }
            catch (InvalidDataException ex) when (NifTruncation.IsTruncation(ex) && !complete && size < MaxHeadBytes)
            {
                size *= 4;
            }
        }
    }

    private static Dictionary<int, (byte[] Buffer, int Start)> ReadBlocks(NifRangeReader readAt, bool randomAccess, NifHeader header, byte[] head, List<int> needed)
    {
        var result = new Dictionary<int, (byte[] Buffer, int Start)>();
        if (needed.Count == 0)
        {
            return result;
        }

        if (!randomAccess)
        {
            var end = needed.Max(i => header.BlockOffsets[i] + header.BlockSizes[i]);
            var buffer = end <= head.Length ? head : ReadExactly(readAt, 0, end);
            foreach (var i in needed)
            {
                result[i] = (buffer, header.BlockOffsets[i]);
            }

            return result;
        }

        // Coalesce nearby blocks into one read; geometry between far-apart blocks is never read.
        var group = new List<int>();
        var groupEnd = 0;
        void Flush()
        {
            var start = header.BlockOffsets[group[0]];
            var inHead = groupEnd <= head.Length;
            var buffer = inHead ? head : ReadExactly(readAt, start, groupEnd - start);
            foreach (var i in group)
            {
                result[i] = (buffer, header.BlockOffsets[i] - (inHead ? 0 : start));
            }

            group.Clear();
        }

        foreach (var i in needed.OrderBy(i => header.BlockOffsets[i]))
        {
            if (group.Count > 0 && header.BlockOffsets[i] - groupEnd > CoalesceGapBytes)
            {
                Flush();
            }

            group.Add(i);
            groupEnd = Math.Max(groupEnd, header.BlockOffsets[i] + header.BlockSizes[i]);
        }

        Flush();
        return result;
    }

    private static byte[] ReadExactly(NifRangeReader readAt, long offset, int count)
    {
        var buffer = new byte[count];
        var read = readAt(offset, buffer);
        if (read != count)
        {
            throw NifTruncation.Create($"Unexpected end of NIF data at offset {offset + read} (needed {count} bytes).");
        }

        return buffer;
    }

    private static void ParseBlock(NifHeader header, ReadOnlySpan<byte> data, int index, string type, ParsedBlocks blocks, SortedDictionary<string, int> skipped)
    {
        var block = header.BlockData(data, index);
        if (NifBlockTypes.Nodes.Contains(type))
        {
            blocks.Nodes[index] = ReadNode(block);
        }
        else if (NifBlockTypes.TriShapes.Contains(type) || type == NifBlockTypes.DynamicTriShape)
        {
            blocks.Shapes[index] = ReadTriShape(header, block, header.BlockOffsets[index], type);
        }
        else if (type == NifBlockTypes.LightingShader)
        {
            blocks.LightingShaders[index] = ReadLightingShader(block);
        }
        else if (type == NifBlockTypes.EffectShader)
        {
            blocks.EffectShaders[index] = ReadEffectShader(block);
        }
        else if (type == NifBlockTypes.TextureSet)
        {
            blocks.TextureSets[index] = ReadTextureSet(block);
        }
        else if (type == NifBlockTypes.AlphaProperty)
        {
            blocks.Alphas[index] = ReadAlpha(block);
        }
        else if (type is NifBlockTypes.SkinInstance or NifBlockTypes.DismemberSkinInstance)
        {
            blocks.SkinPartitions[index] = ReadSkinInstancePartition(block);
        }
        else if (!NifBlockTypes.IsKnown(type) && !NifBlockTypes.IsSilent(type))
        {
            skipped[type] = skipped.GetValueOrDefault(type) + 1;
        }
    }

    private static void Walk(
        int index,
        Matrix4x4 parentWorld,
        NifHeader header,
        ReadOnlySpan<byte> data,
        ParsedBlocks blocks,
        HashSet<int> visited,
        List<MeshPart> parts,
        List<string> warnings)
    {
        if (index < 0 || index >= header.BlockCount || !visited.Add(index))
        {
            return;
        }

        if (blocks.Nodes.TryGetValue(index, out var node))
        {
            var world = node.Local * parentWorld;
            foreach (var child in node.Children)
            {
                Walk(child, world, header, data, blocks, visited, parts, warnings);
            }
        }
        else if (blocks.Shapes.TryGetValue(index, out var shape))
        {
            if (BuildPart(shape, shape.Local * parentWorld, header, data, blocks, warnings) is { } part)
            {
                parts.Add(part);
            }
        }
    }

    private static MeshPart? BuildPart(TriShapeBlock shape, Matrix4x4 world, NifHeader header, ReadOnlySpan<byte> data, ParsedBlocks blocks, List<string> warnings)
    {
        if (shape.Type == NifBlockTypes.DynamicTriShape)
        {
            warnings.Add($"{shape.Name}: {NifBlockTypes.DynamicTriShape} (facegen) is not supported; the shape was skipped.");
            return null;
        }

        Geometry? geometry;
        if (shape.SkinRef >= 0)
        {
            warnings.Add($"{shape.Name}: skinned shape shown in bind pose without skinning.");
            geometry = shape.DataSize > 0
                ? DecodeInline(shape, data, warnings)
                : DecodeFromSkinPartition(shape, header, data, blocks, warnings);
        }
        else
        {
            geometry = DecodeInline(shape, data, warnings);
        }

        if (geometry is null)
        {
            return null;
        }

        if (!IsFinite(world))
        {
            warnings.Add($"{shape.Name}: the node transforms are not finite (set by an animation at run time); the shape is drawn untransformed.");
            world = Matrix4x4.Identity;
        }

        var (material, uvOffset, uvScale, useVertexColors) = BuildMaterial(shape, blocks, warnings);
        return Transform(shape.Name, geometry, world, material, uvOffset, uvScale, useVertexColors);
    }

    private static (MeshMaterial Material, Vector2 UvOffset, Vector2 UvScale, bool UseVertexColors) BuildMaterial(TriShapeBlock shape, ParsedBlocks blocks, List<string> warnings)
    {
        var material = DefaultMaterial;
        var uvOffset = Vector2.Zero;
        var uvScale = Vector2.One;
        var useVertexColors = true;

        if (blocks.LightingShaders.TryGetValue(shape.ShaderRef, out var lighting))
        {
            var textures = new Dictionary<TextureSlot, string>();
            if (blocks.TextureSets.TryGetValue(lighting.TextureSetRef, out var set))
            {
                for (var slot = 0; slot < set.Length && slot < MaxTextureSlots; slot++)
                {
                    var canonical = MeshPaths.CanonicalTexture(set[slot]);
                    if (canonical.Length > 0)
                    {
                        textures[(TextureSlot)slot] = canonical;
                    }
                }
            }

            material = new MeshMaterial(
                textures,
                lighting.SpecularColor,
                lighting.SpecularStrength,
                lighting.Glossiness,
                lighting.EmissiveColor,
                lighting.EmissiveMultiple,
                lighting.Alpha,
                null,
                false,
                (lighting.Flags2 & DoubleSidedFlag) != 0,
                (lighting.Flags1 & ModelSpaceNormalsFlag) != 0);
            uvOffset = lighting.UvOffset;
            uvScale = lighting.UvScale;
            useVertexColors = (lighting.Flags2 & VertexColorsFlag) != 0;
        }
        else if (blocks.EffectShaders.TryGetValue(shape.ShaderRef, out var effect))
        {
            warnings.Add($"{shape.Name}: {NifBlockTypes.EffectShader} drawn with its base texture as diffuse only.");
            var textures = new Dictionary<TextureSlot, string>();
            var canonical = MeshPaths.CanonicalTexture(effect.SourceTexture);
            if (canonical.Length > 0)
            {
                textures[TextureSlot.Diffuse] = canonical;
            }

            material = DefaultMaterial with
            {
                Textures = textures,
                TwoSided = (effect.Flags2 & DoubleSidedFlag) != 0,
            };
            uvOffset = effect.UvOffset;
            uvScale = effect.UvScale;
            useVertexColors = (effect.Flags2 & VertexColorsFlag) != 0;
        }

        if (blocks.Alphas.TryGetValue(shape.AlphaRef, out var alpha))
        {
            material = material with
            {
                AlphaBlend = (alpha.Flags & AlphaBlendFlag) != 0,
                AlphaTestThreshold = (alpha.Flags & AlphaTestFlag) != 0 ? alpha.Threshold : null,
            };
        }

        return (material, uvOffset, uvScale, useVertexColors);
    }

    private static MeshPart Transform(string name, Geometry geometry, Matrix4x4 world, MeshMaterial material, Vector2 uvOffset, Vector2 uvScale, bool useVertexColors)
    {
        var count = geometry.Positions.Length;
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            positions[i] = Vector3.Transform(geometry.Positions[i], world);
        }

        var sourceNormals = geometry.Normals ?? ComputeNormals(geometry.Positions, geometry.Indices);
        for (var i = 0; i < count; i++)
        {
            normals[i] = SafeNormalize(Vector3.TransformNormal(sourceNormals[i], world));
        }

        var tangents = geometry.Tangents is null ? [] : TransformDirections(geometry.Tangents, world);
        var bitangents = geometry.Bitangents is null ? [] : TransformDirections(geometry.Bitangents, world);

        var texCoords = geometry.TexCoords;
        if (uvOffset != Vector2.Zero || uvScale != Vector2.One)
        {
            texCoords = new Vector2[count];
            for (var i = 0; i < count; i++)
            {
                texCoords[i] = (geometry.TexCoords[i] * uvScale) + uvOffset;
            }
        }

        var colors = useVertexColors && geometry.Colors is not null ? geometry.Colors : [];
        return new MeshPart(name, positions, normals, tangents, bitangents, texCoords, colors, geometry.Indices, material);
    }

    private static bool IsFinite(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23)
        && float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43);
    private static Vector3[] TransformDirections(Vector3[] source, Matrix4x4 world)
    {
        var result = new Vector3[source.Length];
        for (var i = 0; i < source.Length; i++)
        {
            result[i] = SafeNormalize(Vector3.TransformNormal(source[i], world));
        }

        return result;
    }

    private static Vector3 SafeNormalize(Vector3 value)
    {
        var length = value.Length();
        return length > 1e-12f ? value / length : Vector3.UnitZ;
    }

    private static Vector3[] ComputeNormals(Vector3[] positions, int[] indices)
    {
        var normals = new Vector3[positions.Length];
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            var (a, b, c) = (indices[t], indices[t + 1], indices[t + 2]);
            var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            normals[a] += face;
            normals[b] += face;
            normals[c] += face;
        }

        return normals;
    }

    private static (Vector3 Min, Vector3 Max) ComputeBounds(List<MeshPart> parts)
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        var any = false;
        foreach (var part in parts)
        {
            foreach (var position in part.Positions)
            {
                min = Vector3.Min(min, position);
                max = Vector3.Max(max, position);
                any = true;
            }
        }

        return any ? (min, max) : (Vector3.Zero, Vector3.Zero);
    }

    private static Geometry? DecodeInline(TriShapeBlock shape, ReadOnlySpan<byte> data, List<string> warnings)
    {
        if (shape.DataSize == 0 || shape.VertexCount == 0)
        {
            warnings.Add($"{shape.Name}: the shape has no vertex data and was skipped.");
            return null;
        }

        var vertexSize = VertexSize(shape.VertexDesc);
        var expected = ((long)vertexSize * shape.VertexCount) + (6L * shape.TriangleCount);
        if (vertexSize == 0 || expected != shape.DataSize)
        {
            warnings.Add($"{shape.Name}: vertex data size {shape.DataSize} does not match the vertex descriptor ({vertexSize} bytes × {shape.VertexCount} + triangles); skipped.");
            return null;
        }

        var reader = new NifSpanReader(data, shape.DataOffset);
        var vertices = reader.Take(vertexSize * shape.VertexCount);
        var indices = ReadTriangles(ref reader, shape.TriangleCount);
        return DecodeVertices(shape.Name, vertices, shape.VertexCount, shape.VertexDesc, indices, warnings);
    }

    private static Geometry? DecodeFromSkinPartition(TriShapeBlock shape, NifHeader header, ReadOnlySpan<byte> data, ParsedBlocks blocks, List<string> warnings)
    {
        var partitionRef = blocks.SkinPartitions.GetValueOrDefault(shape.SkinRef, -1);
        if (partitionRef < 0 || partitionRef >= header.BlockCount || header.TypeOf(partitionRef) != NifBlockTypes.SkinPartition)
        {
            warnings.Add($"{shape.Name}: skinned shape without inline vertex data or a skin partition; skipped.");
            return null;
        }

        try
        {
            return ReadSkinPartitionGeometry(shape.Name, header.BlockData(data, partitionRef), warnings);
        }
        catch (InvalidDataException ex)
        {
            warnings.Add($"{shape.Name}: the skin partition could not be read ({ex.Message}); skipped.");
            return null;
        }
    }

    private static Geometry? ReadSkinPartitionGeometry(string name, ReadOnlySpan<byte> block, List<string> warnings)
    {
        var reader = new NifSpanReader(block);
        var partitionCount = reader.ReadCount(10);
        var dataSize = reader.ReadUInt32();
        var vertexSize = reader.ReadUInt32();
        var desc = reader.ReadUInt64();
        if (vertexSize == 0 || dataSize == 0 || dataSize % vertexSize != 0 || dataSize > reader.Remaining || vertexSize != VertexSize(desc))
        {
            warnings.Add($"{name}: the skin partition has no usable vertex data; skipped.");
            return null;
        }

        var vertexCount = (int)(dataSize / vertexSize);
        var vertices = reader.Take((int)dataSize);
        var indices = new List<int>();
        for (var p = 0; p < partitionCount; p++)
        {
            ReadSkinPartitionTriangles(ref reader, vertexCount, indices);
        }

        return DecodeVertices(name, vertices, vertexCount, desc, [.. indices], warnings);
    }

    private static void ReadSkinPartitionTriangles(ref NifSpanReader reader, int globalVertexCount, List<int> output)
    {
        int vertexCount = reader.ReadUInt16();
        int triangleCount = reader.ReadUInt16();
        int boneCount = reader.ReadUInt16();
        int stripCount = reader.ReadUInt16();
        int weightsPerVertex = reader.ReadUInt16();
        reader.Skip(boneCount * 2L);

        ushort[]? map = null;
        if (reader.ReadByte() != 0)
        {
            map = new ushort[vertexCount];
            for (var i = 0; i < vertexCount; i++)
            {
                map[i] = reader.ReadUInt16();
            }
        }

        if (reader.ReadByte() != 0)
        {
            reader.Skip((long)vertexCount * weightsPerVertex * 4);
        }

        var stripLengths = new int[stripCount];
        for (var i = 0; i < stripCount; i++)
        {
            stripLengths[i] = reader.ReadUInt16();
        }

        var local = new List<int>();
        if (reader.ReadByte() != 0)
        {
            if (stripCount == 0)
            {
                local.AddRange(ReadTriangles(ref reader, triangleCount));
            }
            else
            {
                foreach (var length in stripLengths)
                {
                    var strip = new int[length];
                    for (var i = 0; i < length; i++)
                    {
                        strip[i] = reader.ReadUInt16();
                    }

                    AppendStrip(strip, local);
                }
            }
        }

        if (reader.ReadByte() != 0)
        {
            reader.Skip((long)vertexCount * weightsPerVertex);
        }

        reader.Skip(2); // LOD level / unknown short (BS version > 34)
        reader.Skip(8); // vertex descriptor copy (BS version 100)
        var trianglesCopy = ReadTriangles(ref reader, triangleCount);

        var mapped = new List<int>(local.Count);
        var valid = true;
        foreach (var index in local)
        {
            var global = map is null ? index : index < map.Length ? map[index] : -1;
            if (global < 0 || global >= globalVertexCount)
            {
                valid = false;
                break;
            }

            mapped.Add(global);
        }

        if (valid && mapped.Count > 0)
        {
            output.AddRange(mapped);
        }
        else if (trianglesCopy.All(i => i < globalVertexCount))
        {
            output.AddRange(trianglesCopy);
        }
    }

    private static void AppendStrip(int[] strip, List<int> output)
    {
        for (var i = 2; i < strip.Length; i++)
        {
            var (a, b, c) = i % 2 == 0 ? (strip[i - 2], strip[i - 1], strip[i]) : (strip[i - 1], strip[i - 2], strip[i]);
            if (a != b && b != c && a != c)
            {
                output.Add(a);
                output.Add(b);
                output.Add(c);
            }
        }
    }

    private static int[] ReadTriangles(ref NifSpanReader reader, int triangleCount)
    {
        var indices = new int[triangleCount * 3];
        for (var i = 0; i < indices.Length; i++)
        {
            indices[i] = reader.ReadUInt16();
        }

        return indices;
    }

    /// <summary>Gets the size of one vertex in bytes from a <c>BSVertexDesc</c> (low nibble × 4).</summary>
    /// <param name="desc">The vertex descriptor.</param>
    /// <returns>The vertex size.</returns>
    internal static int VertexSize(ulong desc) => (int)(desc & 0xF) * 4;

    private static Geometry? DecodeVertices(string name, ReadOnlySpan<byte> vertices, int count, ulong desc, int[] indices, List<string> warnings)
    {
        var attributes = (VertexAttributes)((desc >> 44) & 0xFFF);
        var vertexSize = VertexSize(desc);
        var uvOffset = (int)((desc >> 8) & 0xF) * 4;
        var normalOffset = (int)((desc >> 16) & 0xF) * 4;
        var tangentOffset = (int)((desc >> 20) & 0xF) * 4;
        var colorOffset = (int)((desc >> 24) & 0xF) * 4;

        if (!attributes.HasFlag(VertexAttributes.Vertex))
        {
            warnings.Add($"{name}: the vertex descriptor has no positions; skipped.");
            return null;
        }

        var hasUv = attributes.HasFlag(VertexAttributes.Uvs);
        var hasNormals = attributes.HasFlag(VertexAttributes.Normals);
        var hasTangents = hasNormals && attributes.HasFlag(VertexAttributes.Tangents);
        var hasColors = attributes.HasFlag(VertexAttributes.VertexColors);

        // Skyrim SE (BSVertexDataSSE) stores full-float positions even without the Full_Precision flag; the half-float layout is 8 bytes.
        // The position field ends where the first other attribute starts, so its size tells the two layouts apart.
        var firstAttribute = new[] { (hasUv, uvOffset), (hasNormals, normalOffset), (hasTangents, tangentOffset), (hasColors, colorOffset) }
            .Where(a => a.Item1)
            .Select(a => a.Item2)
            .DefaultIfEmpty(vertexSize)
            .Min();
        var fullPrecision = attributes.HasFlag(VertexAttributes.FullPrecision) || firstAttribute >= 16;
        var positionSize = fullPrecision ? 16 : 8;
        if (positionSize > vertexSize
            || (hasUv && uvOffset + 4 > vertexSize)
            || (hasNormals && normalOffset + 4 > vertexSize)
            || (hasTangents && tangentOffset + 4 > vertexSize)
            || (hasColors && colorOffset + 4 > vertexSize))
        {
            warnings.Add($"{name}: the vertex descriptor 0x{desc:X16} has offsets outside its {vertexSize}-byte vertex; skipped.");
            return null;
        }

        foreach (var index in indices)
        {
            if (index >= count)
            {
                warnings.Add($"{name}: a triangle references vertex {index} of {count}; skipped.");
                return null;
            }
        }

        var positions = new Vector3[count];
        var texCoords = new Vector2[count];
        var normals = hasNormals ? new Vector3[count] : null;
        var tangents = hasTangents ? new Vector3[count] : null;
        var bitangents = hasTangents ? new Vector3[count] : null;
        var colors = hasColors ? new Vector4[count] : null;

        for (var v = 0; v < count; v++)
        {
            var vertex = vertices.Slice(v * vertexSize, vertexSize);
            var reader = new NifSpanReader(vertex);
            float bitangentX;
            if (fullPrecision)
            {
                positions[v] = reader.ReadVector3();
                bitangentX = reader.ReadSingle();
            }
            else
            {
                positions[v] = new Vector3(ReadHalf(ref reader), ReadHalf(ref reader), ReadHalf(ref reader));
                bitangentX = ReadHalf(ref reader);
            }

            if (hasUv)
            {
                reader.Position = uvOffset;
                texCoords[v] = new Vector2(ReadHalf(ref reader), ReadHalf(ref reader));
            }

            if (normals is not null)
            {
                normals[v] = UnpackByteVector(vertex.Slice(normalOffset, 3));
            }

            if (tangents is not null && bitangents is not null)
            {
                tangents[v] = UnpackByteVector(vertex.Slice(tangentOffset, 3));
                bitangents[v] = new Vector3(bitangentX, UnpackByte(vertex[normalOffset + 3]), UnpackByte(vertex[tangentOffset + 3]));
            }

            if (colors is not null)
            {
                var color = vertex.Slice(colorOffset, 4);
                colors[v] = new Vector4(color[0], color[1], color[2], color[3]) / 255f;
            }
        }

        var nonFinite = 0;
        for (var v = 0; v < count; v++)
        {
            if (!float.IsFinite(positions[v].X) || !float.IsFinite(positions[v].Y) || !float.IsFinite(positions[v].Z))
            {
                positions[v] = Vector3.Zero;
                nonFinite++;
            }
        }

        if (nonFinite > 0)
        {
            warnings.Add($"{name}: {nonFinite} vertex position(s) stored as NaN or infinity were set to the origin.");
        }

        return new Geometry(positions, texCoords, normals, tangents, bitangents, colors, indices);
    }

    private static float ReadHalf(ref NifSpanReader reader) => (float)BitConverter.UInt16BitsToHalf(reader.ReadUInt16());

    private static float UnpackByte(byte value) => (value / 255f * 2f) - 1f;

    private static Vector3 UnpackByteVector(ReadOnlySpan<byte> bytes) => new(UnpackByte(bytes[0]), UnpackByte(bytes[1]), UnpackByte(bytes[2]));

    private static void SkipObjectNet(ref NifSpanReader reader)
    {
        _ = reader.ReadInt32(); // name
        reader.SkipRefList(); // extra data
        _ = reader.ReadInt32(); // controller
    }

    private static Matrix4x4 ReadAvObject(ref NifSpanReader reader, out int nameIndex)
    {
        nameIndex = reader.ReadInt32();
        reader.SkipRefList(); // extra data
        _ = reader.ReadInt32(); // controller
        _ = reader.ReadUInt32(); // flags (32-bit since BS version 26)
        var translation = reader.ReadVector3();
        Span<float> r = stackalloc float[9];
        for (var i = 0; i < 9; i++)
        {
            r[i] = reader.ReadSingle();
        }

        var scale = reader.ReadSingle();
        _ = reader.ReadInt32(); // collision object

        // nif.xml stores the rotation row-major for column vectors (v' = R·v·s + t); System.Numerics uses row vectors, so transpose.
        return new Matrix4x4(
            r[0] * scale, r[3] * scale, r[6] * scale, 0f,
            r[1] * scale, r[4] * scale, r[7] * scale, 0f,
            r[2] * scale, r[5] * scale, r[8] * scale, 0f,
            translation.X, translation.Y, translation.Z, 1f);
    }

    private static NodeBlock ReadNode(ReadOnlySpan<byte> block)
    {
        var reader = new NifSpanReader(block);
        var local = ReadAvObject(ref reader, out _);
        var children = reader.ReadRefList();
        return new NodeBlock(local, children);
    }

    private static TriShapeBlock ReadTriShape(NifHeader header, ReadOnlySpan<byte> block, int blockOffset, string type)
    {
        var reader = new NifSpanReader(block);
        var local = ReadAvObject(ref reader, out var nameIndex);
        reader.Skip(16); // bounding sphere
        var skin = reader.ReadInt32();
        var shader = reader.ReadInt32();
        var alpha = reader.ReadInt32();
        var desc = reader.ReadUInt64();
        int triangleCount = reader.ReadUInt16(); // 16-bit for BS version < 130
        int vertexCount = reader.ReadUInt16();
        var dataSize = reader.ReadUInt32();
        if (dataSize > reader.Remaining)
        {
            throw new InvalidDataException($"Vertex data size {dataSize} exceeds the block.");
        }

        var name = header.StringAt(nameIndex);
        return new TriShapeBlock(
            name.Length > 0 ? name : type,
            type,
            local,
            skin,
            shader,
            alpha,
            desc,
            triangleCount,
            vertexCount,
            (int)dataSize,
            blockOffset + reader.Position);
    }

    private static LightingShaderBlock ReadLightingShader(ReadOnlySpan<byte> block)
    {
        var reader = new NifSpanReader(block);
        _ = reader.ReadUInt32(); // Skyrim shader type (precedes NiObjectNET for this block)
        SkipObjectNet(ref reader);
        var flags1 = reader.ReadUInt32();
        var flags2 = reader.ReadUInt32();
        var uvOffset = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        var uvScale = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        var textureSet = reader.ReadInt32();
        var emissive = reader.ReadVector3();
        var emissiveMultiple = reader.ReadSingle();
        _ = reader.ReadUInt32(); // texture clamp mode
        var alpha = reader.ReadSingle();
        _ = reader.ReadSingle(); // refraction strength
        var glossiness = reader.ReadSingle();
        var specular = reader.ReadVector3();
        var specularStrength = reader.ReadSingle();
        return new LightingShaderBlock(flags1, flags2, uvOffset, uvScale, textureSet, emissive, emissiveMultiple, alpha, glossiness, specular, specularStrength);
    }

    private static EffectShaderBlock ReadEffectShader(ReadOnlySpan<byte> block)
    {
        var reader = new NifSpanReader(block);
        SkipObjectNet(ref reader);
        var flags1 = reader.ReadUInt32();
        var flags2 = reader.ReadUInt32();
        var uvOffset = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        var uvScale = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        var source = reader.ReadSizedString();
        return new EffectShaderBlock(flags1, flags2, uvOffset, uvScale, source);
    }

    private static string[] ReadTextureSet(ReadOnlySpan<byte> block)
    {
        var reader = new NifSpanReader(block);
        var count = reader.ReadCount(4);
        var paths = new string[count];
        for (var i = 0; i < count; i++)
        {
            paths[i] = reader.ReadSizedString();
        }

        return paths;
    }

    private static AlphaBlock ReadAlpha(ReadOnlySpan<byte> block)
    {
        var reader = new NifSpanReader(block);
        SkipObjectNet(ref reader);
        return new AlphaBlock(reader.ReadUInt16(), reader.ReadByte());
    }

    private static int ReadSkinInstancePartition(ReadOnlySpan<byte> block)
    {
        var reader = new NifSpanReader(block);
        _ = reader.ReadInt32(); // skin data
        return reader.ReadInt32();
    }

    [Flags]
    private enum VertexAttributes
    {
        None = 0,
        Vertex = 0x001,
        Uvs = 0x002,
        Uvs2 = 0x004,
        Normals = 0x008,
        Tangents = 0x010,
        VertexColors = 0x020,
        Skinned = 0x040,
        LandData = 0x080,
        EyeData = 0x100,
        Instance = 0x200,
        FullPrecision = 0x400,
    }

    private sealed record NodeBlock(Matrix4x4 Local, int[] Children);

    private sealed record TriShapeBlock(
        string Name,
        string Type,
        Matrix4x4 Local,
        int SkinRef,
        int ShaderRef,
        int AlphaRef,
        ulong VertexDesc,
        int TriangleCount,
        int VertexCount,
        int DataSize,
        int DataOffset);

    private sealed record LightingShaderBlock(
        uint Flags1,
        uint Flags2,
        Vector2 UvOffset,
        Vector2 UvScale,
        int TextureSetRef,
        Vector3 EmissiveColor,
        float EmissiveMultiple,
        float Alpha,
        float Glossiness,
        Vector3 SpecularColor,
        float SpecularStrength);

    private sealed record EffectShaderBlock(uint Flags1, uint Flags2, Vector2 UvOffset, Vector2 UvScale, string SourceTexture);

    private sealed record AlphaBlock(ushort Flags, byte Threshold);

    private sealed record Geometry(Vector3[] Positions, Vector2[] TexCoords, Vector3[]? Normals, Vector3[]? Tangents, Vector3[]? Bitangents, Vector4[]? Colors, int[] Indices);

    private sealed class ParsedBlocks(int capacity)
    {
        public Dictionary<int, NodeBlock> Nodes { get; } = new(capacity);

        public Dictionary<int, TriShapeBlock> Shapes { get; } = [];

        public Dictionary<int, LightingShaderBlock> LightingShaders { get; } = [];

        public Dictionary<int, EffectShaderBlock> EffectShaders { get; } = [];

        public Dictionary<int, string[]> TextureSets { get; } = [];

        public Dictionary<int, AlphaBlock> Alphas { get; } = [];

        public Dictionary<int, int> SkinPartitions { get; } = [];
    }
}
