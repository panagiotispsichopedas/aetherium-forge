using AetheriumForge.App.Pages.Compare;
using AetheriumForge.Core.Rules;

namespace AetheriumForge.Core.Tests.App.Compare;

/// <summary>The Style → Look "Keep original detail at distance" toggle (IMPLEMENTATION_GUIDE §9a Q3).</summary>
public sealed class LookPanelMipSpliceTests
{
    [Fact]
    public void MipSplice_Default_IsOnAndUnset()
    {
        // Arrange
        var look = new LookPanelViewModel();

        // Assert
        Assert.Equal((true, (bool?)null), (look.MipSplice, look.CurrentOverrides.MipSplice));
    }

    [Fact]
    public void MipSplice_TurnedOffAtGroup_StoresAtGroupAndMarksDirty()
    {
        // Arrange
        var look = new LookPanelViewModel { Scope = LookScope.Group };

        // Act
        look.MipSplice = false;

        // Assert
        Assert.Equal(((bool?)false, true, false), (look.Working(LookScope.Group).MipSplice, look.IsScopeDirty, look.ToSettings().MipSplice));
    }

    [Fact]
    public void MipSplice_TextureScope_InheritsGroupValue()
    {
        // Arrange
        var look = new LookPanelViewModel { Scope = LookScope.Group };
        look.MipSplice = false;

        // Act
        look.Scope = LookScope.Texture;

        // Assert
        Assert.Equal((false, (bool?)null), (look.MipSplice, look.CurrentOverrides.MipSplice));
    }

    [Fact]
    public void ApplyPreset_KeepsScopeMipSplice()
    {
        // Arrange
        var look = new LookPanelViewModel { Scope = LookScope.Group };
        look.MipSplice = false;

        // Act
        look.ApplyPreset(LookSettings.Neutral with { Saturation = 1.2 });

        // Assert
        Assert.False(look.MipSplice);
    }
}
