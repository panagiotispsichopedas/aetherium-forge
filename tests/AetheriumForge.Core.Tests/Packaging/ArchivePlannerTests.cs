using AetheriumForge.Core.Packaging;

namespace AetheriumForge.Core.Tests.Packaging;

public sealed class ArchivePlannerTests
{
    private const string OutputRoot = @"D:\Project\output";

    [Fact]
    public void Split_NoFiles_ReturnsNoPlugins()
    {
        var plugins = ArchivePlanner.Split([], 100);

        Assert.Empty(plugins);
    }

    [Fact]
    public void Split_UnderLimit_OnePluginWithPrimaryArchive()
    {
        var plugins = ArchivePlanner.Split([File("textures\\b.dds", 40), File("textures\\a.dds", 50)], 100);

        Assert.Equal(
            ("AetheriumForge - Textures 01.esp", "AetheriumForge - Textures 01.bsa", 2, 90L),
            (plugins.Single().PluginName, plugins.Single().Archives.Single().ArchiveName, plugins.Single().Archives.Single().Files.Count, plugins.Single().Archives.Single().TotalBytes));
    }

    [Fact]
    public void Split_OverLimit_FillsSecondArchiveOfSamePlugin()
    {
        var plugins = ArchivePlanner.Split([File("textures\\a.dds", 60), File("textures\\b.dds", 60)], 100);

        Assert.Equal(
            ["AetheriumForge - Textures 01.bsa", "AetheriumForge - Textures 01 - Textures.bsa"],
            plugins.Single().Archives.Select(a => a.ArchiveName));
    }

    [Fact]
    public void Split_ExactlyAtLimit_StaysInOneArchive()
    {
        var plugins = ArchivePlanner.Split([File("textures\\a.dds", 50), File("textures\\b.dds", 50)], 100);

        Assert.Single(plugins.Single().Archives);
    }

    [Fact]
    public void Split_FiveArchives_PairsThemIntoThreeNumberedPlugins()
    {
        var files = Enumerable.Range(0, 5).Select(i => File($"textures\\f{i}.dds", 80));

        var plugins = ArchivePlanner.Split(files, 100);

        Assert.Equal(
            [
                "AetheriumForge - Textures 01.esp: AetheriumForge - Textures 01.bsa, AetheriumForge - Textures 01 - Textures.bsa",
                "AetheriumForge - Textures 02.esp: AetheriumForge - Textures 02.bsa, AetheriumForge - Textures 02 - Textures.bsa",
                "AetheriumForge - Textures 03.esp: AetheriumForge - Textures 03.bsa",
            ],
            plugins.Select(p => $"{p.PluginName}: {string.Join(", ", p.Archives.Select(a => a.ArchiveName))}"));
    }

    [Fact]
    public void Split_UnsortedInput_FillsArchivesInPathOrder()
    {
        var plugins = ArchivePlanner.Split([File("textures\\c.dds", 60), File("textures\\a.dds", 60), File("textures\\b.dds", 60)], 100);

        Assert.Equal(
            ["textures\\a.dds", "textures\\b.dds", "textures\\c.dds"],
            plugins.SelectMany(p => p.Archives).SelectMany(a => a.Files).Select(f => f.ArchivePath));
    }

    [Fact]
    public void Split_FileLargerThanLimit_GetsArchiveOfItsOwn()
    {
        var plugins = ArchivePlanner.Split([File("textures\\a.dds", 10), File("textures\\b.dds", 500), File("textures\\c.dds", 10)], 100);

        Assert.Equal([1, 1, 1], plugins.SelectMany(p => p.Archives).Select(a => a.Files.Count));
    }

    [Fact]
    public void Split_DuplicatePath_Throws()
    {
        Assert.Throws<ArgumentException>(() => ArchivePlanner.Split([File("textures\\a.dds", 1), File("TEXTURES\\A.dds", 1)], 100));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(ArchivePlanner.MaxAllowedArchiveBytes + 1)]
    public void Split_LimitOutOfRange_Throws(long limit)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ArchivePlanner.Split([File("textures\\a.dds", 1)], limit));
    }

    [Fact]
    public void TryResolveOutput_TexturePath_ResolvesUnderOutputTextures()
    {
        var accepted = ArchivePlanner.TryResolveOutput(OutputRoot, "Textures/Clutter/Bucket01.DDS", out var archivePath, out var outputFile);

        Assert.Equal((true, @"textures\clutter\bucket01.dds", @"D:\Project\output\textures\clutter\bucket01.dds"), (accepted, archivePath, outputFile));
    }

    [Theory]
    [InlineData(@"textures\.aetherium-tmp\a.dds")]
    [InlineData(@"textures\..\forge.db")]
    [InlineData(@"textures\.\a.dds")]
    [InlineData(@"meshes\a.nif")]
    [InlineData(@"textures")]
    [InlineData(@"C:\textures\a.dds")]
    [InlineData("")]
    [InlineData(@"textures\con.dds")]
    [InlineData(@"textures\lpt1\a.dds")]
    public void TryResolveOutput_UnsafeOrStagingPath_IsRejected(string jobPath)
    {
        Assert.False(ArchivePlanner.TryResolveOutput(OutputRoot, jobPath, out _, out _));
    }

    [Theory]
    [InlineData("Aetherium Forge Textures", "1.0.0", "Aetherium Forge Textures 1.0.0.zip")]
    [InlineData("My: Mod?", "2.0", "My_ Mod_ 2.0.zip")]
    [InlineData("???", " ", "___.zip")]
    [InlineData("  ", "1.0", "Aetherium Forge Textures 1.0.zip")]
    public void Zip_NameAndVersion_GivesSafeFileName(string name, string version, string expected)
    {
        Assert.Equal(expected, PackageNames.Zip(name, version));
    }

    [Theory]
    [InlineData("Gap\u0001Filler", false)]
    [InlineData("Gap\nFiller", false)]
    [InlineData("Gap Filler ü", true)]
    public void IsValidText_Text_RejectsControlCharacters(string text, bool expected)
    {
        Assert.Equal(expected, PackageNames.IsValidText(text));
    }

    [Fact]
    public void PluginDescription_ManyModels_StaysWithinLimit()
    {
        var models = Enumerable.Range(0, 200).Select(i => $"some-very-long-model-name-{i:000}").ToList();
        var facts = new PackageFacts("Mod", "1.0", models, null, 10, DateTimeOffset.UnixEpoch);

        var description = PackageDocuments.PluginDescription(facts, 10);

        Assert.Equal((true, true), (description.Length <= PackageDocuments.MaxPluginDescriptionLength, description.Contains("+197 more", StringComparison.Ordinal)));
    }

    private static ArchiveFile File(string path, long length) => new(path, $@"D:\Project\output\{path}", length);
}
