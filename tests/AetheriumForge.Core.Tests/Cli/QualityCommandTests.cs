using AetheriumForge.Cli;
using AetheriumForge.Cli.Commands;
using AetheriumForge.Core.Imaging.Quality;

namespace AetheriumForge.Core.Tests.Cli;

public sealed class QualityCommandTests
{
    private static readonly string[] TwoTextures = [@"textures\a.dds", @"textures\b.dds"];

    private readonly CliApp _app = new();

    [Fact]
    public void Parse_QualityWithTextures_BindsProjectAndEveryTexture()
    {
        // Act
        var result = _app.Root.Parse(@"quality D:\P --texture textures\a.dds --texture textures\b.dds");

        // Assert
        Assert.Equal(
            (0, @"D:\P", string.Join('|', TwoTextures)),
            (result.Errors.Count, result.GetValue(_app.Quality.Project), string.Join('|', result.GetValue(_app.Quality.Texture) ?? [])));
    }

    [Fact]
    public void Parse_QualityWithoutArguments_IsValid()
    {
        // Act
        var result = _app.Root.Parse("quality");

        // Assert
        Assert.Equal((0, (string?)null), (result.Errors.Count, result.GetValue(_app.Quality.Project)));
    }

    [Fact]
    public void ReferenceTextures_AreTheFiveStudyTextures()
    {
        // Assert
        Assert.Equal(5, QualityCommand.ReferenceTextures.Count);
    }

    [Fact]
    public void FormatTable_ReportAndProblem_FormatsOneRowEach()
    {
        // Arrange
        var report = new QualityReport(-0.12, 0.97, 1.05, 0.61, 0.985, 1.1, 0.04) { LanczosLocalContrast = 0.975, LanczosSsim = 0.99 };

        // Act
        var lines = QualityCommand.FormatTable([(@"textures\a\hay01.dds", report, null), (@"textures\b\x.dds", null, "not in the project")]);

        // Assert
        Assert.Equal(
            ["hay01.dds                      -0.12    0.970  0.975   1.050  0.985  0.990  0.610   1.10  0.040  ok", "x.dds                        not in the project"],
            lines.Skip(2));
    }
}
