using System.ComponentModel;
using AetheriumForge.App.Pages.Package;
using AetheriumForge.Core.Packaging;

namespace AetheriumForge.Core.Tests.App.Package;

internal sealed class FakePackageBuilder(string projectRoot) : IPackageBuilder
{
    public int PlanCalls { get; private set; }

    public PackageOptions? LastOptions { get; private set; }

    public Exception? PlanException { get; set; }

    public int TextureCount { get; set; } = 3;

    public IReadOnlyList<string> Warnings { get; set; } = [];

    public long FreeBytes { get; set; } = 50L << 30;

    public TaskCompletionSource<PackageResult> Build { get; private set; } = NewBuild();

    public TaskCompletionSource BuildStarted { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IProgress<PackageProgress>? Progress { get; private set; }

    public PackagePlan? BuiltPlan { get; private set; }

    public string ZipPathFor(PackageOptions options) => Path.Combine(projectRoot, $"{options.ModName} {options.Version}.zip");

    public Task<PackagePlan> PlanAsync(string projectRoot, PackageOptions options, CancellationToken cancellationToken)
    {
        PlanCalls++;
        LastOptions = options;
        if (PlanException is { } error)
        {
            return Task.FromException<PackagePlan>(error);
        }

        var files = Enumerable.Range(0, TextureCount).Select(i => new ArchiveFile($@"textures\a\{i}.dds", $@"C:\out\{i}.dds", 1024)).ToList();
        IReadOnlyList<PlannedPlugin> plugins = TextureCount == 0
            ? []
            : [new PlannedPlugin("AetheriumForge - Textures 01.esp",
                [new PlannedArchive("AetheriumForge - Textures 01.bsa", files[..1], 1024), new PlannedArchive("AetheriumForge - Textures 01 - Textures.bsa", files[1..], 1024L * (TextureCount - 1))])];
        return Task.FromResult(new PackagePlan(plugins, TextureCount, 1024L * TextureCount, ZipPathFor(options), FreeBytes, Warnings));
    }

    public Task<PackageResult> BuildAsync(string projectRoot, PackagePlan plan, PackageOptions options, IProgress<PackageProgress>? progress, CancellationToken cancellationToken)
    {
        Progress = progress;
        BuiltPlan = plan;
        var build = Build;
        cancellationToken.Register(() => build.TrySetCanceled(cancellationToken));
        BuildStarted.TrySetResult();
        return build.Task;
    }

    public void Reset()
    {
        Build = NewBuild();
        BuildStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static TaskCompletionSource<PackageResult> NewBuild() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class FakePackagePageServices : IPackagePageServices
{
    public List<string> OpenedFolders { get; } = [];

    public List<string> ShownFiles { get; } = [];

    public bool CloseAnswer { get; set; }

    public int CloseQuestions { get; private set; }

    public void OpenFolder(string folder) => OpenedFolders.Add(folder);

    public void ShowInFolder(string file) => ShownFiles.Add(file);

    public Task<bool> ConfirmCloseDuringBuildAsync()
    {
        CloseQuestions++;
        return Task.FromResult(CloseAnswer);
    }
}

internal sealed class FakePackageBuildState : IPackageBuildState
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsBuilding { get; private set; }

    public bool IsBuilt { get; private set; }

    public void SetBuilding(bool value)
    {
        IsBuilding = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBuilding)));
    }

    public void SetBuilt(bool value)
    {
        IsBuilt = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBuilt)));
    }

    public Task<bool> ConfirmCloseAsync() => Task.FromResult(true);
}
