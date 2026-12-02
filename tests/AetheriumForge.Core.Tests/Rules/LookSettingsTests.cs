using AetheriumForge.Core.Rules;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Rules;

public sealed class LookSettingsTests
{
    /// <summary>SHA-256 of the canonical neutral JSON (denoise left out, mipSplice true), checked independently with Python's hashlib.</summary>
    private const string NeutralHash = "a4d93a910307fe09";

    [Fact]
    public void GetStableHash_Neutral_IsPinned()
    {
        // Act
        string hash = LookSettings.Neutral.GetStableHash();

        // Assert: pinned so that a change to the canonical form (which would mark every finished job as changed) is deliberate.
        Assert.Equal(NeutralHash, hash);
    }

    [Fact]
    public void GetStableHash_EqualSettings_GiveEqualHashes()
    {
        // Arrange
        var a = new LookSettings { Saturation = 1.25, Sharpen = new SharpenSettings(0.5, 2.0) };
        var b = new LookSettings { Saturation = 1.25, Sharpen = new SharpenSettings(0.5, 2.0) };

        // Act
        var hashes = (a.GetStableHash(), b.GetStableHash());

        // Assert
        Assert.Equal(hashes.Item1, hashes.Item2);
    }

    [Fact]
    public void GetStableHash_DifferentSettings_GiveDifferentHashes()
    {
        // Act
        string changed = (LookSettings.Neutral with { Temperature = 0.1 }).GetStableHash();

        // Assert
        Assert.NotEqual(LookSettings.Neutral.GetStableHash(), changed);
    }

    [Fact]
    public void GetStableHash_NegativeZero_HashesLikeZero()
    {
        // Act
        string hash = (LookSettings.Neutral with { Brightness = -0.0 }).GetStableHash();

        // Assert
        Assert.Equal(LookSettings.Neutral.GetStableHash(), hash);
    }

    [Fact]
    public void GetStableHash_AnyLook_Is16LowercaseHexDigits()
    {
        // Act
        string hash = (LookSettings.Neutral with { Denoise = 0.5 }).GetStableHash();

        // Assert
        Assert.Matches("^[0-9a-f]{16}$", hash);
    }

    [Fact]
    public void IsNeutral_DefaultLook_IsTrue()
    {
        // Act
        bool neutral = new LookSettings().IsNeutral;

        // Assert
        Assert.True(neutral);
    }

    [Fact]
    public void GetStableHash_DiffuseKindAndNormalStrengthChanged_IsUnchanged()
    {
        // Act
        string changed = (LookSettings.Neutral with { NormalStrength = 2.0, SpecularScale = 0.5 }).GetStableHash(TextureKind.Diffuse);

        // Assert
        Assert.Equal(LookSettings.Neutral.GetStableHash(TextureKind.Diffuse), changed);
    }

    [Fact]
    public void GetStableHash_NormalKindAndNormalStrengthChanged_Changes()
    {
        // Act
        string changed = (LookSettings.Neutral with { NormalStrength = 2.0 }).GetStableHash(TextureKind.Normal);

        // Assert
        Assert.NotEqual(LookSettings.Neutral.GetStableHash(TextureKind.Normal), changed);
    }

    [Fact]
    public void GetStableHash_NormalKindAndGradingChanged_IsUnchanged()
    {
        // Act
        string changed = (LookSettings.Neutral with { Saturation = 0.2, Sharpen = new SharpenSettings(1, 1) }).GetStableHash(TextureKind.Normal);

        // Assert
        Assert.Equal(LookSettings.Neutral.GetStableHash(TextureKind.Normal), changed);
    }

    [Fact]
    public void GetStableHash_ParallaxKindAndAiStrengthChanged_IsUnchanged()
    {
        // Act
        string changed = (LookSettings.Neutral with { AiStrength = 0.3 }).GetStableHash(TextureKind.Parallax);

        // Assert
        Assert.Equal(LookSettings.Neutral.GetStableHash(TextureKind.Parallax), changed);
    }

    [Fact]
    public void GetStableHash_DenoiseChanged_IsUnchanged()
    {
        // Act
        var hashes = ((LookSettings.Neutral with { Denoise = 0.7 }).GetStableHash(), (LookSettings.Neutral with { Denoise = 0.7 }).GetStableHash(TextureKind.Diffuse));

        // Assert
        Assert.Equal((LookSettings.Neutral.GetStableHash(), LookSettings.Neutral.GetStableHash(TextureKind.Diffuse)), hashes);
    }

    [Theory]
    [InlineData(TextureKind.Diffuse)]
    [InlineData(TextureKind.Normal)]
    [InlineData(TextureKind.Specular)]
    public void GetStableHash_SourceAnchorChanged_ChangesModelKinds(TextureKind kind)
    {
        // Act
        string changed = LookSettings.ModelOnly.GetStableHash(kind);

        // Assert
        Assert.NotEqual(LookSettings.Neutral.GetStableHash(kind), changed);
    }

    [Fact]
    public void GetStableHash_ParallaxKindAndSourceAnchorChanged_IsUnchanged()
    {
        // Act
        string changed = LookSettings.ModelOnly.GetStableHash(TextureKind.Parallax);

        // Assert
        Assert.Equal(LookSettings.Neutral.GetStableHash(TextureKind.Parallax), changed);
    }

    [Theory]
    [InlineData(TextureKind.Diffuse, """{"aiStrength":1,"sharpen":{"amount":0,"radius":1},"brightness":0,"contrast":1,"gamma":1,"saturation":1,"temperature":0}""")]
    [InlineData(TextureKind.Normal, """{"aiStrength":1,"normalStrength":1,"specularScale":1}""")]
    public void GetStableHash_NeutralLook_DiffersFromThePreMergeHash(TextureKind kind, string preMergeCanonicalJson)
    {
        // Arrange: the hash a neutral job recorded before the frequency merge (Q2), from the old canonical form.
        string preMerge = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(preMergeCanonicalJson)).AsSpan(0, 8));

        // Act
        string hash = LookSettings.Neutral.GetStableHash(kind);

        // Assert: every finished colour and normal job counts as changed (and re-queues only through the confirm flow).
        Assert.NotEqual(preMerge, hash);
    }

    [Fact]
    public void GetStableHash_PreMergeCanonicalForm_ReproducesThePreviousPin()
    {
        // Arrange: guards the reconstruction used above against the hash pinned before Q2.
        const string Json = """{"aiStrength":1,"sharpen":{"amount":0,"radius":1},"brightness":0,"contrast":1,"gamma":1,"saturation":1,"temperature":0,"normalStrength":1,"specularScale":1}""";

        // Act
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Json)).AsSpan(0, 8));

        // Assert
        Assert.Equal("971652fd19d635bf", hash);
    }
}
