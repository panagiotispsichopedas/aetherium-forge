namespace AetheriumForge.Core.Meshes;

/// <summary>
/// The phases of <see cref="TextureMeshIndex.BuildAsync"/>.
/// </summary>
public enum MeshIndexPhase
{
    /// <summary>Reading the archive directories in load order.</summary>
    Archives,

    /// <summary>Enumerating loose meshes under <c>Data\meshes</c>.</summary>
    LooseFiles,

    /// <summary>Reading the texture sets of new or changed meshes.</summary>
    Parsing,

    /// <summary>Writing the index to <c>forge.db</c>.</summary>
    Writing,
}

/// <summary>
/// Progress of <see cref="TextureMeshIndex.BuildAsync"/>.
/// </summary>
/// <param name="Phase">The current phase.</param>
/// <param name="Done">Items done in this phase.</param>
/// <param name="Total">Items in this phase, or 0 when unknown.</param>
public sealed record MeshIndexProgress(MeshIndexPhase Phase, int Done, int Total);

/// <summary>
/// The outcome of a texture-to-mesh index build.
/// </summary>
/// <param name="Meshes">Winning meshes in the load order (one per path).</param>
/// <param name="VanillaMeshes">Winning meshes that come from a base-game archive.</param>
/// <param name="Parsed">Meshes read in this build (new or changed).</param>
/// <param name="Reused">Meshes whose index rows were kept because their source did not change.</param>
/// <param name="Failed">Meshes that could not be read (in this build or kept from an earlier one).</param>
/// <param name="Removed">Meshes dropped from the index because they no longer win or no longer exist.</param>
/// <param name="TextureLinks">Rows in the texture-to-mesh table.</param>
/// <param name="DistinctTextures">Distinct textures used by at least one mesh.</param>
/// <param name="Elapsed">Wall-clock time of the build.</param>
/// <param name="WarningBlockTypes">For each block type that a full read warns about, the number of meshes that contain it.</param>
/// <param name="FailureReasons">For each failure message, the number of meshes that failed with it.</param>
/// <param name="MissingArchives">Archives referenced by the load order that are missing or unreadable.</param>
public sealed record MeshIndexBuildResult(
    int Meshes,
    int VanillaMeshes,
    int Parsed,
    int Reused,
    int Failed,
    int Removed,
    int TextureLinks,
    int DistinctTextures,
    TimeSpan Elapsed,
    IReadOnlyDictionary<string, int> WarningBlockTypes,
    IReadOnlyDictionary<string, int> FailureReasons,
    IReadOnlyList<string> MissingArchives);
