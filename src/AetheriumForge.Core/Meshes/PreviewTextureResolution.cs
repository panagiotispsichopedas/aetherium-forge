using AetheriumForge.Core.Imaging;

namespace AetheriumForge.Core.Meshes;

/// <summary>What the "after" half of the 3D preview shows for one texture.</summary>
public enum AfterTextureSource
{
    /// <summary>The finished upscaled file from the project's output folder.</summary>
    Upscaled = 0,

    /// <summary>No upscaled file yet: "after" shows the same texture as "before".</summary>
    SameAsBefore = 1,

    /// <summary>Neither the load order nor the output folder has the texture: both halves show a neutral placeholder.</summary>
    Missing = 2,

    /// <summary>No finished file, but an on-demand preview upscale (M9d "Upscale this mesh's textures").</summary>
    Preview = 3,
}

/// <summary>
/// Where the before and after halves of the 3D preview get one texture slot from.
/// </summary>
/// <param name="Slot">The texture slot.</param>
/// <param name="TexturePath">The canonical texture path.</param>
/// <param name="Before">The copy the game loads, or <see langword="null"/> when the load order has none.</param>
/// <param name="UpscaledFile">The finished upscaled file, or <see langword="null"/> when there is none yet.</param>
/// <param name="HasPreview">Whether an on-demand preview upscale exists (used only when there is no finished file).</param>
public sealed record PreviewTexturePlan(TextureSlot Slot, string TexturePath, TextureOrigin? Before, string? UpscaledFile, bool HasPreview = false)
{
    /// <summary>Gets what "after" shows: the finished output file, else the on-demand preview, else the same as before.</summary>
    public AfterTextureSource After =>
        UpscaledFile is not null ? AfterTextureSource.Upscaled
        : HasPreview ? AfterTextureSource.Preview
        : Before is not null ? AfterTextureSource.SameAsBefore
        : AfterTextureSource.Missing;
}

/// <summary>
/// Decides the before/after sources of a texture: before = the game's current winning copy; after = the finished upscaled file in the
/// project's output folder (<c>&lt;output&gt;\textures\...</c>, where the forge writes it) when one exists, otherwise the same as before.
/// </summary>
public static class PreviewTextureResolution
{
    /// <summary>Gets the path where the forge writes the upscaled copy of a texture.</summary>
    /// <param name="outputRoot">The project's output folder.</param>
    /// <param name="texturePath">The texture path.</param>
    /// <returns>The file path.</returns>
    public static string UpscaledPath(string outputRoot, string texturePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);
        ArgumentNullException.ThrowIfNull(texturePath);

        return Path.Combine(outputRoot, MeshPaths.CanonicalTexture(texturePath));
    }

    /// <summary>Plans one texture slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="texturePath">The texture path from the mesh.</param>
    /// <param name="locate">Finds the winning copy in the load order (usually <see cref="LoadOrderTextureLocator.Locate"/>).</param>
    /// <param name="outputRoot">The project's output folder, or <see langword="null"/> when there is no project.</param>
    /// <param name="fileExists">Tells whether a file exists; defaults to <see cref="File.Exists(string)"/>.</param>
    /// <param name="hasPreview">Tells whether an on-demand preview upscale exists for a canonical path; <see langword="null"/> means none.</param>
    /// <returns>The plan: the finished output file first, then the preview, then the same as before.</returns>
    public static PreviewTexturePlan Plan(
        TextureSlot slot,
        string texturePath,
        Func<string, TextureOrigin?> locate,
        string? outputRoot,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? hasPreview = null)
    {
        ArgumentNullException.ThrowIfNull(texturePath);
        ArgumentNullException.ThrowIfNull(locate);

        fileExists ??= File.Exists;
        var canonical = MeshPaths.CanonicalTexture(texturePath);
        var upscaled = string.IsNullOrWhiteSpace(outputRoot) ? null : UpscaledPath(outputRoot, canonical);
        var finished = upscaled is not null && fileExists(upscaled) ? upscaled : null;
        return new PreviewTexturePlan(slot, canonical, locate(canonical), finished, finished is null && hasPreview?.Invoke(canonical) == true);
    }
}

/// <summary>
/// One decoded texture slot of a mesh part.
/// </summary>
/// <param name="Plan">Where the halves come from.</param>
/// <param name="Before">The decoded before image, or <see langword="null"/> when missing or undecodable.</param>
/// <param name="After">The decoded after image (the same instance as <paramref name="Before"/> when there is no upscaled file).</param>
/// <param name="Error">Why a half could not be decoded, or <see langword="null"/>.</param>
public sealed record LoadedPreviewTexture(PreviewTexturePlan Plan, RgbaImage? Before, RgbaImage? After, string? Error);

