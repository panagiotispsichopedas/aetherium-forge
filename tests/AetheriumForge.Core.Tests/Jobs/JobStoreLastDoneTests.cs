using AetheriumForge.Core.Jobs;

namespace AetheriumForge.Core.Tests.Jobs;

public sealed class JobStoreLastDoneTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Base = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
    private JobStore _store = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _store = await JobStore.OpenAsync(Path.Combine(_folder, "forge.db"), Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _store.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task GetLastDoneAtAsync_NoDoneJobs_ReturnsNull()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job("a", JobState.Failed, Base.AddHours(1)), Job("b", JobState.Queued, null)], Ct);

        // Act
        var last = await _store.GetLastDoneAtAsync(Ct);

        // Assert
        Assert.Null(last);
    }

    [Fact]
    public async Task GetLastDoneAtAsync_DoneJobs_ReturnsLatestDoneIgnoringOtherStates()
    {
        // Arrange
        await _store.UpsertJobsAsync(
            [
                Job("a", JobState.Done, Base),
                Job("b", JobState.Done, Base.AddMinutes(5).AddTicks(3)),
                Job("c", JobState.Done, null),
                Job("d", JobState.Failed, Base.AddHours(2)),
            ],
            Ct);

        // Act
        var last = await _store.GetLastDoneAtAsync(Ct);

        // Assert
        Assert.Equal(Base.AddMinutes(5).AddTicks(3), last);
    }

    [Fact]
    public async Task GetLastDoneAtAsync_MixedOffsets_ComparesInstantsNotText()
    {
        // Arrange: 10:30+02:00 is 08:30 UTC (earlier), although its text sorts after 09:00+00:00.
        var plusTwo = new DateTimeOffset(2026, 11, 30, 10, 30, 0, TimeSpan.FromHours(2));
        var utc = new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
        await _store.UpsertJobsAsync([Job("a", JobState.Done, plusTwo), Job("b", JobState.Done, utc)], Ct);

        // Act
        var last = await _store.GetLastDoneAtAsync(Ct);

        // Assert
        Assert.Equal(utc, last);
    }

    [Fact]
    public async Task GetLastDoneAtAsync_TextWithoutOffset_IsReadAsUtc()
    {
        // Arrange: a row written by another tool without an offset; SQLite orders it as UTC, so it must be returned as UTC too.
        await _store.UpsertJobsAsync([Job("a", JobState.Done, Base)], Ct);
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_folder, "forge.db")};Pooling=False"))
        {
            await connection.OpenAsync(Ct);
            var command = connection.CreateCommand();
            command.CommandText = "UPDATE job SET finished_at = '2026-11-30T15:00:00.0000000';";
            await command.ExecuteNonQueryAsync(Ct);
        }

        // Act
        var last = await _store.GetLastDoneAtAsync(Ct);

        // Assert
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 15, 0, 0, TimeSpan.Zero), last);
    }

    [Fact]
    public async Task GetLastDoneAtAsync_MarkDone_ReturnsItsFinishTime()
    {
        // Arrange
        await _store.UpsertJobsAsync([Job("a", JobState.Queued, null)], Ct);
        var id = await FirstIdAsync();
        var before = DateTimeOffset.UtcNow;
        await _store.MarkDoneAsync(id, 1.0, Ct);

        // Act
        var last = await _store.GetLastDoneAtAsync(Ct);

        // Assert
        Assert.True(last >= before, $"{last:O} is before {before:O}");
    }

    private static JobRecord Job(string name, JobState state, DateTimeOffset? finishedAt) =>
        new(0, $@"textures\t\{name}.dds", "Skyrim - Textures0.bsa", 8, 8, "BC1_UNORM", "diffuse", null, 32, "m", state, 0, null, null, finishedAt);

    private async Task<long> FirstIdAsync()
    {
        await foreach (var job in _store.GetJobsAsync(null, Ct))
        {
            return job.Id;
        }

        throw new InvalidOperationException("No job.");
    }
}
