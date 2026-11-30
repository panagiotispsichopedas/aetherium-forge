using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Packaging;
using AetheriumForge.Core.Projects;
using AetheriumForge.Core.Rules;
using Microsoft.Data.Sqlite;

namespace AetheriumForge.Core.Tests.Packaging;

public sealed class PackageBuilderTests : IAsyncLifetime
{
    private const long Plenty = 1L << 40;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeArchiveWriter _archives = new();
    private readonly FakePluginWriter _plugins = new();
    private ProjectLayout _layout = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _layout = ProjectLayout.For(_root);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PlanAsync_DoneJobsWithOutputs_IncludesOnlyDoneTextures()
    {
        await SeedAsync(("textures\\b.dds", JobState.Done, 10), ("textures\\a.dds", JobState.Done, 20), ("textures\\q.dds", JobState.Queued, 30));

        var plan = await Builder().PlanAsync(_root, new PackageOptions(), Ct);

        Assert.Equal(
            (2, 30L, "textures\\a.dds|textures\\b.dds"),
            (plan.TextureCount, plan.TotalBytes, string.Join('|', plan.Plugins.SelectMany(p => p.Archives).SelectMany(a => a.Files).Select(f => f.ArchivePath))));
    }

    [Fact]
    public async Task PlanAsync_MissingAndEmptyOutputs_ExcludedWithWarnings()
    {
        await SeedAsync(("textures\\ok.dds", JobState.Done, 10), ("textures\\empty.dds", JobState.Done, 0), ("textures\\gone.dds", JobState.Done, -1));

        var plan = await Builder().PlanAsync(_root, new PackageOptions(), Ct);

        Assert.Equal(
            (1, true, true),
            (plan.TextureCount,
             plan.Warnings.Any(w => w.Contains("no output file", StringComparison.Ordinal) && w.Contains("textures\\gone.dds", StringComparison.Ordinal)),
             plan.Warnings.Any(w => w.Contains("empty output file", StringComparison.Ordinal) && w.Contains("textures\\empty.dds", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task PlanAsync_StagingFolderPath_ExcludedWithWarning()
    {
        await SeedAsync(("textures\\ok.dds", JobState.Done, 10), ("textures\\.aetherium-tmp\\x.dds", JobState.Done, 10));

        var plan = await Builder().PlanAsync(_root, new PackageOptions(), Ct);

        Assert.Equal((1, true), (plan.TextureCount, plan.Warnings.Any(w => w.Contains(".aetherium-tmp", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task PlanAsync_NoFinishedTextures_WarnsNothingToPackage()
    {
        await SeedAsync(("textures\\q.dds", JobState.Queued, 10));

        var plan = await Builder().PlanAsync(_root, new PackageOptions(), Ct);

        Assert.Equal((0, true), (plan.Plugins.Count, plan.Warnings.Any(w => w.Contains("no finished textures", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task PlanAsync_LowFreeSpace_WarnsLowDiskSpace()
    {
        await SeedAsync(("textures\\a.dds", JobState.Done, 10));

        var plan = await Builder(freeSpace: 1024).PlanAsync(_root, new PackageOptions(), Ct);

        Assert.Equal((1024L, true), (plan.FreeBytesAtOutput, plan.Warnings.Any(w => w.StartsWith("Low disk space", StringComparison.Ordinal))));
    }

    [Fact]
    public async Task PlanAsync_Options_ZipInProjectFolderAndArchivesSplitAtLimit()
    {
        await SeedAsync(("textures\\a.dds", JobState.Done, 60), ("textures\\b.dds", JobState.Done, 60), ("textures\\c.dds", JobState.Done, 60));

        var plan = await Builder().PlanAsync(_root, new PackageOptions("Gap Filler", "2.1", 100), Ct);

        Assert.Equal(
            (Path.Combine(_layout.Root, "Gap Filler 2.1.zip"), 2, 2, 1, true),
            (plan.OutputZipPath, plan.Plugins.Count, plan.Plugins[0].Archives.Count, plan.Plugins[1].Archives.Count, plan.Warnings.Count == 0));
    }

    [Fact]
    public async Task BuildAsync_Plan_ZipContainsExpectedEntries()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions(MaxArchiveBytes: 100));

        var result = await Builder().BuildAsync(_root, plan, new PackageOptions(MaxArchiveBytes: 100), null, Ct);

        Assert.Equal(
            [
                "AetheriumForge - README.txt",
                "AetheriumForge - Textures 01 - Textures.bsa",
                "AetheriumForge - Textures 01.bsa",
                "AetheriumForge - Textures 01.esp",
                "AetheriumForge - Textures 02.bsa",
                "AetheriumForge - Textures 02.esp",
                "fomod/info.xml",
            ],
            ReadEntryNames(result.ZipPath).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task BuildAsync_Plan_BsaEntriesAreStoredUncompressed()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions());

        var result = await Builder().BuildAsync(_root, plan, new PackageOptions(), null, Ct);

        using var zip = ZipFile.OpenRead(result.ZipPath);
        Assert.All(zip.Entries.Where(e => e.Name.EndsWith(".bsa", StringComparison.Ordinal)), e => Assert.Equal(e.Length, e.CompressedLength));
    }

    [Fact]
    public async Task BuildAsync_Plan_InfoXmlHasFomodFields()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions("Gap Filler", "2.1"));

        var result = await Builder().BuildAsync(_root, plan, new PackageOptions("Gap Filler", "2.1"), null, Ct);

        using var zip = ZipFile.OpenRead(result.ZipPath);
        using var stream = zip.GetEntry("fomod/info.xml")!.Open();
        var root = XDocument.Load(stream).Root!;
        Assert.Equal(
            ("fomod", "Gap Filler", PackageDocuments.Author, "2.1", PackageDocuments.Website, true),
            (root.Name.LocalName, (string?)root.Element("Name"), (string?)root.Element("Author"), (string?)root.Element("Version"), (string?)root.Element("Website"),
             ((string?)root.Element("Description"))?.Contains("fills gaps only", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task BuildAsync_Plan_ReadmeHasLoadOrderAndToolReminders()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions());

        var result = await Builder().BuildAsync(_root, plan, new PackageOptions(), null, Ct);

        using var zip = ZipFile.OpenRead(result.ZipPath);
        using var reader = new StreamReader(zip.GetEntry(PackageNames.ReadmeFileName)!.Open(), Encoding.UTF8);
        var readme = await reader.ReadToEndAsync(Ct);
        Assert.All(
            [PackageDocuments.LoadEarlyGuidance, PackageDocuments.RerunGuidance, PackageDocuments.VortexPluginGuidance, PackageDocuments.VortexNameGuidance, PackageDocuments.VortexSourceGuidance, "PGPatcher/ParallaxGen", "TexGen/DynDOLOD", "realesrgan-x4plus", "Textures:  3", "- Clutter:"],
            expected => Assert.Contains(expected, readme, StringComparison.Ordinal));
    }

    [Fact]
    public async Task BuildAsync_Plan_PluginHeaderDescribesTexturesAndGaps()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions());

        await Builder().BuildAsync(_root, plan, new PackageOptions(), null, Ct);

        var header = _plugins.Headers.Single();
        Assert.Equal(
            (PackageDocuments.Author, true, true, true),
            (header.Author, header.Description.Contains("Fills gaps only", StringComparison.Ordinal), header.Description.Contains("3 of 3", StringComparison.Ordinal),
             header.Description.Contains("realesrgan-x4plus", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task BuildAsync_Success_RemovesStagingAndReportsDone()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions());
        var reports = new List<PackageProgress>();

        await Builder().BuildAsync(_root, plan, new PackageOptions(), new ListProgress(reports), Ct);

        Assert.Equal((false, PackageStep.Done, 1.0), (Directory.Exists(Staging), reports[^1].Step, reports[^1].Fraction));
    }

    [Fact]
    public async Task BuildAsync_CancelledDuringArchives_LeavesNoZipAndNoStaging()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions(MaxArchiveBytes: 100));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _archives.BeforeWrite = call =>
        {
            if (call == 2)
            {
                cts.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Builder().BuildAsync(_root, plan, new PackageOptions(MaxArchiveBytes: 100), null, cts.Token));

        Assert.Equal((false, false, false), (File.Exists(plan.OutputZipPath), File.Exists(plan.OutputZipPath + PackageNames.PartialZipSuffix), Directory.Exists(Staging)));
    }

    [Fact]
    public async Task BuildAsync_CancelledDuringZip_LeavesNoZipAndNoStaging()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions());
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new CallbackProgress(p =>
        {
            if (p.Step == PackageStep.Zip)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Builder().BuildAsync(_root, plan, new PackageOptions(), progress, cts.Token));

        Assert.Equal((false, false, false), (File.Exists(plan.OutputZipPath), File.Exists(plan.OutputZipPath + PackageNames.PartialZipSuffix), Directory.Exists(Staging)));
    }

    [Fact]
    public async Task BuildAsync_Success_ArchiveResultsNameZipEntries()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions());

        var result = await Builder().BuildAsync(_root, plan, new PackageOptions(), null, Ct);

        Assert.Equal(["AetheriumForge - Textures 01.bsa"], result.Archives.Select(a => a.Path));
    }

    [Fact]
    public async Task BuildAsync_PlanFileOutsideOutput_ThrowsBeforeWriting()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions());
        var outside = Path.Combine(_root, ProjectLayout.DatabaseFileName);
        var archive = plan.Plugins[0].Archives[0];
        var tampered = plan with
        {
            Plugins = [plan.Plugins[0] with { Archives = [archive with { Files = [.. archive.Files.Skip(1), new ArchiveFile(archive.Files[0].ArchivePath, outside, 1)] }] }],
        };

        await Assert.ThrowsAsync<ArgumentException>(() => Builder().BuildAsync(_root, tampered, new PackageOptions(), null, Ct));

        Assert.Equal((0, false), (_plugins.Headers.Count, Directory.Exists(Staging)));
    }

    [Fact]
    public async Task PlanAsync_ControlCharacterInName_Throws()
    {
        await SeedAsync(("textures\\a.dds", JobState.Done, 10));

        await Assert.ThrowsAsync<ArgumentException>(() => Builder().PlanAsync(_root, new PackageOptions("Bad\u0007Name"), Ct));
    }

    [Fact]
    public async Task BuildAsync_ArchiveNotValidated_FailsWithoutZip()
    {
        var plan = await SeedAndPlanAsync(new PackageOptions());
        _archives.Validated = false;

        await Assert.ThrowsAsync<InvalidDataException>(() => Builder().BuildAsync(_root, plan, new PackageOptions(), null, Ct));

        Assert.Equal((false, false), (File.Exists(plan.OutputZipPath), Directory.Exists(Staging)));
    }

    [Fact]
    public async Task BuildAsync_RealWriters_ZipHoldsReadableArchiveAndEslPlugin()
    {
        // End to end with the production writers (deferred in the builder PR until the archives PR merged).
        await SeedAsync(("textures\\clutter\\a.dds", JobState.Done, 300), ("textures\\clutter\\b.dds", JobState.Done, 500), ("textures\\armor\\c.dds", JobState.Done, 700));
        var builder = new PackageBuilder(new AetheriumForge.Core.Archives.BsaWriter(), new EslPluginWriter(), TimeProvider.System, _ => Plenty);
        var plan = await builder.PlanAsync(_root, new PackageOptions(), Ct);

        var result = await builder.BuildAsync(_root, plan, new PackageOptions(), null, Ct);

        var extracted = Path.Combine(_root, "extracted");
        await ZipFile.ExtractToDirectoryAsync(result.ZipPath, extracted, Ct);
        using var archive = AetheriumForge.Core.Archives.BsaReader.Open(Path.Combine(extracted, PackageNames.PrimaryArchive(1)));
        var sizes = archive.Entries.ToDictionary(e => e.Path, e => archive.ReadFile(e).Length, StringComparer.OrdinalIgnoreCase);
        var plugin = await File.ReadAllBytesAsync(Path.Combine(extracted, PackageNames.Plugin(1)), Ct);
        var flags = BitConverter.ToUInt32(plugin, 8);
        Assert.Equal(
            (3, 300, 500, 700, "TES4", 0x200u),
            (sizes.Count, sizes[@"textures\clutter\a.dds"], sizes[@"textures\clutter\b.dds"], sizes[@"textures\armor\c.dds"], Encoding.ASCII.GetString(plugin, 0, 4), flags & 0x200u));
    }

    private string Staging => Path.Combine(_layout.Root, PackageNames.StagingFolderName);

    private PackageBuilder Builder(long freeSpace = Plenty) => new(_archives, _plugins, TimeProvider.System, _ => freeSpace);

    private async Task<PackagePlan> SeedAndPlanAsync(PackageOptions options)
    {
        await SeedAsync(("textures\\clutter\\a.dds", JobState.Done, 60), ("textures\\clutter\\b.dds", JobState.Done, 60), ("textures\\clutter\\c.dds", JobState.Done, 60));
        return await Builder().PlanAsync(_root, options, Ct);
    }

    /// <summary>Creates the job store and output files; a length of -1 leaves the output file missing.</summary>
    private async Task SeedAsync(params (string Path, JobState State, int Length)[] jobs)
    {
        var store = await JobStore.OpenAsync(_layout.DatabasePath, Ct);
        await using (store)
        {
            await store.UpsertJobsAsync(
                jobs.Select(j => new JobRecord(0, j.Path, "Skyrim - Textures0.bsa", 256, 256, "BC1_UNORM", "Diffuse", "Clutter", 1024, "realesrgan-x4plus", j.State, 0, null, null, null)),
                Ct);
            await store.SetProjectValueAsync(ProjectKeys.RulesJson, ForgeRules.Default.ToJson(), Ct);
        }

        foreach (var (path, _, length) in jobs.Where(j => j.Length >= 0))
        {
            var file = Path.Combine(_layout.OutputRoot, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);

            // Zeros compress very well, so a stored entry is easy to tell from a deflated one.
            await File.WriteAllBytesAsync(file, new byte[length], Ct);
        }
    }

    private static List<string> ReadEntryNames(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        return [.. zip.Entries.Select(e => e.FullName)];
    }

    private sealed class FakeArchiveWriter : IBsaArchiveWriter
    {
        private int _calls;

        public Action<int>? BeforeWrite { get; set; }

        public bool Validated { get; set; } = true;

        public async Task<ArchiveWriteResult> WriteAsync(string archivePath, IReadOnlyList<ArchiveFile> files, IProgress<ArchiveWriteProgress>? progress, CancellationToken cancellationToken)
        {
            BeforeWrite?.Invoke(Interlocked.Increment(ref _calls));
            cancellationToken.ThrowIfCancellationRequested();

            // Concatenated sources stand in for a real archive: large enough that deflating it would shrink it.
            await using var output = File.Create(archivePath);
            long read = 0;
            for (var i = 0; i < files.Count; i++)
            {
                var bytes = await File.ReadAllBytesAsync(files[i].SourcePath, cancellationToken);
                await output.WriteAsync(bytes, cancellationToken);
                read += bytes.Length;
                progress?.Report(new ArchiveWriteProgress(i + 1, files.Count, read));
            }

            return new ArchiveWriteResult(archivePath, files.Count, output.Length, Validated);
        }
    }

    private sealed class FakePluginWriter : IPluginWriter
    {
        public List<PluginHeader> Headers { get; } = [];

        public async Task WriteAsync(string pluginPath, PluginHeader header, CancellationToken cancellationToken)
        {
            Headers.Add(header);
            await File.WriteAllTextAsync(pluginPath, $"TES4 {header.Description}", cancellationToken);
        }
    }

    private sealed class ListProgress(List<PackageProgress> reports) : IProgress<PackageProgress>
    {
        public void Report(PackageProgress value) => reports.Add(value);
    }

    private sealed class CallbackProgress(Action<PackageProgress> callback) : IProgress<PackageProgress>
    {
        public void Report(PackageProgress value) => callback(value);
    }
}
