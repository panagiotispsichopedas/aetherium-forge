using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using AetheriumForge.App.Pages.Style;
using AetheriumForge.App.Services;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Meshes;
using CommunityToolkit.Mvvm.Input;

namespace AetheriumForge.Core.Tests.App.Style;

/// <summary>Counts <see cref="IMeshIndexBuilder.StartBuild"/> calls.</summary>
internal sealed class CountingMeshIndexBuilder : IMeshIndexBuilder
{
    public int Starts { get; private set; }

    public void StartBuild() => Starts++;
}

/// <summary>An in-memory <see cref="IProjectMeshes"/>: usages, meshes and finished outputs set by the test; no GL, no files.</summary>
internal sealed class FakeProjectMeshes : IProjectMeshes
{
    private MeshIndexState _state = MeshIndexState.Ready;

    public event PropertyChangedEventHandler? PropertyChanged;

    public MeshIndexState State
    {
        get => _state;
        set
        {
            _state = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        }
    }

    public long MeshCount => Meshes.Count;

    public bool IsBuilding => State == MeshIndexState.Building;

    public string? BuildText => null;

    public bool HasBuildText => false;

    public double BuildProgress => 0;

    public IRelayCommand CancelBuildCommand { get; } = new RelayCommand(() => { });

    public int BuildStarts { get; private set; }

    /// <summary>Gets the usages by canonical texture path, in index order.</summary>
    public Dictionary<string, List<MeshUsage>> Usages { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the meshes by path; a path in <see cref="Unreadable"/> throws instead.</summary>
    public Dictionary<string, PreviewMesh> Meshes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the unreadable meshes and their reasons.</summary>
    public Dictionary<string, string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the textures with a finished output file.</summary>
    public HashSet<string> Finished { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the project's jobs.</summary>
    public List<JobRecord> Jobs { get; } = [];

    /// <summary>Gets the meshes loaded, in order.</summary>
    public List<string> Loaded { get; } = [];

    public void StartBuild()
    {
        BuildStarts++;
        State = MeshIndexState.Building;
    }

    public void CancelBuild()
    {
    }

    public Task<MeshIndexState> RefreshStateAsync(CancellationToken cancellationToken) => Task.FromResult(State);

    public Task<IReadOnlyList<MeshUsage>> FindMeshesAsync(string texturePath, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MeshUsage>>(Usages.TryGetValue(MeshPaths.CanonicalTexture(texturePath), out var usages) ? usages : []);

    public Task<IReadOnlyList<MeshEntry>> SearchMeshesAsync(string text, int limit, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MeshEntry>>([.. Meshes.Keys.Where(p => p.Contains(text, StringComparison.OrdinalIgnoreCase)).Select(p => new MeshEntry(p, "Skyrim - Meshes0.bsa", true, false))]);

    public Task<PreviewMesh> LoadMeshAsync(string meshPath, CancellationToken cancellationToken)
    {
        Loaded.Add(meshPath);
        return Unreadable.TryGetValue(meshPath, out var reason)
            ? Task.FromException<PreviewMesh>(new InvalidDataException(reason))
            : Task.FromResult(Meshes[meshPath]);
    }

    public Task<IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>>> LoadTexturesAsync(
        PreviewMesh mesh,
        IReadOnlyDictionary<string, RgbaImage> previews,
        CancellationToken cancellationToken)
    {
        var origin = new TextureOrigin("Skyrim - Textures0.bsa", IsVanilla: true);
        var result = mesh.Parts.Select(part =>
        {
            var slots = new Dictionary<TextureSlot, LoadedPreviewTexture>();
            foreach (var (slot, path) in part.Material.Textures)
            {
                var plan = PreviewTextureResolution.Plan(slot, path, _ => origin, @"C:\out", file => Finished.Contains(Path.GetRelativePath(@"C:\out", file)), previews.ContainsKey);
                var before = new RgbaImage(2, 2);
                var after = plan.After switch
                {
                    AfterTextureSource.Upscaled => new RgbaImage(4, 4),
                    AfterTextureSource.Preview => previews[plan.TexturePath],
                    _ => before,
                };
                slots[slot] = new LoadedPreviewTexture(plan, before, after, null);
            }

            return (IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>)slots;
        }).ToList();
        return Task.FromResult<IReadOnlyList<IReadOnlyDictionary<TextureSlot, LoadedPreviewTexture>>>(result);
    }

    public Task<IReadOnlyList<JobRecord>> FindJobsAsync(IReadOnlyCollection<string> texturePaths, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<JobRecord>>([.. Jobs.Where(job => texturePaths.Contains(job.Path, StringComparer.OrdinalIgnoreCase))]);

    /// <summary>Makes a one-triangle mesh whose part uses the given diffuse and normal maps.</summary>
    public static PreviewMesh Mesh(string meshPath, string diffuse, string? normal = null)
    {
        var textures = new Dictionary<TextureSlot, string> { [TextureSlot.Diffuse] = diffuse };
        if (normal is not null)
        {
            textures[TextureSlot.Normal] = normal;
        }

        var material = new MeshMaterial(textures, Vector3.One, 1, 30, Vector3.Zero, 0, 1, null, false, false, false);
        var part = new MeshPart("part", [Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ], [], [], [Vector2.Zero, Vector2.UnitX, Vector2.UnitY], [], [0, 1, 2], material);
        return new PreviewMesh(meshPath, [part], Vector3.Zero, Vector3.One, []);
    }

    public static JobRecord Job(string path, string group = "Clutter", JobState state = JobState.Queued) =>
        new(1, path, "Skyrim - Textures0.bsa", 512, 512, "BC1_UNORM", "Diffuse", group, 1024, "fake", state, 0, null, null, null);
}

/// <summary>A fake upscaler: returns a small image per job, or waits on <see cref="Gate"/> and honours cancellation.</summary>
internal sealed class FakeMeshTextureUpscaler : IMeshTextureUpscaler
{
    public bool IsAvailable { get; set; } = true;

    public List<string> Upscaled { get; } = [];

    public int Releases { get; private set; }

    /// <summary>Gets or sets a gate the first upscale waits on (to test Cancel).</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>Gets or sets the reason every upscale is unavailable (GPU busy), or <see langword="null"/>.</summary>
    public string? Busy { get; set; }

    public async Task<MeshTextureUpscale> UpscaleAsync(JobRecord job, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        if (Busy is { } busy)
        {
            return new MeshTextureUpscale(null, busy);
        }

        Upscaled.Add(job.Path);
        progress?.Report(1);
        return new MeshTextureUpscale(new RgbaImage(8, 8), null);
    }

    public Task ReleaseGpuAsync(CancellationToken cancellationToken)
    {
        Releases++;
        return Task.CompletedTask;
    }
}

/// <summary>Runs async continuations inline-ish: the view model awaits without a UI context in tests.</summary>
internal static class MeshPreviewTestExtensions
{
    public static async Task SettleAsync(this MeshPreviewViewModel viewModel, [CallerMemberName] string? caller = null)
    {
        _ = caller;
        for (var i = 0; i < 5; i++)
        {
            await viewModel.LastLoad;
            await Task.Yield();
        }
    }
}
