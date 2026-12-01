using AetheriumForge.Core.Archives;
using AetheriumForge.Core.Meshes;

namespace AetheriumForge.Core.Tests.Meshes;

/// <summary>
/// Integration test over a real vanilla mesh. It runs only when the <c>AETHERIUM_SKYRIM_DATA</c> environment variable points to a Skyrim
/// Special Edition <c>Data</c> folder. No game asset is stored in the repository.
/// </summary>
public sealed class NifReaderVanillaTests
{
    private const string DataFolderVariable = "AETHERIUM_SKYRIM_DATA";
    private const string HayBale = @"meshes\clutter\hay\haybale01.nif";
    private const string Hay = @"textures\clutter\hay\hay01.dds";

    [Fact]
    public void Read_VanillaHayBale_BindsHayDiffuse()
    {
        // Arrange
        var bytes = ReadVanillaMesh(HayBale);

        // Act
        var mesh = new NifReader().Read(HayBale, bytes);

        // Assert
        Assert.Contains(mesh.Parts, p => p.Positions.Count > 0 && p.Material.Textures.GetValueOrDefault(TextureSlot.Diffuse) == Hay);
    }

    [Fact]
    public void ScanTextures_VanillaHayBale_ListsHayDiffuse()
    {
        // Arrange
        var bytes = ReadVanillaMesh(HayBale);

        // Act
        var scan = NifReader.ScanTextures(bytes);

        // Assert
        Assert.Contains(new MeshTextureBinding(Hay, TextureSlot.Diffuse), scan.Textures);
    }

    [Fact]
    public void Read_VanillaCommonBed_HasFinitePositions()
    {
        // Arrange
        const string path = @"meshes\furniture\common\commonbed01.nif";
        var bytes = ReadVanillaMesh(path);

        // Act
        var mesh = new NifReader().Read(path, bytes);

        // Assert
        var bad = mesh.Parts.Where(p => p.Positions.Any(v => !float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z))).Select(p => p.Name).ToList();
        Assert.True(bad.Count == 0, $"Non-finite positions in: {string.Join(", ", bad)}; first: {string.Join(" | ", mesh.Parts.Select(p => $"{p.Name} {p.Positions[0]}"))}");
    }
    private static byte[] ReadVanillaMesh(string path)
    {
        var dataFolder = Environment.GetEnvironmentVariable(DataFolderVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(dataFolder), $"{DataFolderVariable} is not set.");
        Assert.SkipUnless(Directory.Exists(dataFolder), $"{DataFolderVariable} '{dataFolder}' does not exist.");

        foreach (var name in new[] { "Skyrim - Meshes0.bsa", "Skyrim - Meshes1.bsa" })
        {
            var archive = Path.Combine(dataFolder, name);
            if (!File.Exists(archive))
            {
                continue;
            }

            using var reader = BsaReader.Open(archive);
            if (reader.Entries.FirstOrDefault(e => e.Path == path) is { } entry)
            {
                return reader.ReadFile(entry);
            }
        }

        Assert.Skip($"{path} was not found in the vanilla mesh archives.");
        return [];
    }
}
