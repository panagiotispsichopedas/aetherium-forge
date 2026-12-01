using AetheriumForge.Cli;

namespace AetheriumForge.Core.Tests.Cli;

public sealed class MeshCommandParsingTests
{
    private readonly CliApp _app = new();

    [Fact]
    public void Parse_MeshIndexWithProject_BindsProject()
    {
        var result = _app.Root.Parse(@"mesh-index --project D:\P");

        Assert.Equal((0, @"D:\P"), (result.Errors.Count, result.GetValue(_app.MeshIndex.Project)));
    }

    [Fact]
    public void Parse_MeshInfoWithTexture_BindsTexture()
    {
        var result = _app.Root.Parse(@"mesh-info textures\clutter\hay\hay01.dds");

        Assert.Equal((0, @"textures\clutter\hay\hay01.dds"), (result.Errors.Count, result.GetValue(_app.MeshInfo.Texture)));
    }

    [Fact]
    public void Parse_MeshInfoWithoutTexture_ReportsError()
    {
        Assert.NotEmpty(_app.Root.Parse("mesh-info").Errors);
    }
}
