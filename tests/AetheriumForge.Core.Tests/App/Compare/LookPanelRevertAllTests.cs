using AetheriumForge.App.Pages.Compare;
using AetheriumForge.Core.Rules;

namespace AetheriumForge.Core.Tests.App.Compare;

public sealed class LookPanelRevertAllTests
{
    [Fact]
    public void RevertAll_EditsInTwoScopes_ClearsDirty()
    {
        var look = new LookPanelViewModel { Scope = LookScope.Group };
        look.SetValue(LookControl.Contrast, 1.2);
        look.Scope = LookScope.All;
        look.SetValue(LookControl.Saturation, 0.8);

        look.RevertAll();

        Assert.False(look.IsDirty);
    }

    [Fact]
    public void RevertAll_Clean_RaisesNothing()
    {
        var look = new LookPanelViewModel();
        var raised = 0;
        look.LookChanged += (_, _) => raised++;

        look.RevertAll();

        Assert.Equal(0, raised);
    }
}
