using System.Numerics;
using AetheriumForge.Core.Game;
using AetheriumForge.Core.Jobs;
using AetheriumForge.Core.Meshes;
using AetheriumForge.Core.Tests.Archives;
using Microsoft.Data.Sqlite;

namespace AetheriumForge.Core.Tests.Meshes;

public sealed class TextureMeshIndexTests : IAsyncLifetime
{
    private const string VanillaArchive = "Skyrim - Meshes0.bsa";
    private const string ModArchive = "Mod.bsa";
    private const string Hay = @"textures\clutter\hay\hay01.dds";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "aetherium-forge-tests", Guid.NewGuid().ToString("N"));
    private readonly List<TextureMeshIndex> _indexes = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DataFolder => Path.Combine(_root, "game", "Data");

    private string DatabasePath => Path.Combine(_root, "project", "forge.db");

    private GameProfile Profile => new(DataFolder, ["Skyrim.esm", "Mod.esp"], [VanillaArchive], [ModArchive]);

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(DataFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        foreach (var index in _indexes)
        {
            index.Dispose();
        }

        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task FindMeshesAsync_VanillaAndModUsers_ReturnsVanillaFirst()
    {
        WriteArchive(VanillaArchive, (@"meshes\z\vanilla.nif", Nif(Hay)));
        WriteArchive(ModArchive, (@"meshes\a\mod.nif", Nif(Hay)));
        var index = await BuildAsync();

        var usages = await index.FindMeshesAsync(@"Textures\Clutter\Hay\Hay01.dds", Ct);

        Assert.Equal(
            [new MeshUsage(@"meshes\z\vanilla.nif", VanillaArchive, true, TextureSlot.Diffuse), new MeshUsage(@"meshes\a\mod.nif", ModArchive, false, TextureSlot.Diffuse)],
            usages);
    }

    [Fact]
    public async Task FindMeshesAsync_ModArchiveOverridesVanillaMesh_ReturnsModCopyOnly()
    {
        WriteArchive(VanillaArchive, (@"meshes\clutter\haybale01.nif", Nif(Hay)));
        WriteArchive(ModArchive, (@"meshes\clutter\haybale01.nif", Nif(@"textures\mod\hay.dds")));
        var index = await BuildAsync();

        var usages = await index.FindMeshesAsync(Hay, Ct);

        Assert.Empty(usages);
    }

    [Fact]
    public async Task FindMeshesAsync_LooseOverride_ReturnsLooseOrigin()
    {
        WriteArchive(VanillaArchive, (@"meshes\clutter\haybale01.nif", Nif(@"textures\old.dds")));
        WriteLoose(@"meshes\clutter\haybale01.nif", Nif(Hay, @"textures\clutter\hay\hay01_n.dds"));
        var index = await BuildAsync();

        var usages = await index.FindMeshesAsync(@"textures\clutter\hay\hay01_n.dds", Ct);

        Assert.Equal([new MeshUsage(@"meshes\clutter\haybale01.nif", TextureMeshIndex.LooseOrigin, false, TextureSlot.Normal)], usages);
    }

    [Fact]
    public async Task LoadMeshAsync_OverriddenMesh_ReturnsWinningBytes()
    {
        var winning = Nif(@"textures\mod\hay.dds");
        WriteArchive(VanillaArchive, (@"meshes\clutter\haybale01.nif", Nif(Hay)));
        WriteArchive(ModArchive, (@"meshes\clutter\haybale01.nif", winning));
        var index = await BuildAsync();

        var bytes = await index.LoadMeshAsync(@"Meshes\Clutter\HayBale01.nif", Ct);

        Assert.Equal(winning, bytes);
    }

    [Fact]
    public async Task LoadMeshAsync_UnknownMesh_ReturnsNull()
    {
        WriteArchive(VanillaArchive, (@"meshes\a.nif", Nif(Hay)));
        var index = await BuildAsync();

        Assert.Null(await index.LoadMeshAsync(@"meshes\missing.nif", Ct));
    }

    [Fact]
    public async Task FindMeshesAsync_LegacyModMesh_ListedAfterSkyrimSeModMesh()
    {
        var legacy = new TestNifBuilder { BsVersion = 83 };
        legacy.Add("BSShaderTextureSet", TestNifBuilder.TextureSet(Hay));
        WriteArchive(ModArchive, (@"meshes\a\legacy.nif", legacy.Build()), (@"meshes\z\modern.nif", Nif(Hay)));
        var index = await BuildAsync();

        var usages = await index.FindMeshesAsync(Hay, Ct);

        Assert.Equal(@"meshes\z\modern.nif|meshes\a\legacy.nif", string.Join('|', usages.Select(u => u.MeshPath)));
    }
    [Fact]
    public async Task BuildAsync_FirstBuild_ReportsCounts()
    {
        WriteArchive(VanillaArchive, (@"meshes\a.nif", Nif(Hay)), (@"meshes\b.nif", Nif(Hay, @"textures\b_n.dds")), (@"textures\x.dds", [1, 2, 3]));
        WriteArchive(ModArchive, (@"meshes\c.nif", "not a nif"u8.ToArray()));
        var index = await OpenAsync();

        var result = await index.BuildAsync(Profile, null, Ct);

        Assert.Equal((3, 2, 3, 0, 1, 3, 2), (result.Meshes, result.VanillaMeshes, result.Parsed, result.Reused, result.Failed, result.TextureLinks, result.DistinctTextures));
    }

    [Fact]
    public async Task BuildAsync_SecondBuildWithoutChanges_ReusesEveryMesh()
    {
        WriteArchive(VanillaArchive, (@"meshes\a.nif", Nif(Hay)), (@"meshes\b.nif", Nif(Hay)));
        await BuildAsync();
        var index = await OpenAsync();

        var result = await index.BuildAsync(Profile, null, Ct);

        Assert.Equal((0, 2, 2), (result.Parsed, result.Reused, result.TextureLinks));
    }

    [Fact]
    public async Task BuildAsync_LooseMeshDeleted_RemovesItsRows()
    {
        WriteArchive(VanillaArchive, (@"meshes\a.nif", Nif(Hay)));
        WriteLoose(@"meshes\loose.nif", Nif(@"textures\loose.dds"));
        await BuildAsync();
        File.Delete(Path.Combine(DataFolder, @"meshes\loose.nif"));
        var index = await OpenAsync();

        var result = await index.BuildAsync(Profile, null, Ct);

        Assert.Equal((1, 0), (result.Removed, (await index.FindMeshesAsync(@"textures\loose.dds", Ct)).Count));
    }

    [Fact]
    public async Task BuildAsync_MeshWithUnsupportedBlocks_TalliesWarningTypes()
    {
        var builder = MeshBuilder(Hay);
        builder.Add("NiParticleSystem", new byte[8]);
        WriteArchive(VanillaArchive, (@"meshes\a.nif", builder.Build()), (@"meshes\b.nif", Nif(Hay)));
        var index = await OpenAsync();

        var result = await index.BuildAsync(Profile, null, Ct);

        Assert.Equal(1, result.WarningBlockTypes["NiParticleSystem"]);
    }

    [Fact]
    public async Task OpenAsync_DatabaseWithoutMeshTables_AddsThemAndKeepsJobs()
    {
        await using (var connection = new SqliteConnection($"Data Source={DatabasePath}"))
        {
            await connection.OpenAsync(Ct);
            var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE project (key TEXT PRIMARY KEY, value TEXT);
                CREATE TABLE job (id INTEGER PRIMARY KEY, path TEXT UNIQUE NOT NULL, archive TEXT NOT NULL, src_w INT, src_h INT, format TEXT, kind TEXT,
                  grp TEXT, target INT, model TEXT, state TEXT NOT NULL, attempts INT DEFAULT 0, error TEXT, seconds REAL, finished_at TEXT);
                INSERT INTO job (path, archive, state) VALUES ('textures\a.dds', 'Skyrim - Textures0.bsa', 'Queued');
                """;
            await command.ExecuteNonQueryAsync(Ct);
        }

        SqliteConnection.ClearAllPools();

        await OpenAsync();

        Assert.Equal((2L, 1L), (await CountMeshTablesAsync(), await CountJobsAsync()));
    }

    private static byte[] Nif(params string[] textures) => MeshBuilder(textures).Build();

    private static TestNifBuilder MeshBuilder(params string[] textures)
    {
        var builder = new TestNifBuilder();
        var root = builder.Reserve();
        var shape = builder.Add("BSTriShape", builder.TriShape(
            "Shape",
            new TestVertexLayout(),
            [new(Vector3.Zero), new(Vector3.UnitX), new(Vector3.UnitY)],
            [0, 1, 2],
            shader: 2));
        builder.Add("BSLightingShaderProperty", TestNifBuilder.LightingShader(3));
        builder.Add("BSShaderTextureSet", TestNifBuilder.TextureSet(textures));
        builder.Set(root, "BSFadeNode", builder.Node("Root", Vector3.Zero, TestNifBuilder.Identity, 1f, shape));
        return builder;
    }

    private void WriteArchive(string name, params (string Path, byte[] Data)[] files)
    {
        var builder = new TestBsaBuilder();
        foreach (var (path, data) in files)
        {
            builder.Add(path, data);
        }

        builder.WriteTo(DataFolder, name);
    }

    private void WriteLoose(string path, byte[] data)
    {
        var full = Path.Combine(DataFolder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, data);
    }

    private async Task<TextureMeshIndex> OpenAsync()
    {
        var index = await TextureMeshIndex.OpenAsync(DatabasePath, DataFolder, null, Ct);
        _indexes.Add(index);
        return index;
    }

    private async Task<TextureMeshIndex> BuildAsync()
    {
        var index = await OpenAsync();
        await index.BuildAsync(Profile, null, Ct);
        return index;
    }

    private async Task<long> CountMeshTablesAsync() =>
        (long)(await ScalarAsync("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('mesh_file', 'mesh_texture');"))!;

    private async Task<long> CountJobsAsync() => (long)(await ScalarAsync("SELECT COUNT(*) FROM job;"))!;

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={DatabasePath}");
        await connection.OpenAsync(Ct);
        var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(Ct);
    }
}
