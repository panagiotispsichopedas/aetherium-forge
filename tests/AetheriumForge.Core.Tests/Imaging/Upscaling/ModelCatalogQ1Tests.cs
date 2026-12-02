using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Models;

namespace AetheriumForge.Core.Tests.Imaging.Upscaling;

public sealed class ModelCatalogQ1Tests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", $"catalog-q1-{Guid.NewGuid():N}");

    public ModelCatalogQ1Tests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Discover_SidecarWithNormalEncodingAndQualityTier_ReadsThem()
    {
        // Arrange
        File.WriteAllBytes(Path.Combine(_folder, "normal-rg0-bc1.onnx"), [1]);
        File.WriteAllText(Path.Combine(_folder, "normal-rg0-bc1.json"), """{ "normalEncoding": "RG0", "qualityTier": "Quality" }""");

        // Act
        var model = Assert.Single(ModelCatalog.Discover(_folder));

        // Assert
        Assert.Equal(("rg0", "quality", true), (model.NormalEncoding, model.QualityTier, model.IsRg0Normal));
    }

    [Fact]
    public void Discover_NoSidecar_IsPlainRgbModel()
    {
        // Arrange
        File.WriteAllBytes(Path.Combine(_folder, "custom.onnx"), [1]);

        // Act
        var model = Assert.Single(ModelCatalog.Discover(_folder));

        // Assert
        Assert.Equal((null, false), (model.NormalEncoding, model.IsRg0Normal));
    }

    [Theory]
    [InlineData("realesrgan-x4plus", true)]
    [InlineData("realesrgan-x4plus-fp16", true)]
    [InlineData("realesr-general-x4v3", false)]
    [InlineData("texturedat2", false)]
    [InlineData(null, false)]
    public void IsWithdrawn_Name_OnlyX4Plus(string? name, bool expected)
    {
        // Act
        var withdrawn = ModelCatalog.IsWithdrawn(name);

        // Assert
        Assert.Equal(expected, withdrawn);
    }

    [Fact]
    public void Parse_ManifestWithQualityTierAndNormalEncoding_ReadsOptionalFields()
    {
        // Arrange
        const string json = """
            { "schemaVersion": 1, "release": "models-v2", "models": [ {
              "name": "texturedat2", "fileName": "texturedat2.onnx",
              "url": "https://github.com/panagiotispsichopedas/aetherium-forge/releases/download/models-v2/texturedat2.onnx",
              "size": 10, "sha256": "0000000000000000000000000000000000000000000000000000000000000000",
              "qualityTier": "quality", "normalEncoding": "rg0", "attribution": "by someone", "futureField": 1 } ] }
            """;

        // Act
        var model = Assert.Single(ModelManifest.Parse(System.Text.Encoding.UTF8.GetBytes(json)).Models);

        // Assert
        Assert.Equal(("quality", "rg0", "by someone"), (model.QualityTier, model.NormalEncoding, model.Attribution));
    }
}
