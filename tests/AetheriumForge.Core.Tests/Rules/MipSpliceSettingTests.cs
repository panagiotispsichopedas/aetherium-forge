using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Rules;

/// <summary>The <c>mipSplice</c> look control ("Keep original detail at distance", IMPLEMENTATION_GUIDE §9a Q3).</summary>
public sealed class MipSpliceSettingTests
{
    [Fact]
    public void Neutral_MipSplice_IsOn()
    {
        // Assert
        Assert.True(LookSettings.Neutral.MipSplice);
    }

    [Theory]
    [InlineData(TextureKind.Diffuse)]
    [InlineData(TextureKind.Normal)]
    [InlineData(TextureKind.Specular)]
    [InlineData(TextureKind.Glow)]
    [InlineData(TextureKind.Parallax)]
    [InlineData(TextureKind.Backlight)]
    public void GetStableHash_MipSpliceOff_ChangesEveryKindsHash(TextureKind kind)
    {
        // Act
        string off = (LookSettings.Neutral with { MipSplice = false }).GetStableHash(kind);

        // Assert: part of the output hash, so finished jobs are offered for re-queue through the confirm flow.
        Assert.NotEqual(LookSettings.Neutral.GetStableHash(kind), off);
    }

    [Fact]
    public void FromJson_MipSpliceFalse_ResolvesOffAndRoundTrips()
    {
        // Act
        LookOverrides look = LookOverrides.FromJson("""{ "mipSplice": false }""");

        // Assert
        Assert.Equal((false, """{"mipSplice":false}"""), (look.Resolve(null).MipSplice, look.ToJson()));
    }

    [Fact]
    public void ResolveScopes_GroupOffTextureUnset_InheritsGroup()
    {
        // Act
        LookSettings resolved = LookResolver.ResolveScopes(null, new LookOverrides { MipSplice = false }, new LookOverrides { Saturation = 1.2 });

        // Assert
        Assert.False(resolved.MipSplice);
    }

    [Fact]
    public void ForgeRules_GroupLookMipSplice_RoundTripsThroughJson()
    {
        // Arrange
        string json = """{ "groups": [ { "name": "Clutter", "model": "m", "look": { "mipSplice": false } } ] }""";

        // Act
        ForgeRules rules = ForgeRules.FromJson(ForgeRules.FromJson(json).ToJson());

        // Assert
        Assert.False(LookResolver.Resolve(rules, "Clutter", null).MipSplice);
    }
}
