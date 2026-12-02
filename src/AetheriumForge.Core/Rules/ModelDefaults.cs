using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Imaging;

namespace AetheriumForge.Core.Rules;

/// <summary>
/// The default models of IMPLEMENTATION_GUIDE §9a and the one-time switch of existing projects away from the withdrawn realesrgan-x4plus.
/// </summary>
public static class ModelDefaults
{
    /// <summary>
    /// How many times slower TextureDAT2 runs than general-x4v3 on the reference GTX 1080 at their calibrated, TDR-safe tiles (about 141
    /// against 0.46 s/MP: TextureDAT2 gets a 64 px tile under the 1 s per-tile limit, §9a), used to estimate the Quality cost before
    /// TextureDAT2 is calibrated.
    /// </summary>
    public const double QualitySlowdownEstimate = 300.0;

    /// <summary>Returns <see langword="true"/> when <paramref name="model"/> is the Quality model family (TextureDAT2), any precision.</summary>
    /// <param name="model">A model name.</param>
    /// <returns><see langword="true"/> for TextureDAT2.</returns>
    public static bool IsQualityModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) && string.Equals(GpuProfiler.GetModelFamily(model.Trim()), ForgeRules.QualityModel, StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns <see langword="true"/> when any group's model or normal model is withdrawn (§9a).</summary>
    /// <param name="rules">The rules.</param>
    /// <returns><see langword="true"/> when the rules still name realesrgan-x4plus.</returns>
    public static bool UsesWithdrawnModel(ForgeRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return rules.Groups.Any(group => ModelCatalog.IsWithdrawn(group.Model) || ModelCatalog.IsWithdrawn(group.NormalModel));
    }

    /// <summary>
    /// Returns <paramref name="rules"/> with every withdrawn model replaced by the new defaults (§9a "Switch to the new default models"): a
    /// withdrawn <see cref="GroupRule.Model"/> becomes <see cref="ForgeRules.DefaultModel"/>, and a group whose normal maps ran on a withdrawn
    /// model (its own <see cref="GroupRule.NormalModel"/>, or its model when it has none) gets <see cref="ForgeRules.DefaultNormalModel"/>.
    /// Groups on other models, looks, sizes and patterns are unchanged.
    /// </summary>
    /// <param name="rules">The rules.</param>
    /// <returns>The switched rules (the same instance when nothing is withdrawn).</returns>
    public static ForgeRules SwitchToDefaultModels(ForgeRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (!UsesWithdrawnModel(rules))
        {
            return rules;
        }

        return rules with
        {
            Groups =
            [
                .. rules.Groups.Select(group =>
                {
                    var normalOnWithdrawn = ModelCatalog.IsWithdrawn(group.NormalModel) || (group.NormalModel is null && ModelCatalog.IsWithdrawn(group.Model));
                    return group with
                    {
                        Model = ModelCatalog.IsWithdrawn(group.Model) ? ForgeRules.DefaultModel : group.Model,
                        NormalModel = normalOnWithdrawn ? ForgeRules.DefaultNormalModel : group.NormalModel,
                    };
                }),
            ],
        };
    }
}
