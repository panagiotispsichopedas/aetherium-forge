using System.Numerics;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Geometry;
using AetheriumForge.Rendering.Textures;
using AetheriumForge.Rendering.Viewport;

namespace AetheriumForge.Core.Tests.Rendering;

public sealed class GeometryTests
{
    // One quad in the XY plane facing +Z, U along +X, V along -Y (V runs down the image, as in D3D).
    private static readonly Vector3[] QuadPositions = [new(0, 0, 0), new(1, 0, 0), new(1, -1, 0), new(0, -1, 0)];
    private static readonly Vector3[] QuadNormals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ];
    private static readonly Vector2[] QuadUvs = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
    private static readonly int[] QuadIndices = [0, 3, 1, 1, 3, 2];

    [Fact]
    public void Generate_PlanarQuad_TangentFollowsU()
    {
        var tangents = TangentGenerator.Generate(QuadPositions, QuadNormals, QuadUvs, QuadIndices);

        Assert.All(tangents, t => Assert.Equal(new Vector3(1, 0, 0), Round(new Vector3(t.X, t.Y, t.Z))));
    }

    [Fact]
    public void Generate_PlanarQuad_BitangentFollowsV()
    {
        var tangents = TangentGenerator.Generate(QuadPositions, QuadNormals, QuadUvs, QuadIndices);

        // cross(N, T) × w must point along +V, which is -Y here.
        Assert.All(tangents, t => Assert.Equal(new Vector3(0, -1, 0), Round(Vector3.Cross(Vector3.UnitZ, new Vector3(t.X, t.Y, t.Z)) * t.W)));
    }

    [Fact]
    public void Generate_MirroredUvs_FlipsHandedness()
    {
        Vector2[] mirrored = [.. QuadUvs.Select(uv => new Vector2(1 - uv.X, uv.Y))];

        var tangents = TangentGenerator.Generate(QuadPositions, QuadNormals, mirrored, QuadIndices);

        Assert.All(tangents, t => Assert.Equal((new Vector3(-1, 0, 0), 1f), (Round(new Vector3(t.X, t.Y, t.Z)), t.W)));
    }

    [Fact]
    public void Generate_DegenerateUvs_FallsBackToUnitTangentPerpendicularToNormal()
    {
        var flat = new Vector2[4];

        var tangents = TangentGenerator.Generate(QuadPositions, QuadNormals, flat, QuadIndices);

        Assert.All(tangents, t => Assert.Equal((1f, 0f), (MathF.Round(new Vector3(t.X, t.Y, t.Z).Length(), 4), MathF.Round(t.Z, 4))));
    }

    [Fact]
    public void Generate_Sphere_TangentsAreOrthogonalToNormals()
    {
        var part = SyntheticMeshes.Sphere(segments: 16, rings: 8).Parts[0];

        var tangents = TangentGenerator.Generate(part.Positions, part.Normals, part.TexCoords, part.Indices);

        Assert.All(Enumerable.Range(0, tangents.Length), i => Assert.True(MathF.Abs(Vector3.Dot(part.Normals[i], new Vector3(tangents[i].X, tangents[i].Y, tangents[i].Z))) < 1e-4f));
    }

    [Fact]
    public void Generate_MismatchedLengths_Throws()
    {
        Assert.Throws<ArgumentException>(() => TangentGenerator.Generate(QuadPositions, QuadNormals[..2], QuadUvs, QuadIndices));
    }

    [Fact]
    public void FromExisting_NonOrthogonalTangent_IsOrthogonalised()
    {
        var tangents = TangentGenerator.FromExisting([Vector3.UnitZ], [new Vector3(1, 0, 1)], [new Vector3(0, 1, 0)]);

        Assert.Equal((new Vector3(1, 0, 0), 1f), (Round(new Vector3(tangents[0].X, tangents[0].Y, tangents[0].Z)), tangents[0].W));
    }

    [Fact]
    public void Build_PartWithoutTangentsOrColours_FillsDefaults()
    {
        var part = new MeshPart("quad", QuadPositions, QuadNormals, [], [], QuadUvs, [], QuadIndices, SyntheticMeshes.DefaultMaterial);

        var data = GpuMeshData.Build(part);

        // Vertex 1: position (1, 0, 0), normal +Z, derived tangent +X with handedness -1 (V runs along -Y), UV (1, 0), white.
        var vertex = data.Vertices.AsSpan(GpuMeshData.FloatsPerVertex, GpuMeshData.FloatsPerVertex).ToArray().Select(f => MathF.Round(f, 4) + 0f);
        Assert.Equal([1f, 0f, 0f, 0f, 0f, 1f, 1f, 0f, 0f, -1f, 1f, 0f, 1f, 1f, 1f, 1f], vertex);
    }

    [Fact]
    public void Build_IndexOutOfRange_Throws()
    {
        var part = new MeshPart("bad", QuadPositions, QuadNormals, [], [], QuadUvs, [], [0, 1, 9], SyntheticMeshes.DefaultMaterial);

        Assert.Throws<ArgumentException>(() => GpuMeshData.Build(part));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SyntheticMeshes_AllShapes_AreValidAndWoundOutward(int shape)
    {
        var mesh = shape switch
        {
            0 => SyntheticMeshes.Sphere(segments: 24, rings: 12),
            1 => SyntheticMeshes.Cube(),
            _ => SyntheticMeshes.BumpyPlane(divisions: 8),
        };
        var part = mesh.Parts[0];

        // Every triangle's geometric normal agrees with its vertex normals (counter-clockwise front faces).
        var outward = Enumerable.Range(0, part.Indices.Count / 3).All(t =>
        {
            int a = part.Indices[t * 3], b = part.Indices[(t * 3) + 1], c = part.Indices[(t * 3) + 2];
            var face = Vector3.Cross(part.Positions[b] - part.Positions[a], part.Positions[c] - part.Positions[a]);
            return Vector3.Dot(face, part.Normals[a] + part.Normals[b] + part.Normals[c]) > 0f;
        });
        Assert.True(outward);
    }

    [Fact]
    public void Sphere_50kVariant_HasAboutFiftyThousandTriangles()
    {
        var part = SyntheticMeshes.Sphere(segments: 160, rings: 161).Parts[0];

        Assert.Equal(160 * 160 * 2, part.Indices.Count / 3);
    }

    [Fact]
    public void CreateBrickSets_Before_IsBlurrierThanAfter()
    {
        var (before, after) = ProceduralTextures.CreateBrickSets(128);

        Assert.True(Roughness(before.Diffuse) < Roughness(after.Diffuse) * 0.8, $"{Roughness(before.Diffuse)} vs {Roughness(after.Diffuse)}");
    }

    [Theory]
    [InlineData(0.5, 1000, 500, true)]
    [InlineData(0.5, 1000, 511, true)]
    [InlineData(0.5, 1000, 530, false)]
    public void IsInGrabArea_PointerNearLine_MatchesGrabWidth(double position, double width, double x, bool expected)
    {
        Assert.Equal(expected, SplitGeometry.IsInGrabArea(x, position, width));
    }

    [Fact]
    public void PositionFromX_OutsideControl_Clamps()
    {
        Assert.Equal((0d, 1d), (SplitGeometry.PositionFromX(-50, 400), SplitGeometry.PositionFromX(900, 400)));
    }

    private static Vector3 Round(Vector3 v) => new(MathF.Round(v.X, 4) + 0f, MathF.Round(v.Y, 4) + 0f, MathF.Round(v.Z, 4) + 0f);

    private static double Roughness(TextureImage image)
    {
        double sum = 0;
        for (var i = 4; i < image.Rgba.Length; i += 4)
        {
            sum += Math.Abs(image.Rgba[i] - image.Rgba[i - 4]);
        }

        return sum / (image.Width * image.Height);
    }
}
