using System.Numerics;
using AetheriumForge.Core.Meshes;

namespace AetheriumForge.Core.Tests.Meshes;

public sealed class NifReaderTests
{
    private const float Tolerance = 0.02f;

    private static readonly int[] Triangle = [0, 1, 2];

    private static readonly TestVertex[] Vertices =
    [
        new(new Vector3(0, 0, 0), new Vector2(0, 0), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, new Vector4(1, 0, 0, 1)),
        new(new Vector3(2, 0, 0), new Vector2(1, 0), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, new Vector4(0, 1, 0, 1)),
        new(new Vector3(0, 4, 1), new Vector2(0, 1), Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, new Vector4(0, 0, 1, 0.5f)),
    ];

    private readonly NifReader _reader = new();

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Read_PositionPrecision_DecodesPositions(bool fullPrecision, bool flag)
    {
        var mesh = Read(SingleShape(new TestVertexLayout(FullPrecision: fullPrecision) { FullPrecisionFlag = flag }));

        AssertClose(Vertices.Select(v => v.Position), mesh.Parts.Single().Positions);
    }

    [Fact]
    public void Read_HalfUvs_DecodesTexCoords()
    {
        var mesh = Read(SingleShape(new TestVertexLayout()));

        Assert.Equal(Vertices.Select(v => v.Uv), mesh.Parts.Single().TexCoords);
    }

    [Fact]
    public void Read_ByteNormals_DecodesUnitNormals()
    {
        var mesh = Read(SingleShape(new TestVertexLayout()));

        AssertClose(Vertices.Select(v => v.Normal), mesh.Parts.Single().Normals);
    }

    [Fact]
    public void Read_NoTangentsInLayout_ReturnsEmptyTangentsAndBitangents()
    {
        var part = Read(SingleShape(new TestVertexLayout())).Parts.Single();

        Assert.Equal((0, 0), (part.Tangents.Count, part.Bitangents.Count));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_Tangents_DecodesTangentAndSplitBitangent(bool fullPrecision)
    {
        var vertices = Vertices.Select(v => v with { Bitangent = Vector3.Normalize(new Vector3(0.6f, 0.8f, 0f)) }).ToArray();
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(FullPrecision: fullPrecision, Tangents: true), vertices, Triangle));

        var part = Read(builder).Parts.Single();

