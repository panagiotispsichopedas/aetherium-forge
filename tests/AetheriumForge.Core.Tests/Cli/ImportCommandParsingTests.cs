using AetheriumForge.Cli;
using AetheriumForge.Core.Jobs;

namespace AetheriumForge.Core.Tests.Cli;

public sealed class ImportCommandParsingTests
{
    private readonly CliApp _app = new();

    [Fact]
    public void Parse_ImportWithAllOptions_BindsRequest()
    {
        var result = _app.Root.Parse(@"import D:\P --prototype E:\Modding\TextureGapUpscale --force --dry-run");

        Assert.Equal(
            (0, @"D:\P", new PrototypeImportRequest(@"E:\Modding\TextureGapUpscale", Force: true, DryRun: true)),
            (result.Errors.Count, result.GetValue(_app.Import.Project), _app.Import.RequestFrom(result)));
    }

    [Fact]
    public void Parse_ImportWithoutFlags_DefaultsToRealImport()
    {
        var result = _app.Root.Parse(@"import D:\P --prototype E:\Proto");

        Assert.Equal((0, new PrototypeImportRequest(@"E:\Proto")), (result.Errors.Count, _app.Import.RequestFrom(result)));
    }

    [Theory]
    [InlineData(@"import D:\P")]
    [InlineData(@"import --prototype E:\Proto")]
    public void Parse_ImportMissingInput_ReportsError(string commandLine)
    {
        Assert.NotEmpty(_app.Root.Parse(commandLine).Errors);
    }
}
