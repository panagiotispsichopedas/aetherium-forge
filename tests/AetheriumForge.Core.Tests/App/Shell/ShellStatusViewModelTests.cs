using AetheriumForge.App.Shell;
using AetheriumForge.Core.Gpu;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Tests.App.Queue;

namespace AetheriumForge.Core.Tests.App.Shell;

public sealed class ShellStatusViewModelTests : IAsyncDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("af-shell-").FullName;
    private readonly FakeProjectSession _session = new();
    private readonly FakeForgeRunner _runner = new();
    private JobStore? _store;

    public async ValueTask DisposeAsync()
    {
        if (_store is not null)
        {
            await _store.DisposeAsync();
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task ProjectOpened_ShowsFolderName()
    {
        using var status = Create();

        await OpenProjectAsync();

        Assert.Equal(("MyProject", true), (status.ProjectName, status.HasProject));
    }

    [Fact]
    public async Task ProjectClosed_ResetsCard()
    {
        using var status = Create();
        await OpenProjectAsync();

        _session.Close();

        Assert.Equal(("No project", 0), (status.ProjectName, status.Queued));
    }

    [Fact]
    public void ApplyProgress_ComputesPercentOfFinished()
    {
        using var status = Create();

        status.ApplyProgress(Progress(PipelineState.Running, done: 3, failed: 1, remaining: 4));

        Assert.Equal(50, status.RunPercent);
    }

    [Fact]
    public void ApplyProgress_Running_ShowsPercentAndEta()
    {
        using var status = Create();

        status.ApplyProgress(Progress(PipelineState.Running, done: 1, failed: 0, remaining: 3, eta: TimeSpan.FromSeconds(95)));

        Assert.Equal("Forging 25% · ETA ~1 min 35 s", status.RunText);
    }

    [Fact]
    public void RunEnded_BackToIdle()
    {
        using var status = Create();
        status.ApplyProgress(Progress(PipelineState.Running, 1, 0, 1));

        _runner.SetState(PipelineState.Idle);

        Assert.Equal(("Idle", (double?)null), (status.RunText, status.RunPercent));
    }

    [Fact]
    public void RunStarted_IsForging()
    {
        using var status = Create();

        _runner.SetState(PipelineState.Running);

        Assert.True(status.IsForging);
    }

    [Fact]
    public void ApplyGpuMemory_FormatsUsageOfBudget()
    {
        using var status = Create();

        status.ApplyGpuMemory(new VideoMemoryInfo(Budget: 8UL << 30, CurrentUsage: 3UL << 29, 0, 0));

        Assert.Equal(string.Create(System.Globalization.CultureInfo.CurrentCulture, $"GPU {1.5:F1} / {8.0:F1} GiB"), status.GpuMemoryText);
    }

    [Fact]
    public void ApplyGpuMemory_NoReading_ShowsDash()
    {
        using var status = Create();

        status.ApplyGpuMemory(null);

        Assert.Equal("GPU: —", status.GpuMemoryText);
    }

    private static PipelineProgress Progress(PipelineState state, int done, int failed, int remaining, TimeSpan? eta = null) =>
        new(state, done, failed, remaining, done + failed + remaining, [], 0, eta, TimeSpan.Zero, null);

    private ShellStatusViewModel Create() => new(_session, _runner, null, action => action());

    private async Task OpenProjectAsync()
    {
        var root = Path.Combine(_folder, "MyProject");
        Directory.CreateDirectory(root);
        _store = await JobStore.OpenAsync(Path.Combine(root, "forge.db"), TestContext.Current.CancellationToken);
        _session.Open(root, _store);
    }
}
