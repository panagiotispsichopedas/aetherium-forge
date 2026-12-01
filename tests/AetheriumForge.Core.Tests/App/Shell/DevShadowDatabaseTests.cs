using AetheriumForge.App.Dev;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Meshes;
using Microsoft.Data.Sqlite;

namespace AetheriumForge.Core.Tests.App.Shell;

public sealed class DevShadowDatabaseTests : IDisposable
{
    private const string Mesh = @"meshes\clutter\barrel01.nif";
    private const string Texture = @"textures\clutter\barrel01.dds";

    private readonly string _folder = Directory.CreateTempSubdirectory("af-shadow-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ProjectDb => Path.Combine(_folder, "project", "forge.db");

    private string ShadowDb => Path.Combine(_folder, "shadow", "forge.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task PrepareAsync_ShadowWithIndex_IsReusedNotCopied()
    {
        await CreateAsync(ProjectDb, meshes: 0);
        await CreateAsync(ShadowDb, meshes: 3);

        var (state, meshes) = await DevShadowDatabase.PrepareAsync(ProjectDb, ShadowDb, Ct);

        Assert.Equal((ShadowState.Reused, 3L), (state, meshes));
    }

    [Fact]
    public async Task OpenIndex_ShadowBuiltEarlier_FindsMeshesWithoutRebuild()
    {
        await CreateAsync(ProjectDb, meshes: 0);
        await CreateAsync(ShadowDb, meshes: 1);
        await DevShadowDatabase.PrepareAsync(ProjectDb, ShadowDb, Ct);

        using var index = await TextureMeshIndex.OpenAsync(ShadowDb, Directory.CreateDirectory(Path.Combine(_folder, "data")).FullName, cancellationToken: Ct);
        var usages = await index.FindMeshesAsync(Texture, Ct);

        Assert.Equal([Mesh + "0"], usages.Select(u => u.MeshPath));
    }

    [Fact]
    public async Task PrepareAsync_NoShadow_CopiesTheProject()
    {
        await CreateAsync(ProjectDb, meshes: 2);

        var (state, meshes) = await DevShadowDatabase.PrepareAsync(ProjectDb, ShadowDb, Ct);

        Assert.Equal((ShadowState.Copied, 2L), (state, meshes));
    }

    [Fact]
    public async Task PrepareAsync_EmptyShadowButIndexedProject_ReplacesTheCopy()
    {
        await CreateAsync(ProjectDb, meshes: 4);
        await CreateAsync(ShadowDb, meshes: 0);

        var (state, meshes) = await DevShadowDatabase.PrepareAsync(ProjectDb, ShadowDb, Ct);

        Assert.Equal((ShadowState.Refreshed, 4L), (state, meshes));
    }

    [Fact]
    public async Task PrepareAsync_NeitherIndexed_KeepsTheCopy()
    {
        await CreateAsync(ProjectDb, meshes: 0);
        await CreateAsync(ShadowDb, meshes: 0);

        var (state, _) = await DevShadowDatabase.PrepareAsync(ProjectDb, ShadowDb, Ct);

        Assert.Equal(ShadowState.ReusedEmpty, state);
    }

    [Fact]
    public async Task CountMeshesAsync_IndexStillInWalOfAnOpenConnection_IsSeen()
    {
        await CreateAsync(ShadowDb, meshes: 0);
        await using var writer = new SqliteConnection($"Data Source={ShadowDb};Pooling=False");
        await writer.OpenAsync(Ct);
        await InsertAsync(writer, 5);

        Assert.Equal(5L, await DevShadowDatabase.CountMeshesAsync(ShadowDb, Ct));
    }

    [Fact]
    public async Task CountMeshesAsync_DatabaseWithoutMeshTables_IsZero()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ProjectDb)!);
        await using (var connection = new SqliteConnection($"Data Source={ProjectDb};Pooling=False"))
        {
            await connection.OpenAsync(Ct);
            var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE project (key TEXT PRIMARY KEY, value TEXT);";
            await command.ExecuteNonQueryAsync(Ct);
        }

        Assert.Equal(0L, await DevShadowDatabase.CountMeshesAsync(ProjectDb, Ct));
    }

    [Fact]
    public void FolderFor_SameProjectDifferentCase_SameFolder()
    {
        Assert.Equal(DevShadowDatabase.FolderFor(_folder, @"F:\Projects\Skyrim"), DevShadowDatabase.FolderFor(_folder, @"f:\projects\skyrim"));
    }

    private static async Task CreateAsync(string path, int meshes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var store = await JobStore.OpenAsync(path, Ct);
        await store.DisposeAsync();
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync(Ct);
        await InsertAsync(connection, meshes);
    }

    private static async Task InsertAsync(SqliteConnection connection, int meshes)
    {
        for (var i = 0; i < meshes; i++)
        {
            var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO mesh_file (path, origin, is_vanilla, legacy, stamp) VALUES ($mesh, 'Skyrim - Meshes0.bsa', 1, 0, 'v1');
                INSERT INTO mesh_texture (texture, mesh, slot) VALUES ($texture, $mesh, 0);
                """;
            command.Parameters.AddWithValue("$mesh", Mesh + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$texture", Texture);
            await command.ExecuteNonQueryAsync(Ct);
        }
    }
}
