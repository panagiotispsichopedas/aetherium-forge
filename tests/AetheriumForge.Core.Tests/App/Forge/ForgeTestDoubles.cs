using AetheriumForge.App.Pages.Forge;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Tests.App.Run;

namespace AetheriumForge.Core.Tests.App.Forge;

/// <summary>A pre-flight probe with settable answers; by default every check passes.</summary>
internal sealed class FakePreflightProbe : IPreflightProbe
{
    public List<ModelInfo> Models { get; } = [RunTestData.Model("realesrgan-x4plus", "fp32")];

    public string? TexconvProblem { get; set; }

    public string? AdapterName { get; set; } = "NVIDIA GeForce GTX 1080";

    public HashSet<string> Calibrated { get; } = new(StringComparer.OrdinalIgnoreCase) { "realesrgan-x4plus" };

    public long? FreeBytes { get; set; } = 1L << 40;

    public string? LastFreeSpaceFolder { get; private set; }

    public IReadOnlyList<ModelInfo> DiscoverModels() => Models;

    public int TexconvLookups => Volatile.Read(ref _texconvLookups);

    private int _texconvLookups;

    public string? FindTexconv(out string? problem)
    {
        Interlocked.Increment(ref _texconvLookups);
        problem = TexconvProblem;
        return TexconvProblem is null ? @"C:\tools\texconv.exe" : null;
    }

    public Exception? Throw { get; set; }

    public List<GpuProfileConcern> Concerns { get; } = [];

    public Task<GpuCalibrationStatus> GetCalibrationAsync(IReadOnlyCollection<string> families, CancellationToken cancellationToken) =>
        Throw is { } failure
            ? Task.FromException<GpuCalibrationStatus>(failure)
            : Task.FromResult(new GpuCalibrationStatus(AdapterName, AdapterName is null ? [.. families] : [.. families.Where(f => !Calibrated.Contains(f))], [.. Concerns]));

    public long? GetAvailableFreeSpace(string folder)
    {
        LastFreeSpaceFolder = folder;
        return FreeBytes;
    }
}
