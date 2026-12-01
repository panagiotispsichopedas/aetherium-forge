using AetheriumForge.Core.Meshes;

namespace AetheriumForge.Core.Tests.Meshes;

public sealed class MeshPathsTests
{
    [Theory]
    [InlineData(@"textures\clutter\hay\hay01.dds", @"textures\clutter\hay\hay01.dds")]
    [InlineData(@"Textures\Clutter\Hay\Hay01.DDS", @"textures\clutter\hay\hay01.dds")]
    [InlineData("clutter/hay/hay01.dds", @"textures\clutter\hay\hay01.dds")]
    [InlineData(@"\textures\clutter\hay01.dds", @"textures\clutter\hay01.dds")]
    [InlineData(@"Data\Textures\clutter\hay01.dds", @"textures\clutter\hay01.dds")]
    [InlineData(@"C:\Games\Skyrim\Data\Textures\clutter\hay01.dds", @"textures\clutter\hay01.dds")]
    [InlineData("  ", "")]
    [InlineData("", "")]
    public void CanonicalTexture_VariousForms_ReturnsCanonicalPath(string input, string expected)
    {
        Assert.Equal(expected, MeshPaths.CanonicalTexture(input));
    }

    [Theory]
    [InlineData(@"Meshes\Clutter\HayBale01.NIF", @"meshes\clutter\haybale01.nif")]
    [InlineData("clutter/haybale01.nif", @"meshes\clutter\haybale01.nif")]
    public void CanonicalMesh_VariousForms_ReturnsCanonicalPath(string input, string expected)
    {
        Assert.Equal(expected, MeshPaths.CanonicalMesh(input));
    }
}