/// <summary>
/// Decodes the textures of a mesh for the 3D preview: every slot of every part, before from the load order and after from the project's
/// output folder (see <see cref="PreviewTextureResolution"/>). Each file is decoded once even when several parts share it.
/// </summary>
public sealed class MeshPreviewTextureLoader
{
    private readonly LoadOrderTextureLocator _locator;
    private readonly ITextureCodec _codec;
    private readonly string _workFolder;
    private readonly string? _outputRoot;

    /// <summary>
    /// Initializes a new instance of the <see cref="MeshPreviewTextureLoader"/> class.
    /// </summary>
    /// <param name="locator">Finds and reads the winning textures.</param>
    /// <param name="codec">Decodes DDS files to RGBA.</param>
    /// <param name="workFolder">A scratch folder for decoding archive textures.</param>
    /// <param name="outputRoot">The project's output folder, or <see langword="null"/> (after = before).</param>
    public MeshPreviewTextureLoader(LoadOrderTextureLocator locator, ITextureCodec codec, string workFolder, string? outputRoot)
    {
        ArgumentNullException.ThrowIfNull(locator);
        ArgumentNullException.ThrowIfNull(codec);
        ArgumentException.ThrowIfNullOrWhiteSpace(workFolder);

        _locator = locator;
        _codec = codec;
        _workFolder = workFolder;
        _outputRoot = outputRoot;
    }

    /// <summary>Decodes the given slots of every part.</summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="slots">The slots to load (the preview draws diffuse, normal and glow).</param>
    /// <param name="cancellationToken">Cancels between textures.</param>
    /// <returns>Per part (in <see cref="PreviewMesh.Parts"/> order), the loaded slots.</returns>
    public Task<IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>>> LoadAsync(PreviewMesh mesh, IReadOnlyCollection<TextureSlot> slots, CancellationToken cancellationToken = default) =>
        LoadAsync(mesh, slots, null, cancellationToken);

    /// <summary>Decodes the given slots of every part; where no finished file exists, an on-demand preview upscale is "after".</summary>
    /// <param name="mesh">The mesh.</param>
    /// <param name="slots">The slots to load (the preview draws diffuse, normal and glow).</param>
    /// <param name="previews">On-demand preview upscales by canonical texture path, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels between textures.</param>
    /// <returns>Per part (in <see cref="PreviewMesh.Parts"/> order), the loaded slots.</returns>
    public async Task<IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>>> LoadAsync(
        PreviewMesh mesh,
        IReadOnlyCollection<TextureSlot> slots,
        IReadOnlyDictionary<string, RgbaImage>? previews,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(slots);

        Directory.CreateDirectory(_workFolder);
        var decoded = new Dictionary<string, (RgbaImage? Image, string? Error)>(StringComparer.OrdinalIgnoreCase);
        var result = new List<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>>();
        foreach (var part in mesh.Parts)
        {
            var loaded = new Dictionary<TextureSlot, LoadedPreviewTexture>();
            foreach (var (slot, path) in part.Material.Textures)
            {
                if (!slots.Contains(slot))
                {
                    continue;
                }

                var plan = PreviewTextureResolution.Plan(slot, path, _locator.Locate, _outputRoot, hasPreview: previews is null ? null : previews.ContainsKey);
                var before = plan.Before is null ? (null, "not in the load order") : await DecodeCachedAsync(decoded, $"before|{plan.TexturePath}", () => DecodeWinnerAsync(plan.TexturePath, cancellationToken)).ConfigureAwait(false);
                (RgbaImage? Image, string? Error) after = plan.After switch
                {
                    AfterTextureSource.Upscaled => await DecodeCachedAsync(decoded, $"after|{plan.UpscaledFile}", () => DecodeFileAsync(plan.UpscaledFile!, cancellationToken)).ConfigureAwait(false),
                    AfterTextureSource.Preview => (previews![plan.TexturePath], null),
                    _ => before,
                };
                loaded[slot] = new LoadedPreviewTexture(plan, before.Image, after.Image, before.Error ?? after.Error);
            }

            result.Add(loaded);
        }

        return result;
    }

    private static async Task<(RgbaImage? Image, string? Error)> DecodeCachedAsync(Dictionary<string, (RgbaImage?, string?)> cache, string key, Func<Task<RgbaImage>> decode)
    {
        if (cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        (RgbaImage?, string?) value;
        try
        {
            value = (await decode().ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is TexconvException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            value = (null, ex.Message);
        }

        cache[key] = value;
        return value;
    }

    private async Task<RgbaImage> DecodeWinnerAsync(string texturePath, CancellationToken cancellationToken)
    {
        var bytes = await _locator.ReadAsync(texturePath, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"{texturePath} is not in the load order.", texturePath);
        var temp = Path.Combine(_workFolder, $"{Guid.NewGuid():N}{Path.GetExtension(texturePath)}");
        await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
        try
        {
            return await _codec.DecodeAsync(temp, _workFolder, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private Task<RgbaImage> DecodeFileAsync(string file, CancellationToken cancellationToken) => _codec.DecodeAsync(file, _workFolder, cancellationToken);
}
