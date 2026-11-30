using System.Buffers.Binary;
using System.Text;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Pipeline;
using AetheriumForge.Core.Projects;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Jobs;

public sealed class PrototypeImporterTests : IAsyncLifetime
{
    private const string Bucket = @"textures\clutter\bucket01.dds";
    private const string Barrel = @"textures\clutter\barrel01.dds";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
    private ProjectLayout _project = null!;
    private string _prototype = string.Empty;
    private JobStore _store = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _project = ProjectLayout.For(Path.Combine(_root, "project"));
        _prototype = Path.Combine(_root, "TextureGapUpscale");
        Directory.CreateDirectory(_project.Root);
        Directory.CreateDirectory(Path.Combine(_prototype, "mod", "textures"));
        _store = await JobStore.OpenAsync(_project.DatabasePath, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _store.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>A minimal DDS: the header plus a few payload bytes.</summary>
    internal static byte[] Dds(int width, int height, string format = "BC7", byte fill = 7)
    {
        // One mip level, full BC7 payload (16 bytes per 4×4 block) so the length check passes.
        var bytes = new byte[DdsHeader.MinimumLength + (((width + 3) / 4) * ((height + 3) / 4) * 16)];
        Encoding.ASCII.GetBytes("DDS ").CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 124);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), height);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 1);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(76), 32);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(80), 0x4);
        Encoding.ASCII.GetBytes(format == "BC7" ? "DX10" : format).CopyTo(bytes, 84);
        if (format == "BC7")
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(128), 98);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(132), 3);
        }

        bytes.AsSpan(DdsHeader.MinimumLength).Fill(fill);
        return bytes;
    }

    private static JobRecord Job(string path, int srcW = 1024, int srcH = 512, int target = 4096, JobState state = JobState.Queued) =>
        new(0, path, "Skyrim - Textures0.bsa", srcW, srcH, "BC1_UNORM", "diffuse", "clutter", target, "4x-model", state, 0, null, null, null);

    private string WritePrototype(string relative, byte[] content)
    {
        var path = Path.Combine(_prototype, "mod", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private string OutputOf(string path) => Path.Combine(_project.OutputRoot, path);

    private async Task<JobRecord> JobAsync(string path)
    {
        await foreach (var job in _store.GetJobsAsync(ct: Ct))
        {
            if (job.Path == path)
            {
                return job;
            }
        }

        throw new KeyNotFoundException(path);
    }

    private Task<PrototypeImportReport> ImportAsync(
        bool force = false,
        bool dryRun = false,
        Func<string, string, bool>? tryHardLink = null,
        int batchSize = PrototypeImporter.DefaultBatchSize,
        IProgress<PrototypeImportProgress>? progress = null,
        CancellationTokenSource? cancellation = null) =>
        new PrototypeImporter(tryHardLink ?? Core.Common.HardLink.TryCreate, null, null, batchSize)
            .ImportAsync(_store, _project, new PrototypeImportRequest(_prototype, force, dryRun), progress, cancellation?.Token ?? Ct);

    [Fact]
    public async Task ImportAsync_MatchingBc7SameVolume_MarksDoneAndHardLinksOutput()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job(Bucket)], Ct);
        var source = WritePrototype(Bucket, Dds(4096, 2048));

        // Act
        var report = await ImportAsync();
        File.WriteAllBytes(source, Dds(4096, 2048, fill: 9)); // rewrites the shared data in place: visible through a hard link

        // Assert
        Assert.Equal(
            (JobState.Done, PrototypePlacement.HardLink, (byte)9),
            ((await JobAsync(Bucket)).State, report.Imported.Single().Placement, File.ReadAllBytes(OutputOf(Bucket))[^1]));
    }

    [Fact]
    public async Task ImportAsync_HardLinkRefused_CopiesIndependentFile()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job(Bucket)], Ct);
        var source = WritePrototype(Bucket, Dds(4096, 2048));

        // Act
        var report = await ImportAsync(tryHardLink: (_, _) => false);
        File.WriteAllBytes(source, Dds(4096, 2048, fill: 9));

        // Assert
        Assert.Equal(
            (JobState.Done, PrototypePlacement.Copy, (byte)7),
            ((await JobAsync(Bucket)).State, report.Imported.Single().Placement, File.ReadAllBytes(OutputOf(Bucket))[^1]));
    }

    [Fact]
    public async Task ImportAsync_MixedCasePrototypePath_MatchesCanonicalJob()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job(Bucket)], Ct);
        WritePrototype(@"Textures\Clutter\Bucket01.DDS", Dds(4096, 2048));

        // Act
        var report = await ImportAsync();

        // Assert
        Assert.Equal([Bucket], report.Imported.Select(t => t.Path));
    }

    [Fact]
    public async Task ImportAsync_IncompatibleAndUnknownFiles_ReportedNotImported()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job(Bucket), Job(Barrel), Job(@"textures\a\broken.dds")], Ct);
        WritePrototype(Bucket, Dds(4096, 2048, "DXT5"));
        WritePrototype(Barrel, Dds(2048, 1024));
        WritePrototype(@"textures\a\broken.dds", [1, 2, 3]);
        WritePrototype(@"textures\a\unknown.dds", Dds(4096, 2048));

        // Act
        var report = await ImportAsync();

        // Assert
        Assert.Equal(
            (0, "UnknownPath,WrongFormat,WrongSize,Unreadable", false),
            (report.Imported.Count, string.Join(',', report.SkippedByReason.Keys), File.Exists(OutputOf(Bucket))));
    }

    [Theory]
    [InlineData(4096, 2048, "BC7", null)]
    [InlineData(4096, 2049, "BC7", null)]
    [InlineData(4096, 4096, "BC7", PrototypeSkipReason.WrongSize)]
    [InlineData(2048, 1024, "BC7", PrototypeSkipReason.WrongSize)]
    [InlineData(4096, 2048, "DXT1", PrototypeSkipReason.WrongFormat)]
    public void CheckCompatibility_Header_ReturnsExpectedReason(int width, int height, string format, PrototypeSkipReason? expected)
    {
        Assert.True(DdsHeader.TryParse(Dds(width, height, format), out var header));

        Assert.Equal(expected, PrototypeImporter.CheckCompatibility(header, Job(Bucket))?.Reason);
    }

    [Fact]
    public void ParseFailedList_BlankDuplicateAndMixedLines_ReturnsDistinctCanonicalPaths()
    {
        var paths = PrototypeImporter.ParseFailedList(["Textures/Clutter/Bucket01.dds", "", "  ", @"textures\clutter\bucket01.dds", @"textures\b.dds "]);

        Assert.Equal([Bucket, @"textures\b.dds"], paths);
    }

    [Fact]
    public async Task ImportAsync_FailedList_MarksQueuedJobFailedWithImportError()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job(Bucket)], Ct);
        File.WriteAllText(Path.Combine(_prototype, "failed.txt"), Bucket + "\n\n");

        // Act
        var report = await ImportAsync();
        var job = await JobAsync(Bucket);

        // Assert
        Assert.Equal((JobState.Failed, PrototypeImporter.FailedError, 1, 1), (job.State, job.Error, job.Attempts, report.MarkedFailed.Count));
    }

    [Fact]
    public async Task ImportAsync_DoneJobWithoutForce_KeepsStateAndOutput()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job(Bucket)], Ct);
        await _store.MarkDoneAsync((await JobAsync(Bucket)).Id, 12.5, Ct);
        Directory.CreateDirectory(Path.GetDirectoryName(OutputOf(Bucket))!);
        File.WriteAllBytes(OutputOf(Bucket), [42]);
        WritePrototype(Bucket, Dds(4096, 2048));
        File.WriteAllText(Path.Combine(_prototype, "failed.txt"), Bucket);

        // Act
        var report = await ImportAsync();
        var job = await JobAsync(Bucket);

        // Assert
        Assert.Equal(
            (JobState.Done, (double?)12.5, "42", PrototypeSkipReason.AlreadyDone),
            (job.State, job.Seconds, string.Join(',', File.ReadAllBytes(OutputOf(Bucket))), report.Skipped.Single().Reason));
    }

    [Fact]
    public async Task ImportAsync_DoneJobWithForce_ReplacesOutput()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job(Bucket)], Ct);
        await _store.MarkDoneAsync((await JobAsync(Bucket)).Id, 12.5, Ct);
        Directory.CreateDirectory(Path.GetDirectoryName(OutputOf(Bucket))!);
        File.WriteAllBytes(OutputOf(Bucket), [42]);
        WritePrototype(Bucket, Dds(4096, 2048));

        // Act
        await ImportAsync(force: true);

        // Assert
        Assert.Equal(Dds(4096, 2048), File.ReadAllBytes(OutputOf(Bucket)));
    }

    [Fact]
    public async Task ImportAsync_DryRun_WritesNothing()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job(Bucket), Job(Barrel)], Ct);
        WritePrototype(Bucket, Dds(4096, 2048));
        File.WriteAllText(Path.Combine(_prototype, "failed.txt"), Barrel);

        // Act
        var report = await ImportAsync(dryRun: true);

        // Assert
        Assert.Equal(
            (1, 1, JobState.Queued, JobState.Queued, false, false, (string?)null),
            (report.Imported.Count, report.MarkedFailed.Count, (await JobAsync(Bucket)).State, (await JobAsync(Barrel)).State,
                Directory.Exists(_project.OutputRoot), Directory.Exists(_project.LogsFolder), report.ReportPath));
    }

    [Fact]
    public async Task ImportAsync_CancelledMidBatch_KeepsSavedBatchOnlyAndCleansStaging()
    {
        // Arrange: five textures in batches of two; cancel once the third is staged (in the second batch).
        var paths = Enumerable.Range(1, 5).Select(i => $@"textures\clutter\item{i}.dds").ToList();
        await _store.UpsertJobsAsync(paths.Select(p => Job(p)), Ct);
        foreach (var path in paths)
        {
            WritePrototype(path, Dds(4096, 2048));
        }

        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(p =>
        {
            if (p.Stage == PrototypeImportStage.Importing && p.Completed == 3)
            {
                cancellation.Cancel();
            }
        });

        // Act
        var report = await ImportAsync(batchSize: 2, progress: progress, cancellation: cancellation);
        var states = new List<JobState>();
        foreach (var path in paths)
        {
            states.Add((await JobAsync(path)).State);
        }

        // Assert
        Assert.Equal(
            (true, "Done,Done,Queued,Queued,Queued", "True,True,False,False,False", false, true),
            (report.Cancelled, string.Join(',', states), string.Join(',', paths.Select(p => File.Exists(OutputOf(p)))),
                Directory.EnumerateFileSystemEntries(Path.Combine(_project.OutputRoot, TextureProcessor.StagingFolderName)).Any(),
                File.Exists(report.ReportPath)));
    }

    [Fact]
    public async Task ImportAsync_TruncatedBc7_ReportedUnreadable()
    {
        // Arrange: a valid header whose payload is cut short (the prototype is still writing it).
        await _store.UpsertJobsAsync([Job(Bucket)], Ct);
        WritePrototype(Bucket, Dds(4096, 2048)[..(DdsHeader.MinimumLength + 64)]);

        // Act
        var report = await ImportAsync();

        // Assert
        Assert.Equal((0, PrototypeSkipReason.Unreadable), (report.Imported.Count, report.Skipped.Single().Reason));
    }

    [Fact]
    public async Task ImportAsync_CommitFails_RestoresPreviousOutput()
    {
        // Arrange: a forced import over a finished texture whose staged file vanishes before the move (as when a forge run wipes staging).
        await _store.UpsertJobsAsync([Job(Bucket)], Ct);
        await _store.MarkDoneAsync((await JobAsync(Bucket)).Id, 12.5, Ct);
        Directory.CreateDirectory(Path.GetDirectoryName(OutputOf(Bucket))!);
        File.WriteAllBytes(OutputOf(Bucket), [42]);
        WritePrototype(Bucket, Dds(4096, 2048));
        bool LinkThenLose(string link, string existing)
        {
            File.Copy(existing, link);
            File.Delete(link);
            return true;
        }

        // Act
        var error = await Record.ExceptionAsync(() => ImportAsync(force: true, tryHardLink: LinkThenLose));
        var job = await JobAsync(Bucket);

        // Assert
        Assert.Equal(
            (true, JobState.Done, (double?)12.5, "42"),
            (error is FileNotFoundException, job.State, job.Seconds, string.Join(',', File.ReadAllBytes(OutputOf(Bucket)))));
    }

    [Fact]
    public void Locate_ModFolderPicked_FindsParentFailedList()
    {
        File.WriteAllText(Path.Combine(_prototype, "failed.txt"), string.Empty);

        var (modFolder, failedList) = PrototypeImporter.Locate(Path.Combine(_prototype, "mod"));

        Assert.Equal((Path.Combine(_prototype, "mod"), Path.Combine(_prototype, "failed.txt")), (modFolder, failedList));
    }

    [Fact]
    public void Locate_FolderWithoutTextures_Throws()
    {
        Assert.Throws<DirectoryNotFoundException>(() => PrototypeImporter.Locate(_project.Root));
    }

    /// <summary>Reports synchronously (Progress&lt;T&gt; posts to the thread pool).</summary>
    private sealed class InlineProgress(Action<PrototypeImportProgress> report) : IProgress<PrototypeImportProgress>
    {
        public void Report(PrototypeImportProgress value) => report(value);
    }
}
