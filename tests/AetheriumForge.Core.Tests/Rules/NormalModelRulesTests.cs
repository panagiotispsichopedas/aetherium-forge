using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Rules;

public sealed class NormalModelRulesTests
{
    private static DdsHeader Header(int size) => new(size, size, 1, "DXT1", null, false);

    private static ForgeRules OneGroup(string model, string? normalModel) =>
        new() { Groups = [new GroupRule { Name = "All", Model = model, NormalModel = normalModel }] };

    [Theory]
    [InlineData(TextureKind.Normal, "normal-rg0-bc1")]
    [InlineData(TextureKind.Diffuse, "realesr-general-x4v3")]
    [InlineData(TextureKind.Specular, "realesr-general-x4v3")]
    public void ModelFor_NormalModelSet_UsesItOnlyForNormalMaps(TextureKind kind, string expected)
    {
        // Arrange
        var group = new GroupRule { Name = "g", Model = "realesr-general-x4v3", NormalModel = "normal-rg0-bc1" };

        // Act
        var model = group.ModelFor(kind);

        // Assert
        Assert.Equal(expected, model);
    }

    [Fact]
    public void Evaluate_JsonWithoutNormalModel_NormalMapFallsBackToModel()
    {
        // Arrange (rules written before Q1)
        var rules = ForgeRules.FromJson("""{ "groups": [ { "name": "All", "match": ["*"], "model": "my-model" } ] }""");

        // Act
        var decision = new RuleEvaluator(rules).Evaluate(@"textures\clutter\a_n.dds", Header(512));

        // Assert
        Assert.Equal((null, "my-model"), (rules.Groups[0].NormalModel, decision.Model));
    }

    [Fact]
    public void Evaluate_NormalModelSet_NormalMapUsesIt()
    {
        // Act
        var decision = new RuleEvaluator(OneGroup("fast", "normals")).Evaluate(@"textures\clutter\a_n.dds", Header(512));

        // Assert
        Assert.Equal("normals", decision.Model);
    }

    [Fact]
    public void ToJson_NormalModel_RoundTrips()
    {
        // Arrange
        var rules = OneGroup("fast", "normals");

        // Act
        var restored = ForgeRules.FromJson(rules.ToJson());

        // Assert
        Assert.Equal("normals", restored.Groups[0].NormalModel);
    }

    [Fact]
    public void FromJson_EmptyNormalModel_IsNull()
    {
        // Act
        var rules = ForgeRules.FromJson("""{ "groups": [ { "name": "All", "model": "m", "normalModel": " " } ] }""");

        // Assert
        Assert.Null(rules.Groups[0].NormalModel);
    }

    [Fact]
    public void Default_Groups_UseTheNewDefaultModels()
    {
        // Act
        var models = ForgeRules.Default.Groups.Select(g => (g.Model, g.NormalModel)).Distinct().ToList();

        // Assert
        Assert.Equal([(ForgeRules.DefaultModel, ForgeRules.DefaultNormalModel)], models);
    }

    [Fact]
    public void SwitchToDefaultModels_WithdrawnModel_ReplacesModelAndNormalModel()
    {
        // Arrange
        var rules = new ForgeRules
        {
            Groups =
            [
                new GroupRule { Name = "Old", Model = "realesrgan-x4plus" },
                new GroupRule { Name = "Fp16", Model = "realesrgan-x4plus-fp16", NormalModel = "my-normals" },
                new GroupRule { Name = "Custom", Model = "my-model" },
            ],
        };

        // Act
        var switched = ModelDefaults.SwitchToDefaultModels(rules);

        // Assert
        Assert.Equal(
            [("realesr-general-x4v3", "normal-rg0-bc1"), ("realesr-general-x4v3", "my-normals"), ("my-model", null)],
            switched.Groups.Select(g => (g.Model, g.NormalModel)));
    }

    [Fact]
    public void SwitchToDefaultModels_NothingWithdrawn_ReturnsSameRules()
    {
        // Arrange
        var rules = ForgeRules.Default;

        // Act
        var switched = ModelDefaults.SwitchToDefaultModels(rules);

        // Assert
        Assert.Same(rules, switched);
    }

    [Theory]
    [InlineData("texturedat2", true)]
    [InlineData("TextureDAT2-fp16", true)]
    [InlineData("realesr-general-x4v3", false)]
    [InlineData(null, false)]
    public void IsQualityModel_Name_RecognisesTextureDat2(string? model, bool expected)
    {
        // Act
        var quality = ModelDefaults.IsQualityModel(model);

        // Assert
        Assert.Equal(expected, quality);
    }
}
