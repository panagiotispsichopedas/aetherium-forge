namespace AetheriumForge.Core.Meshes;

/// <summary>
/// The block types the NIF reader understands, and the non-visual ones it skips without a warning.
/// </summary>
public static class NifBlockTypes
{
    /// <summary>The lighting shader block.</summary>
    public const string LightingShader = "BSLightingShaderProperty";

    /// <summary>The effect shader block.</summary>
    public const string EffectShader = "BSEffectShaderProperty";

    /// <summary>The texture set block.</summary>
    public const string TextureSet = "BSShaderTextureSet";

    /// <summary>The alpha property block.</summary>
    public const string AlphaProperty = "NiAlphaProperty";

    /// <summary>The dynamic (facegen) tri-shape, not supported.</summary>
    public const string DynamicTriShape = "BSDynamicTriShape";

    /// <summary>The skin instance block.</summary>
    public const string SkinInstance = "NiSkinInstance";

    /// <summary>The dismember skin instance block.</summary>
    public const string DismemberSkinInstance = "BSDismemberSkinInstance";

    /// <summary>The skin partition block.</summary>
    public const string SkinPartition = "NiSkinPartition";

    /// <summary>Node types whose leading fields are a plain <c>NiNode</c>; trailing type-specific fields are skipped by block size.</summary>
    internal static readonly HashSet<string> Nodes = new(StringComparer.Ordinal)
    {
        "NiNode", "BSFadeNode", "BSLeafAnimNode", "BSTreeNode", "BSMultiBoundNode", "NiBillboardNode", "BSOrderedNode", "NiSwitchNode",
        "NiLODNode", "BSValueNode", "BSBlastNode", "BSDamageStage", "BSMasterParticleSystem", "BSRangeNode", "BSDebrisNode", "NiBone",
        "BSFaceGenNiNode",
    };

    /// <summary>Tri-shape types whose leading fields are a plain <c>BSTriShape</c>; trailing LOD or segment data is skipped by block size.</summary>
    internal static readonly HashSet<string> TriShapes = new(StringComparer.Ordinal) { "BSTriShape", "BSMeshLODTriShape", "BSSubIndexTriShape" };

    /// <summary>Types the reader parses or uses (directly or through a reference).</summary>
    internal static readonly HashSet<string> Handled = new(StringComparer.Ordinal)
    {
        LightingShader, EffectShader, TextureSet, AlphaProperty, DynamicTriShape, SkinInstance, DismemberSkinInstance, SkinPartition, "NiSkinData",
    };

    /// <summary>Types that always add a warning when present (partly supported features).</summary>
    internal static readonly HashSet<string> PartlySupported = new(StringComparer.Ordinal) { EffectShader, DynamicTriShape, SkinInstance, DismemberSkinInstance };

    private static readonly HashSet<string> Silent = new(StringComparer.Ordinal)
    {
        "BSXFlags", "BSBound", "NiCamera", "BSInvMarker", "BSFurnitureMarkerNode", "BSFurnitureMarker", "NiTextKeyExtraData", "NiDefaultAVObjectPalette",
        "NiControllerSequence", "NiControllerManager", "NiTransformData", "NiFloatData", "NiBoolData", "NiPosData", "NiBSplineData",
        "NiBSplineBasisData", "BSDecalPlacementVectorExtraData", "BSConnectPoint::Parents", "BSConnectPoint::Children", "BSClothExtraData",
        "BSBehaviorGraphExtraData", "NiStringExtraData", "NiIntegerExtraData", "NiIntegersExtraData", "NiFloatExtraData", "NiFloatsExtraData",
        "NiBooleanExtraData", "BSEyeCenterExtraData", "BSWArray", "BSDistantObjectLargeRefExtraData", "BSLagBoneController",
    };

    private static readonly string[] SilentSuffixes = ["Controller", "Interpolator", "ExtraData"];

    private static readonly string[] SilentPrefixes = ["bhk", "hk", "NiPhysX", "NiPSys", "BSPSys", "BSMultiBound"];

    /// <summary>
    /// Returns whether a block of this type makes <see cref="NifReader.Read"/> add a warning: unknown visual blocks it skips, and the
    /// partly supported ones (effect shaders, dynamic and skinned shapes).
    /// </summary>
    /// <param name="type">The block type name.</param>
    /// <returns><see langword="true"/> when the type produces a warning.</returns>
    public static bool ProducesWarning(string type)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (PartlySupported.Contains(type))
        {
            return true;
        }

        return !IsKnown(type) && !IsSilent(type);
    }

    /// <summary>Returns whether the reader parses or uses this type.</summary>
    /// <param name="type">The block type name.</param>
    /// <returns><see langword="true"/> when known.</returns>
    internal static bool IsKnown(string type) => Nodes.Contains(type) || TriShapes.Contains(type) || Handled.Contains(type);

    /// <summary>Returns whether this type carries nothing the preview draws (collision, animation, extra data).</summary>
    /// <param name="type">The block type name.</param>
    /// <returns><see langword="true"/> when the type is skipped without a warning.</returns>
    internal static bool IsSilent(string type) =>
        Silent.Contains(type)
        || SilentSuffixes.Any(s => type.EndsWith(s, StringComparison.Ordinal))
        || SilentPrefixes.Any(p => type.StartsWith(p, StringComparison.Ordinal));
}