        AssertClose(vertices.Select(v => v.Tangent).Concat(vertices.Select(v => v.Bitangent)), part.Tangents.Concat(part.Bitangents));
    }

    [Fact]
    public void Read_VertexColorsWithShaderFlag_DecodesColors()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(Colors: true), Vertices, Triangle, shader: 1));
        builder.Add("BSLightingShaderProperty", TestNifBuilder.LightingShader(-1, flags2: NifReader.VertexColorsFlag));

        var part = Read(builder).Parts.Single();

        AssertClose(Vertices.Select(v => v.Color), part.VertexColors);
    }

    [Fact]
    public void Read_VertexColorsWithoutShaderFlag_ReturnsNoColors()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(Colors: true), Vertices, Triangle, shader: 1));
        builder.Add("BSLightingShaderProperty", TestNifBuilder.LightingShader(-1));

        Assert.Empty(Read(builder).Parts.Single().VertexColors);
    }

    [Fact]
    public void Read_PositionsOnly_ComputesFaceNormalsAndZeroUvs()
    {
        var part = Read(SingleShape(new TestVertexLayout(Uvs: false, Normals: false))).Parts.Single();
        var expected = Vector3.Normalize(Vector3.Cross(Vertices[1].Position - Vertices[0].Position, Vertices[2].Position - Vertices[0].Position));

        AssertClose([expected, expected, expected, Vector3.Zero, Vector3.Zero, Vector3.Zero], part.Normals.Concat(part.TexCoords.Select(t => new Vector3(t, 0))));
    }

    [Fact]
    public void Read_Triangles_ReturnsIndices()
    {
        var builder = new TestNifBuilder();
        var quad = Vertices.Append(new TestVertex(new Vector3(2, 4, 0))).ToArray();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(), quad, [0, 1, 2, 2, 1, 3]));

        Assert.Equal([0, 1, 2, 2, 1, 3], Read(builder).Parts.Single().Indices);
    }

    [Fact]
    public void Read_NestedNodes_FlattensTransformsIntoModelSpace()
    {
        // Root: translate (10, 0, 0), scale 2. Child: rotate 90° about Z (x -> y). Shape: translate (0, 0, 1).
        float[] rotateZ = [0, -1, 0, 1, 0, 0, 0, 0, 1];
        var builder = new TestNifBuilder();
        var root = builder.Reserve();
        var child = builder.Reserve();
        var shape = builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(), Vertices, Triangle, translation: new Vector3(0, 0, 1)));
        builder.Set(child, "NiNode", builder.Node("Child", Vector3.Zero, rotateZ, 1f, shape));
        builder.Set(root, "BSFadeNode", builder.Node("Root", new Vector3(10, 0, 0), TestNifBuilder.Identity, 2f, child));

        var part = Read(builder).Parts.Single();

        // p' = 10x + 2 * Rz * (p + (0,0,1)); (2,0,0) -> (10, 4, 2); (0,4,1) -> (2, 0, 4).
        AssertClose([new Vector3(10, 0, 2), new Vector3(10, 4, 2), new Vector3(2, 0, 4), Vector3.UnitZ], part.Positions.Append(part.Normals[0]));
    }

    [Fact]
    public void Read_Shape_ComputesBounds()
    {
        var mesh = Read(SingleShape(new TestVertexLayout()));

        AssertClose([new Vector3(0, 0, 0), new Vector3(2, 4, 1)], [mesh.BoundsMin, mesh.BoundsMax]);
    }

    [Fact]
    public void Read_LightingShaderAndAlpha_BuildsMaterial()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(), Vertices, Triangle, shader: 1, alpha: 3));
        builder.Add("BSLightingShaderProperty", TestNifBuilder.LightingShader(
            2,
            flags1: NifReader.ModelSpaceNormalsFlag,
            flags2: NifReader.DoubleSidedFlag,
            emissive: new Vector3(0.5f, 0.25f, 0f),
            emissiveMultiple: 2f,
            alpha: 0.75f,
            glossiness: 30f,
            specular: new Vector3(1f, 0.5f, 0.25f),
            specularStrength: 3f));
        builder.Add("BSShaderTextureSet", TestNifBuilder.TextureSet(@"Textures\Clutter\Hay\Hay01.dds", "clutter/hay/hay01_msn.dds", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, "ignored.dds"));
        builder.Add("NiAlphaProperty", TestNifBuilder.Alpha((ushort)(NifReader.AlphaBlendFlag | NifReader.AlphaTestFlag | 0x00EC), 128));

        var material = Read(builder).Parts.Single().Material;

        Assert.Equal(
            (2, @"textures\clutter\hay\hay01.dds", @"textures\clutter\hay\hay01_msn.dds", new Vector3(1f, 0.5f, 0.25f), 3f, 30f, new Vector3(0.5f, 0.25f, 0f), 2f, 0.75f, (byte?)128, true, true, true),
            (material.Textures.Count, material.Textures[TextureSlot.Diffuse], material.Textures[TextureSlot.Normal], material.SpecularColor, material.SpecularStrength,
                material.Glossiness, material.EmissiveColor, material.EmissiveMultiple, material.Alpha, material.AlphaTestThreshold, material.AlphaBlend, material.TwoSided,
                material.ModelSpaceNormals));
    }

    [Fact]
    public void Read_AlphaWithoutTestFlag_LeavesThresholdNull()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(), Vertices, Triangle, alpha: 1));
        builder.Add("NiAlphaProperty", TestNifBuilder.Alpha(NifReader.AlphaBlendFlag, 128));

        var material = Read(builder).Parts.Single().Material;

        Assert.Equal(((byte?)null, true), (material.AlphaTestThreshold, material.AlphaBlend));
    }

    [Fact]
    public void Read_UvTransform_AppliesScaleAndOffset()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(), Vertices, Triangle, shader: 1));
        builder.Add("BSLightingShaderProperty", TestNifBuilder.LightingShader(-1, uvOffset: new Vector2(0.5f, 0f), uvScale: new Vector2(2f, 3f)));

        Assert.Equal([new Vector2(0.5f, 0), new Vector2(2.5f, 0), new Vector2(0.5f, 3)], Read(builder).Parts.Single().TexCoords);
    }

    [Theory]
    [InlineData("BSMeshLODTriShape")]
    [InlineData("BSSubIndexTriShape")]
    public void Read_TriShapeSubclass_ReadsGeometryAndSkipsTrailingData(string type)
    {
        var builder = new TestNifBuilder();
        builder.Add(type, builder.TriShape("Shape", new TestVertexLayout(), Vertices, Triangle, trailing: new byte[12]));

        var mesh = Read(builder);

        Assert.Equal((3, 0), (mesh.Parts.Single().Positions.Count, mesh.Warnings.Count));
    }

    [Fact]
    public void Read_UnknownBlock_SkipsItAndWarns()
    {
        var builder = new TestNifBuilder();
        var root = builder.Reserve();
        var unknown = builder.Add("NiParticleSystem", new byte[37]);
        var shape = builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(), Vertices, Triangle));
        builder.Set(root, "NiNode", builder.Node("Root", Vector3.Zero, TestNifBuilder.Identity, 1f, unknown, shape));

        var mesh = Read(builder);

        Assert.Equal((1, "Skipped 1 unsupported block(s) of type NiParticleSystem."), (mesh.Parts.Count, mesh.Warnings.Single()));
    }

    [Fact]
    public void Read_NonVisualBlock_SkipsItSilently()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(), Vertices, Triangle));
        builder.Add("bhkCollisionObject", new byte[12]);
        builder.Add("NiStringExtraData", new byte[8]);

        Assert.Empty(Read(builder).Warnings);
    }

    [Fact]
    public void Read_TruncatedShaderBlock_WarnsAndKeepsGeometry()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(), Vertices, Triangle, shader: 1));
        builder.Add("BSLightingShaderProperty", new byte[10]);

        var mesh = Read(builder);

        Assert.Equal((1, true), (mesh.Parts.Count, mesh.Warnings.Single().Contains("BSLightingShaderProperty", StringComparison.Ordinal)));
    }

    [Fact]
    public void Read_EffectShader_UsesBaseTextureAsDiffuseAndWarns()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Glow", new TestVertexLayout(), Vertices, Triangle, shader: 1));
        builder.Add("BSEffectShaderProperty", TestNifBuilder.EffectShader(@"effects\fxglow01.dds"));

        var mesh = Read(builder);

        Assert.Equal((@"textures\effects\fxglow01.dds", 1), (mesh.Parts.Single().Material.Textures[TextureSlot.Diffuse], mesh.Warnings.Count));
    }

    [Fact]
    public void Read_SkinnedShapeWithInlineData_LoadsBindPoseAndWarns()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Body", new TestVertexLayout(Skinned: true), Vertices, Triangle, skin: 1));
        builder.Add("NiSkinInstance", TestNifBuilder.SkinInstance(-1));

        var mesh = Read(builder);

        Assert.Equal((3, true), (mesh.Parts.Single().Positions.Count, mesh.Warnings.Single().Contains("bind pose", StringComparison.Ordinal)));
    }

    [Fact]
    public void Read_SkinnedShapeWithDataInSkinPartition_ReadsPartitionGeometry()
    {
        var layout = new TestVertexLayout(Skinned: true);
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Body", layout, Vertices, Triangle, skin: 1, omitData: true));
        builder.Add("BSDismemberSkinInstance", TestNifBuilder.SkinInstance(2));
        builder.Add("NiSkinPartition", TestNifBuilder.SkinPartition(layout, Vertices, Triangle));

        var part = Read(builder).Parts.Single();

        Assert.Equal((3, "0,1,2"), (part.Positions.Count, string.Join(',', part.Indices)));
    }

    [Fact]
    public void Read_DynamicTriShape_SkipsShapeWithWarning()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSDynamicTriShape", builder.TriShape("Head", new TestVertexLayout(), Vertices, Triangle));

        var mesh = Read(builder);

        Assert.Equal((0, true), (mesh.Parts.Count, mesh.Warnings.Single().Contains("BSDynamicTriShape", StringComparison.Ordinal)));
    }

    [Fact]
    public void Read_SkyrimLeNif_ThrowsInvalidDataException()
    {
        var builder = new TestNifBuilder { BsVersion = 83 };
        builder.Add("NiNode", builder.Node("Root", Vector3.Zero, TestNifBuilder.Identity, 1f));

        var ex = Assert.Throws<InvalidDataException>(() => Read(builder));

        Assert.Contains("Skyrim LE", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_NotANif_ThrowsInvalidDataException()
    {
        Assert.Throws<InvalidDataException>(() => _reader.Read(@"meshes\x.nif", "DDS |not a nif"u8));
    }

    [Fact]
    public void ScanTextures_ShaderAndEffect_ReturnsCanonicalBindingsAndWarningTypes()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", new TestVertexLayout(), Vertices, Triangle, shader: 1));
        builder.Add("BSLightingShaderProperty", TestNifBuilder.LightingShader(2));
        builder.Add("BSShaderTextureSet", TestNifBuilder.TextureSet(@"textures\a.dds", @"textures\a_n.dds", string.Empty));
        builder.Add("BSEffectShaderProperty", TestNifBuilder.EffectShader(@"Effects\Glow.dds"));
        builder.Add("NiParticleSystem", new byte[4]);

        var scan = NifReader.ScanTextures(builder.Build());

        Assert.Equal(
            (@"textures\a.dds:Diffuse|textures\a_n.dds:Normal|textures\effects\glow.dds:Diffuse", "BSEffectShaderProperty|NiParticleSystem"),
            (string.Join('|', scan.Textures.Select(t => $"{t.TexturePath}:{t.Slot}")), string.Join('|', scan.WarningBlockTypes)));
    }

    [Fact]
    public void ScanTextures_RandomAccessSource_SkipsGeometryBytes()
    {
        var builder = BigShapeThenTextures();
        var data = builder.Build();
        long bytesRead = 0;

        var scan = NifReader.ScanTextures(
            (offset, destination) =>
            {
                var count = (int)Math.Min(destination.Length, data.Length - offset);
                data.AsSpan((int)offset, count).CopyTo(destination);
                bytesRead += count;
                return count;
            },
            randomAccess: true);

        Assert.Equal((@"textures\big.dds", true), (scan.Textures.Single().TexturePath, bytesRead < data.Length / 4));
    }

    [Fact]
    public void ScanTextures_SequentialSource_ReadsOnePrefixEndingAtLastTextureBlock()
    {
        var builder = BigShapeThenTextures();
        builder.Add("BSTriShape", builder.TriShape("Tail", new TestVertexLayout(), Enumerable.Repeat(Vertices[0], 30000).ToArray(), Triangle));
        var data = builder.Build();
        var calls = new List<(long Offset, int Length)>();

        var scan = NifReader.ScanTextures(
            (offset, destination) =>
            {
                var count = (int)Math.Min(destination.Length, data.Length - offset);
                data.AsSpan((int)offset, count).CopyTo(destination);
                calls.Add((offset, count));
                return count;
            },
            randomAccess: false);

        Assert.Equal((1, true, true), (scan.Textures.Count, calls.All(c => c.Offset == 0), calls.Max(c => c.Length) < data.Length - 100000));
    }

    [Fact]
    public void ScanTextures_SkyrimLeNif_FlagsLegacyFormatAndKeepsTextures()
    {
        var builder = new TestNifBuilder { BsVersion = 83 };
        builder.Add("BSShaderTextureSet", TestNifBuilder.TextureSet(@"textures\le.dds"));

        var scan = NifReader.ScanTextures(builder.Build());

        Assert.Equal((true, @"textures\le.dds", NifReader.LegacyFormatWarningType), (scan.IsLegacyFormat, scan.Textures.Single().TexturePath, scan.WarningBlockTypes.Single()));
    }

    private static TestNifBuilder BigShapeThenTextures()
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Big", new TestVertexLayout(), Enumerable.Repeat(Vertices[0], 30000).ToArray(), Triangle, shader: 1));
        builder.Add("BSLightingShaderProperty", TestNifBuilder.LightingShader(2));
        builder.Add("BSShaderTextureSet", TestNifBuilder.TextureSet(@"textures\big.dds"));
        return builder;
    }
    private static TestNifBuilder SingleShape(TestVertexLayout layout)
    {
        var builder = new TestNifBuilder();
        builder.Add("BSTriShape", builder.TriShape("Shape", layout, Vertices, Triangle));
        return builder;
    }

    private PreviewMesh Read(TestNifBuilder builder) => _reader.Read(@"meshes\test.nif", builder.Build());

    private static void AssertClose(IEnumerable<Vector3> expected, IEnumerable<Vector3> actual)
    {
        var e = expected.ToArray();
        var a = actual.ToArray();
        Assert.True(e.Length == a.Length && e.Zip(a).All(p => Vector3.Distance(p.First, p.Second) < Tolerance), $"Expected [{string.Join(", ", e)}] but got [{string.Join(", ", a)}].");
    }

    private static void AssertClose(IEnumerable<Vector4> expected, IEnumerable<Vector4> actual)
    {
        var e = expected.ToArray();
        var a = actual.ToArray();
        Assert.True(e.Length == a.Length && e.Zip(a).All(p => Vector4.Distance(p.First, p.Second) < Tolerance), $"Expected [{string.Join(", ", e)}] but got [{string.Join(", ", a)}].");
    }
}
