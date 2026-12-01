using System.Text.Json;
using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Rules;

public sealed class IncludeSkippedTests
{
    private static DdsHeader Header(int width, int height) => new(width, height, 1, "DXT1", null, false);

    private static RuleEvaluator Evaluator(params SkipReason[] include) => new(ForgeRules.Default with { IncludeSkipped = include });

    [Fact]
    public void Evaluate_TooSmallIncluded_Upscales()
    {
        // Act
        var decision = Evaluator(SkipReason.TooSmall).Evaluate(@"textures\clutter\coin.dds", Header(64, 64));

        // Assert
        Assert.Equal((SkipReason.None, 256), (decision.Skip, decision.TargetWidth));
    }

    [Fact]
    public void Evaluate_TooSmallNotIncluded_Skips()
    {
        // Act
        var decision = Evaluator().Evaluate(@"textures\clutter\coin.dds", Header(64, 64));

        // Assert
        Assert.Equal(SkipReason.TooSmall, decision.Skip);
    }

    [Fact]
    public void Evaluate_AlreadyAtCapIncluded_ForgesAtItsOwnSize()
    {
        // Act: Clutter caps at 2048.
        var decision = Evaluator(SkipReason.AlreadyAtCap).Evaluate(@"textures\clutter\rug.dds", Header(4096, 2048));

        // Assert
        Assert.Equal((SkipReason.None, 4096, 2048), (decision.Skip, decision.TargetWidth, decision.TargetHeight));
    }

    [Fact]
    public void Evaluate_SkippedKindIncluded_FindsAGroup()
    {
        // Act
        var decision = Evaluator(SkipReason.SkippedKind).Evaluate(@"textures\clutter\shiny_e.dds", Header(512, 512));

        // Assert
        Assert.Equal((SkipReason.None, "Clutter"), (decision.Skip, decision.Group));
    }

    [Fact]
    public void ToJson_IncludeSkipped_RoundTrips()
    {
        // Arrange
        var rules = ForgeRules.Default with { IncludeSkipped = [SkipReason.AlreadyAtCap, SkipReason.TooSmall] };

        // Act
        var read = ForgeRules.FromJson(rules.ToJson());

        // Assert
        Assert.Equal(rules, read);
    }

    [Fact]
    public void ToJson_NothingIncluded_OmitsTheProperty()
    {
        // Act
        var json = ForgeRules.Default.ToJson();

        // Assert
        Assert.DoesNotContain("includeSkipped", json, StringComparison.Ordinal);
    }

    [Fact]
    public void FromJson_CubemapIncluded_IsRejected()
    {
        // Arrange
        const string json = """{ "groups": [ { "name": "All", "match": ["*"], "model": "m" } ], "includeSkipped": ["Cubemap"] }""";

        // Act
        var exception = Record.Exception(() => ForgeRules.FromJson(json));

        // Assert
        Assert.IsType<JsonException>(exception);
    }
}
