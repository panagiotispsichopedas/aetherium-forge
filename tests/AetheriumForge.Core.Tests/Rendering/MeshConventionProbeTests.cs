using System.Numerics;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Geometry;
using AetheriumForge.Rendering.Textures;

namespace AetheriumForge.Core.Tests.Rendering;

public sealed class MeshConventionProbeTests
{
    private static readonly Vector3[] Positions = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)];
    private static readonly Vector3[] UpNormals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ];
    private static readonly Vector2[] Uvs = [new(0, 1), new(1, 1), new(0, 0)];

    [Fact]
    public void CounterClockwiseShare_CcwTriangle_IsOne()
    {
        var part = new MeshPart("t", Positions, UpNormals, [], [], Uvs, [], [0, 1, 2], SyntheticMeshes.DefaultMaterial);

        Assert.Equal(1f, MeshConventionProbe.CounterClockwiseShare(part));
    }

    [Fact]
    public void CounterClockwiseShare_CwTriangle_IsZero()
    {
        var part = new MeshPart("t", Positions, UpNormals, [], [], Uvs, [], [0, 2, 1], SyntheticMeshes.DefaultMaterial);

        Assert.Equal(0f, MeshConventionProbe.CounterClockwiseShare(part));
    }

    [Fact]
    public void MeasureTangents_SkyrimSwappedArrays_BitangentFollowsU()
    {
        // U grows along +X and V grows along -Y; Skyrim stores the +U direction in its "bitangent" array.
        Vector3[] tangentArray = [-Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitY];
        Vector3[] bitangentArray = [Vector3.UnitX, Vector3.UnitX, Vector3.UnitX];
        var part = new MeshPart("t", Positions, UpNormals, tangentArray, bitangentArray, Uvs, [], [0, 1, 2], SyntheticMeshes.DefaultMaterial);

        var alignment = MeshConventionProbe.MeasureTangents(part)!;

        Assert.Equal((1f, 1f), (MathF.Round(alignment.BitangentVsU, 3), MathF.Round(alignment.TangentVsV, 3)));
    }

    [Fact]
    public void Build_SwappedArrays_TangentFollowsU()
    {
        Vector3[] tangentArray = [-Vector3.UnitY, -Vector3.UnitY, -Vector3.UnitY];
        Vector3[] bitangentArray = [Vector3.UnitX, Vector3.UnitX, Vector3.UnitX];
        var part = new MeshPart("t", Positions, UpNormals, tangentArray, bitangentArray, Uvs, [], [0, 1, 2], SyntheticMeshes.DefaultMaterial);

        var data = GpuMeshData.Build(part);

        // Tangent xyz of vertex 0 is +X (the +U direction), handedness -1 because +V runs along -Y.
        Assert.Equal([1f, 0f, 0f, -1f], data.Vertices.AsSpan(GpuMeshData.TangentOffset, 4).ToArray().Select(f => MathF.Round(f, 4) + 0f));
    }

    [Fact]
    public void MeasureGreenCurl_ProceduralSkyrimStyleMap_PrefersGreenDown()
    {
        var map = ProceduralTextures.CreateBrickSets(128).Before.Normal;

        var (up, down) = MeshConventionProbe.MeasureGreenCurl(map);

        Assert.True(down < up, $"green up {up}, green down {down}");
    }

    [Fact]
    public void FitModelSpaceChannels_SkyrimOrder_IsBestFit()
    {
        // A vertex normal of +Y stored the Skyrim way: X in red, Y in blue, Z in green, so +Y is (128, 128, 255).
        var map = TextureImage.Solid(128, 128, 255, 255);
        Vector3[] normals = [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY];
        var part = new MeshPart("t", Positions, normals, [], [], Uvs, [], [0, 1, 2], SyntheticMeshes.DefaultMaterial);

        var fits = MeshConventionProbe.FitModelSpaceChannels(part, map);

        Assert.Contains("Y=+B", fits[0].Mapping, StringComparison.Ordinal);
    }
}
