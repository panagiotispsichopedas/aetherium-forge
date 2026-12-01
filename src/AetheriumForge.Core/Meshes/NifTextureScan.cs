namespace AetheriumForge.Core.Meshes;

/// <summary>
/// One texture bound by a NIF.
/// </summary>
/// <param name="TexturePath">Canonical texture path.</param>
/// <param name="Slot">The slot it is bound to.</param>
public sealed record MeshTextureBinding(string TexturePath, TextureSlot Slot);

/// <summary>
/// The result of the fast texture pass over a NIF (<see cref="NifReader.ScanTextures(NifRangeReader, bool)"/>): the textures it binds and the block types that a
/// full <see cref="NifReader.Read"/> would warn about.
/// </summary>
/// <param name="Textures">Distinct texture bindings, in block order.</param>
/// <param name="WarningBlockTypes">
/// Distinct block types for which <see cref="NifBlockTypes.ProducesWarning"/> is true, plus <see cref="NifReader.LegacyFormatWarningType"/> for a
/// Skyrim LE NIF.
/// </param>
/// <param name="IsLegacyFormat">Whether the NIF is a Skyrim LE NIF (BS version 83): indexed for its textures, but not drawable by the preview.</param>
public sealed record NifTextureScan(IReadOnlyList<MeshTextureBinding> Textures, IReadOnlyList<string> WarningBlockTypes, bool IsLegacyFormat = false);

/// <summary>
/// Reads NIF bytes at an offset (see <see cref="NifReader.ScanTextures(NifRangeReader, bool)"/>).
/// </summary>
/// <param name="offset">The offset in the NIF.</param>
/// <param name="destination">Receives the bytes.</param>
/// <returns>The number of bytes read; fewer than <c>destination.Length</c> only at the end of the file.</returns>
public delegate int NifRangeReader(long offset, Span<byte> destination);
