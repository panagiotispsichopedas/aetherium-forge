using AetheriumForge.Cli;
using AetheriumForge.Cli.Commands;
using AetheriumForge.Core.Packaging;

namespace AetheriumForge.Core.Tests.Cli;

public sealed class PackageCommandParsingTests
{
    private readonly CliApp _app = new();

    [Fact]
    public void Parse_PackageWithAllOptions_BindsOptions()
    {
        var result = _app.Root.Parse(@"package --project D:\P --name ""Gap Filler"" --version 2.1.0 --max-archive-mb 512");

        Assert.Equal(
            (0, @"D:\P", new PackageOptions("Gap Filler", "2.1.0", 512L * 1024 * 1024)),
            (result.Errors.Count, result.GetValue(_app.Package.Project), _app.Package.OptionsFrom(result)));
    }

    [Fact]
    public void Parse_PackageWithoutOptions_UsesContractDefaults()
    {
        var result = _app.Root.Parse("package");

        Assert.Equal((0, new PackageOptions()), (result.Errors.Count, _app.Package.OptionsFrom(result)));
    }

    [Theory]
    [InlineData("package --max-archive-mb 0")]
    [InlineData("package --max-archive-mb 4096")]
    [InlineData("package --max-archive-mb lots")]
    [InlineData(@"package --name """"")]
    [InlineData("package --version \" \"")]
    [InlineData("package --name \"a\u0001b\"")]
    public void Parse_PackageInvalidInput_ReportsError(string commandLine)
    {
        var result = _app.Root.Parse(commandLine);

        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void DefaultMaxArchiveMb_MatchesContractDefault()
    {
        Assert.Equal(PackageOptions.DefaultMaxArchiveBytes, PackageCommand.DefaultMaxArchiveMb * 1024L * 1024);
    }
}
