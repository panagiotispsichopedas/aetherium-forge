using AetheriumForge.Core.Archives;
using AetheriumForge.Core.Packaging;

namespace AetheriumForge.Core.Tests.Archives;

/// <summary>
/// Rewrites real vanilla textures into a new archive. Runs only when the <c>AETHERIUM_SKYRIM_DATA</c> environment variable points
/// to a Skyrim Special Edition <c>Data</c> folder.
/// </summary>
public sealed class BsaWriterVanillaTests : IDisposable
{
    private const string DataFolderVariable = "AETHERIUM_SKYRIM_DATA";
    private const int SampleSize = 40;

    private readonly string _directory = Directory.CreateTempSubdirectory("af-bsa-writer-vanilla-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task WriteAsync_VanillaTextures_RoundTripsByteForByte()
    {
        // Arrange
        string? dataFolder = Environment.GetEnvironmentVariable(DataFolderVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(dataFolder), $"{DataFolderVariable} is not set.");
        string source = Path.Combine(dataFolder!, "Skyrim - Textures0.bsa");
        Assert.SkipUnless(File.Exists(source), $"'{source}' not found.");

        var expected = new Dictionary<string, byte[]>();
        var files = new List<ArchiveFile>();
        using (BsaReader vanilla = BsaReader.Open(source))
        {
            int step = Math.Max(1, vanilla.Entries.Count / SampleSize);
            for (int i = 0; i < vanilla.Entries.Count && files.Count < SampleSize; i += step)
            {
                BsaEntry entry = vanilla.Entries[i];
                byte[] data = vanilla.ReadFile(entry);
                string extracted = Path.Combine(_directory, "src", $"{files.Count}.dds");
                Directory.CreateDirectory(Path.GetDirectoryName(extracted)!);
                await File.WriteAllBytesAsync(extracted, data, TestContext.Current.CancellationToken);
                files.Add(new ArchiveFile(entry.Path, extracted, data.Length));
                expected[entry.Path] = data;
            }
        }

        // Act
        string archive = Path.Combine(_directory, "rewritten.bsa");
        await new BsaWriter().WriteAsync(archive, files, null, TestContext.Current.CancellationToken);

        // Assert
        using BsaReader reader = BsaReader.Open(archive);
        Assert.Empty(reader.FindHashMismatches());
        Assert.Equal(expected, reader.Entries.ToDictionary(e => e.Path, reader.ReadFile));
    }
}
