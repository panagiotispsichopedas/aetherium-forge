using System.Buffers.Binary;
using System.Text;
using AetheriumForge.Core.Packaging;

namespace AetheriumForge.Core.Tests.Packaging;

public sealed class EslPluginWriterTests : IDisposable
{
    private static readonly PluginHeader Header = new("Aetherium Forge", "Upscaled vanilla textures; fills gaps only.");

    private readonly string _directory = Directory.CreateTempSubdirectory("af-plugin-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task WriteAsync_Header_WritesFileStartingWithTes4()
    {
        // Arrange
        string path = Path.Combine(_directory, "AetheriumForge - Textures 01.esp");

        // Act
        await new EslPluginWriter().WriteAsync(path, Header, TestContext.Current.CancellationToken);

        // Assert
        byte[] bytes = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal("TES4", Encoding.ASCII.GetString(bytes, 0, 4));
    }

    [Fact]
    public void Build_Header_DataSizeMatchesBytesAfterRecordHeader()
    {
        // Act
        byte[] bytes = EslPluginWriter.Build(Header);

        // Assert
        Assert.Equal((uint)(bytes.Length - EslPluginWriter.RecordHeaderSize), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
    }

    [Fact]
    public void Build_Header_RecordHeaderHasLightFlagZeroFormIdAndVersion44()
    {
        // Act
        byte[] bytes = EslPluginWriter.Build(Header);

        // Assert
        Assert.Equal(
            (0x200u, 0u, 0u, (ushort)44, (ushort)0),
            (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)),
             BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)),
             BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)),
             BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(20)),
             BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22))));
    }

    [Fact]
    public void Build_Header_SubrecordsAreHedrCnamSnamWithExpectedValues()
    {
        // Act
        byte[] bytes = EslPluginWriter.Build(Header);

        // Assert
        List<(string Type, byte[] Data)> subrecords = ReadSubrecords(bytes);
        byte[] hedr = subrecords[0].Data;
        Assert.Equal(
            ("HEDR,CNAM,SNAM", 12, 1.70f, 0, 0x800u, "Aetherium Forge\0", $"{Header.Description}\0"),
            (string.Join(',', subrecords.Select(s => s.Type)),
             hedr.Length,
             BinaryPrimitives.ReadSingleLittleEndian(hedr),
             BinaryPrimitives.ReadInt32LittleEndian(hedr.AsSpan(4)),
             BinaryPrimitives.ReadUInt32LittleEndian(hedr.AsSpan(8)),
             Encoding.Latin1.GetString(subrecords[1].Data),
             Encoding.Latin1.GetString(subrecords[2].Data)));
    }

    [Fact]
    public void Build_DescriptionTooLongForSubrecord_ThrowsArgumentException()
    {
        // Arrange
        var header = new PluginHeader("Aetherium Forge", new string('x', ushort.MaxValue));

        // Act & Assert
        Assert.Throws<ArgumentException>(() => EslPluginWriter.Build(header));
    }

    [Fact]
    public async Task WriteAsync_ExistingFile_IsReplaced()
    {
        // Arrange
        string path = Path.Combine(_directory, "replace.esp");
        await File.WriteAllTextAsync(path, new string('x', 4096), TestContext.Current.CancellationToken);

        // Act
        await new EslPluginWriter().WriteAsync(path, Header, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(EslPluginWriter.Build(Header), await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WriteAsync_Cancelled_LeavesExistingFileAndNoTemporary()
    {
        // Arrange
        string path = Path.Combine(_directory, "keep.esp");
        await File.WriteAllTextAsync(path, "old", TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new EslPluginWriter().WriteAsync(path, Header, cts.Token));

        // Assert
        Assert.Equal(("old", false), (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), File.Exists(path + ".tmp")));
    }

    [Fact]
    public void Build_DescriptionAtSubrecordLimit_StoresItWithNull()
    {
        // Arrange
        var header = new PluginHeader("Aetherium Forge", new string('x', ushort.MaxValue - 1));

        // Act
        byte[] bytes = EslPluginWriter.Build(header);

        // Assert
        Assert.Equal(ushort.MaxValue, ReadSubrecords(bytes)[2].Data.Length);
    }

    private static List<(string Type, byte[] Data)> ReadSubrecords(byte[] bytes)
    {
        var subrecords = new List<(string, byte[])>();
        int position = EslPluginWriter.RecordHeaderSize;
        while (position < bytes.Length)
        {
            string type = Encoding.ASCII.GetString(bytes, position, 4);
            int size = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(position + 4));
            subrecords.Add((type, bytes.AsSpan(position + 6, size).ToArray()));
            position += 6 + size;
        }

        return subrecords;
    }
}
