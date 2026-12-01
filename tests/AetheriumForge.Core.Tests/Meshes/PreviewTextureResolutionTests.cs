using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Rendering.Textures;

namespace AetheriumForge.Core.Tests.Meshes;

public sealed class PreviewTextureResolutionTests
{
    private const string Output = @"C:\project\output";
    private const string Diffuse = @"textures\clutter\barrel01.dds";

    private static readonly TextureOrigin Vanilla = new("Skyrim - Textures3.bsa", IsVanilla: true);

    [Fact]
    public void Plan_UpscaledFileExists_AfterIsUpscaled()
    {
        var upscaled = Path.Combine(Output, Diffuse);

        var plan = PreviewTextureResolution.Plan(TextureSlot.Diffuse, Diffuse, _ => Vanilla, Output, path => path == upscaled);

        Assert.Equal((AfterTextureSource.Upscaled, upscaled, Vanilla), (plan.After, plan.UpscaledFile, plan.Before));
    }

    [Fact]
    public void Plan_FinishedFileAndPreview_FinishedFileWins()
    {
        var upscaled = Path.Combine(Output, Diffuse);

        var plan = PreviewTextureResolution.Plan(TextureSlot.Diffuse, Diffuse, _ => Vanilla, Output, path => path == upscaled, _ => true);

        Assert.Equal(AfterTextureSource.Upscaled, plan.After);
    }

    [Fact]
    public void Plan_OnlyPreview_AfterIsPreview()
    {
        var plan = PreviewTextureResolution.Plan(TextureSlot.Diffuse, Diffuse, _ => Vanilla, Output, _ => false, path => path == Diffuse);

        Assert.Equal(AfterTextureSource.Preview, plan.After);
    }

    [Fact]
    public void Plan_OnlyVanilla_AfterIsSameAsBefore()
    {
        var plan = PreviewTextureResolution.Plan(TextureSlot.Diffuse, Diffuse, _ => Vanilla, Output, _ => false);

        Assert.Equal((AfterTextureSource.SameAsBefore, (string?)null, Vanilla), (plan.After, plan.UpscaledFile, plan.Before));
    }

    [Fact]
    public void Plan_NowhereToBeFound_IsMissing()
    {
        var plan = PreviewTextureResolution.Plan(TextureSlot.Normal, Diffuse, _ => null, Output, _ => false);

        Assert.Equal(AfterTextureSource.Missing, plan.After);
    }

    [Fact]
    public void Plan_NoProject_NeverLooksForOutput()
    {
        var plan = PreviewTextureResolution.Plan(TextureSlot.Diffuse, Diffuse, _ => Vanilla, outputRoot: null, _ => throw new InvalidOperationException("must not probe"));

        Assert.Equal(AfterTextureSource.SameAsBefore, plan.After);
    }

    [Fact]
    public void Plan_NifStylePath_IsCanonicalisedBeforeLookup()
    {
        string? looked = null;

        PreviewTextureResolution.Plan(TextureSlot.Diffuse, @"Data\Textures/Clutter\Barrel01.DDS", p =>
        {
            looked = p;
            return Vanilla;
        }, Output, _ => false);

        Assert.Equal(Diffuse, looked);
    }

    [Fact]
    public void Locate_LooseFile_WinsOverArchive()
    {
        var data = @"C:\game\data";
        using var locator = new LoadOrderTextureLocator(data, new Dictionary<string, TextureOrigin> { [Diffuse] = Vanilla }, path => path == Path.Combine(data, Diffuse));

        Assert.Equal(new TextureOrigin(LoadOrderTextureLocator.LooseOrigin, IsVanilla: false), locator.Locate(Diffuse));
    }

    [Fact]
    public void Locate_ArchiveOnly_ReturnsArchiveWinner()
    {
        using var locator = new LoadOrderTextureLocator(@"C:\game\data", new Dictionary<string, TextureOrigin> { [Diffuse] = Vanilla }, _ => false);

        Assert.Equal(Vanilla, locator.Locate(Diffuse));
    }

    [Fact]
    public void Locate_Unknown_ReturnsNull()
    {
        using var locator = new LoadOrderTextureLocator(@"C:\game\data", new Dictionary<string, TextureOrigin>(), _ => false);

        Assert.Null(locator.Locate(Diffuse));
    }

    [Fact]
    public void Build_MissingSlots_UseNeutralSet()
    {
        var sets = MeshTextureSets.Build([new Dictionary<TextureSlot, LoadedPreviewTexture>()]);

        Assert.Equal((PreviewTextureSet.Neutral.Diffuse, PreviewTextureSet.Neutral.Normal), (sets[0]!.Before.Diffuse, sets[0]!.After.Normal));
    }

    [Fact]
    public void Build_SameImageInTwoParts_SharesOneTexture()
    {
        var image = new RgbaImage(1, 1, [1, 2, 3, 4]);
        var plan = new PreviewTexturePlan(TextureSlot.Diffuse, Diffuse, Vanilla, null);
        var slot = new Dictionary<TextureSlot, LoadedPreviewTexture> { [TextureSlot.Diffuse] = new(plan, image, image, null) };

        var sets = MeshTextureSets.Build([slot, slot]);

        Assert.Same(sets[0]!.Before.Diffuse, sets[1]!.After.Diffuse);
    }

    [Theory]
    [InlineData(@"textures\x\lamp_g.dds", true)]
    [InlineData(@"textures\x\lamp_glow.dds", true)]
    [InlineData(@"textures\actors\character\male\malebody_1_sk.dds", false)]
    public void IsGlowMap_ByName(string path, bool expected)
    {
        Assert.Equal(expected, MeshTextureSets.IsGlowMap(path));
    }
}
