using AetheriumForge.App.Pages.Compare;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Rules;

namespace AetheriumForge.App.Pages.Style;

/// <summary>The outcome of one on-demand preview upscale (<see cref="IMeshTextureUpscaler.UpscaleAsync"/>).</summary>
/// <param name="Image">The upscaled texture with the project's look applied, or <see langword="null"/> when it is not available now.</param>
/// <param name="UnavailableReason">Why it is not available (a run or another app holds the GPU), or <see langword="null"/>.</param>
public sealed record MeshTextureUpscale(RgbaImage? Image, string? UnavailableReason);

/// <summary>
/// Upscales single textures on demand for the 3D preview's "after" half ("Upscale this mesh's textures", M9d), through the Style preview's
/// pipeline: the same GPU work lock and preview gate, blocked during a forge run.
/// </summary>
public interface IMeshTextureUpscaler
{
    /// <summary>Gets a value indicating whether GPU upscaling is allowed now (no forge run is active).</summary>
    bool IsAvailable { get; }

    /// <summary>Upscales one texture at its job's target size with its group's model and applies the stored look.</summary>
    /// <param name="job">The texture's job row.</param>
    /// <param name="progress">Progress of this texture, 0 to 1.</param>
    /// <param name="cancellationToken">Cancels the upscale.</param>
    /// <returns>The image, or why it is not available.</returns>
    Task<MeshTextureUpscale> UpscaleAsync(JobRecord job, IProgress<double>? progress, CancellationToken cancellationToken);

    /// <summary>Releases the GPU sessions the upscales created (after a batch).</summary>
    /// <param name="cancellationToken">Cancels the wait for an upscale in flight.</param>
    /// <returns>A task that completes when the sessions are released.</returns>
    Task ReleaseGpuAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The production <see cref="IMeshTextureUpscaler"/> over the Style preview's <see cref="PreviewEngine"/>: the upscaled sample is cached
/// by the engine (memory and the project's <c>work\preview</c> disk cache, the temporary preview location), then the project's applied
/// look (all, group and texture levels) is rendered onto it.
/// </summary>
public sealed class PreviewMeshTextureUpscaler : IMeshTextureUpscaler
{
    private readonly PreviewEngine _engine;
    private readonly ICompareProjectData _data;

    /// <summary>Initializes a new instance of the <see cref="PreviewMeshTextureUpscaler"/> class.</summary>
    /// <param name="engine">The Style preview's engine (GPU lock, run gate, caches).</param>
    /// <param name="data">The project's rules and texture looks.</param>
    public PreviewMeshTextureUpscaler(PreviewEngine engine, ICompareProjectData data)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(data);

        _engine = engine;
        _data = data;
    }

    /// <inheritdoc />
    public bool IsAvailable => _engine.IsUpscalingAvailable;

    /// <inheritdoc />
    public async Task<MeshTextureUpscale> UpscaleAsync(JobRecord job, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);

        var rules = await _data.LoadRulesAsync(cancellationToken).ConfigureAwait(false);
        var model = rules.Groups.FirstOrDefault(group => string.Equals(group.Name, job.Group, StringComparison.OrdinalIgnoreCase))?.Model ?? job.Model;
        var request = new CompareSampleViewModel(job).ToRequest(model);
        var tiles = progress is null ? null : new Progress<TileProgress>(tile => progress.Report(tile.Total == 0 ? 0 : (double)tile.Done / tile.Total));
        var result = await _engine.GetSampleAsync(request, tiles, cancellationToken).ConfigureAwait(false);
        if (result.Sample is not { } sample)
        {
            return new MeshTextureUpscale(null, result.UnavailableReason ?? "The upscale is not available now.");
        }

        var textureLook = await _data.GetTextureLookAsync(job.Path, cancellationToken).ConfigureAwait(false);
        var look = LookResolver.Resolve(rules, job.Group, textureLook);
        var image = await Task.Run(() => LookRenderer.Render(sample.Input, look), cancellationToken).ConfigureAwait(false);
        return new MeshTextureUpscale(image, null);
    }

    /// <inheritdoc />
    public Task ReleaseGpuAsync(CancellationToken cancellationToken) => _engine.ReleaseGpuSessionsAsync(cancellationToken);
}
