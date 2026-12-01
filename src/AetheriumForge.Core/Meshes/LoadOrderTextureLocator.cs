using AetheriumForge.Core.Archives;
using AetheriumForge.Core.Common;
using AetheriumForge.Core.Game;
using AetheriumForge.Core.Pipeline;

namespace AetheriumForge.Core.Meshes;

/// <summary>
/// Where the game loads a texture from.
/// </summary>
/// <param name="Origin">The archive name, or <see cref="LoadOrderTextureLocator.LooseOrigin"/> for a loose file in Data.</param>
/// <param name="IsVanilla">Whether the winning copy comes from a base-game archive (the base tier of <see cref="ArchiveTiers"/>).</param>
public sealed record TextureOrigin(string Origin, bool IsVanilla)
{
    /// <summary>Gets a value indicating whether the texture is a loose file.</summary>
    public bool IsLoose => Origin == LoadOrderTextureLocator.LooseOrigin;
}

/// <summary>
/// Finds the copy of a texture that the game actually loads (M9 3D preview, "before"): loose files in Data win over every archive, and
/// among archives the last one in load order wins (base archives first, then the plugins' archives, as in <see cref="ArchiveTiers"/>).
/// Reads go through <see cref="ArchiveTextureSource"/>.
/// </summary>
public sealed class LoadOrderTextureLocator : IDisposable
{
    /// <summary>The <see cref="TextureOrigin.Origin"/> of loose files.</summary>
    public const string LooseOrigin = "loose";

    private readonly string _dataFolder;
    private readonly IReadOnlyDictionary<string, TextureOrigin> _archiveWinners;
    private readonly Func<string, bool> _looseExists;
    private readonly ArchiveTextureSource _source;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoadOrderTextureLocator"/> class from an already-resolved archive map.
    /// </summary>
    /// <param name="dataFolder">The game's Data folder.</param>
    /// <param name="archiveWinners">Canonical texture path → winning archive.</param>
    /// <param name="looseExists">Tells whether a loose file exists (full path); defaults to <see cref="File.Exists(string)"/>.</param>
    public LoadOrderTextureLocator(string dataFolder, IReadOnlyDictionary<string, TextureOrigin> archiveWinners, Func<string, bool>? looseExists = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataFolder);
        ArgumentNullException.ThrowIfNull(archiveWinners);

        _dataFolder = Path.GetFullPath(dataFolder);
        _archiveWinners = archiveWinners;
        _looseExists = looseExists ?? File.Exists;
        _source = new ArchiveTextureSource(_dataFolder);
    }

    /// <summary>Gets the number of textures found in archives.</summary>
    public int ArchiveTextureCount => _archiveWinners.Count;

    /// <summary>
    /// Reads the directories of every archive in the load order and records the winning archive of each texture.
    /// </summary>
    /// <param name="profile">The game profile.</param>
    /// <param name="cancellationToken">Cancels between archives.</param>
    /// <returns>The locator and the archives that the load order names but that do not exist.</returns>
    public static (LoadOrderTextureLocator Locator, IReadOnlyList<string> MissingArchives) Build(GameProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var (baseArchives, modArchives) = ArchiveTiers.Split(profile);
        var winners = new Dictionary<string, TextureOrigin>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var (name, isVanilla) in baseArchives.Select(a => (a, true)).Concat(modArchives.Select(a => (a, false))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(profile.DataFolder, name);
            if (!File.Exists(path))
            {
                missing.Add(name);
                continue;
            }

            using var reader = BsaReader.Open(path);
            var origin = new TextureOrigin(name, isVanilla);
            foreach (var entry in reader.Entries)
            {
                if (entry.Path.StartsWith(MeshPaths.TexturesPrefix, StringComparison.Ordinal))
                {
                    winners[entry.Path] = origin;
                }
            }
        }

        return (new LoadOrderTextureLocator(profile.DataFolder, winners), missing);
    }

    /// <summary>Finds the winning copy of a texture.</summary>
    /// <param name="texturePath">The texture path (any form <see cref="MeshPaths.CanonicalTexture"/> accepts).</param>
    /// <returns>The origin, or <see langword="null"/> when the load order has no such texture.</returns>
    public TextureOrigin? Locate(string texturePath)
    {
        ArgumentNullException.ThrowIfNull(texturePath);

        var canonical = MeshPaths.CanonicalTexture(texturePath);
        if (canonical.Length == 0)
        {
            return null;
        }

        if (_looseExists(Path.Combine(_dataFolder, canonical)))
        {
            return new TextureOrigin(LooseOrigin, IsVanilla: false);
        }

        return _archiveWinners.GetValueOrDefault(canonical);
    }

    /// <summary>Reads the winning copy of a texture.</summary>
    /// <param name="texturePath">The texture path.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The DDS bytes, or <see langword="null"/> when the load order has no such texture.</returns>
    public async Task<byte[]?> ReadAsync(string texturePath, CancellationToken cancellationToken = default)
    {
        var origin = Locate(texturePath);
        if (origin is null)
        {
            return null;
        }

        var canonical = MeshPaths.CanonicalTexture(texturePath);
        return origin.IsLoose
            ? await File.ReadAllBytesAsync(Path.Combine(_dataFolder, canonical), cancellationToken).ConfigureAwait(false)
            : await _source.ReadAsync(canonical, origin.Origin, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose() => _source.Dispose();
}
