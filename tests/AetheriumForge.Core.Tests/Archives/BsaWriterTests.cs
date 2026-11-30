using System.Buffers.Binary;
using System.Text;
using AetheriumForge.Core.Archives;
using AetheriumForge.Core.Packaging;

namespace AetheriumForge.Core.Tests.Archives;

public sealed class BsaWriterTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("af-bsa-writer-tests-").FullName;
    private readonly BsaWriter _writer = new();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WriteAsync_ManyFoldersAndFiles_RoundTripsEveryFileByteForByte()
    {
        // Arrange
        var expected = new Dictionary<string, byte[]>();
        var files = new List<ArchiveFile>();
        for (int folder = 0; folder < 12; folder++)
        {
            for (int file = 0; file < 15; file++)
            {
                string path = $@"textures\set{folder:00}\sub{folder % 3}\item{file:000}_n.dds";
                byte[] data = (folder + file) % 2 == 0 ? Compressible(2000 + (file * 97), folder + file) : Random(1500 + (file * 31), folder * 100 + file);
                files.Add(Source(path, data));
                expected[path] = data;
            }
        }

        // Act
        string archive = await WriteAsync(files);

        // Assert
        using BsaReader reader = BsaReader.Open(archive);
        Assert.Equal(expected, reader.Entries.ToDictionary(e => e.Path, reader.ReadFile));
    }

    [Fact]
    public async Task WriteAsync_EmptyIncompressibleAndCompressibleFiles_StoresEachOptimallyAndRoundTrips()
    {
        // Arrange
        byte[] empty = [];
        byte[] noise = Random(64 * 1024, 1);
        byte[] flat = Compressible(64 * 1024, 2);
        string[] paths = [@"textures\a\empty.dds", @"textures\a\noise.dds", @"textures\a\flat.dds"];
        List<ArchiveFile> files = [Source(paths[0], empty), Source(paths[1], noise), Source(paths[2], flat)];

        // Act
        string archive = await WriteAsync(files);

        // Assert
        using BsaReader reader = BsaReader.Open(archive);
        var actual = reader.Entries.ToDictionary(e => e.Path, e => (e.IsCompressed, Data: Convert.ToHexString(reader.ReadFile(e))));
        Assert.Equal(
            [(false, Convert.ToHexString(empty)), (false, Convert.ToHexString(noise)), (true, Convert.ToHexString(flat))],
            paths.Select(p => actual[p]).ToArray());
    }

    [Fact]
    public async Task WriteAsync_IncompressibleFile_StoresRawBlockWithToggleBit()
    {
        // Arrange
        byte[] noise = Random(4096, 3);

        // Act
        string archive = await WriteAsync([Source(@"textures\noise.dds", noise)]);

        // Assert: the record's raw size carries 0x40000000 and equals the source length.
        byte[] bytes = await File.ReadAllBytesAsync(archive, Token);
        int fileRecord = 36 + 24 + 1 + "textures".Length + 1;
        uint rawSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(fileRecord + 8));
        Assert.Equal(BsaReader.CompressionToggleBit | (uint)noise.Length, rawSize);
    }

    [Fact]
    public async Task WriteAsync_NamesWhoseHashOrderDiffersFromNameOrder_SortsByHashAndRoundTrips()
    {
        // Arrange: same length, first and last two characters, so the low hash words tie and the middle characters decide.
        string[] names = ["azzzzc.dds", "ayyyyc.dds", "abbbbc.dds", "zc.dds", "b.dds", "aaaaac.dds", "c.dds"];
        string[] folders = [@"textures\zz", @"textures\aa", @"textures\m", @"interface\a"];
        var expected = new Dictionary<string, byte[]>();
        var files = new List<ArchiveFile>();
        int seed = 0;
        foreach (string folder in folders)
        {
            foreach (string name in names)
            {
                string path = $@"{folder}\{name}";
                byte[] data = Compressible(300, seed++);
                files.Add(Source(path, data));
                expected[path] = data;
            }
        }

        // Act
        string archive = await WriteAsync(files);

        // Assert
        using BsaReader reader = BsaReader.Open(archive);
        Assert.Equal(reader.Entries.OrderBy(e => e.FolderHash).ThenBy(e => e.FileHash), reader.Entries);
        Assert.Empty(reader.FindHashMismatches());
        Assert.Equal(expected, reader.Entries.ToDictionary(e => e.Path, reader.ReadFile));
    }

    [Fact]
    public async Task WriteAsync_MixedCaseAndForwardSlashPaths_StoresCanonicalPaths()
    {
        // Act
        string archive = await WriteAsync([Source("Textures/Clutter/Bucket01.DDS", Compressible(100, 1))]);

        // Assert
        using BsaReader reader = BsaReader.Open(archive);
        Assert.Equal(@"textures\clutter\bucket01.dds", Assert.Single(reader.Entries).Path);
    }

    [Fact]
    public async Task WriteAsync_Header_HasVersionFlagsCountsAndNameLengths()
    {
        // Arrange
        string[] paths = [@"textures\clutter\bucket01.dds", @"textures\clutter\bucket01_n.dds", @"textures\actors\character\face.dds"];
        List<ArchiveFile> files = paths.Select((p, i) => Source(p, Compressible(256, i))).ToList();

        // Act
        string archive = await WriteAsync(files);

        // Assert
        byte[] bytes = await File.ReadAllBytesAsync(archive, Token);
        Header header = ReadHeader(bytes);
        int folderNames = "textures\\clutter".Length + 1 + "textures\\actors\\character".Length + 1;
        int fileNames = paths.Sum(p => Path.GetFileName(p).Length + 1);
        Assert.Equal(
            (0x00415342u, 105u, 36u, 0x7u, 2u, 3u, (uint)folderNames, (uint)fileNames, (ushort)0x2),
            (header.Magic, header.Version, header.FolderRecordsOffset, header.ArchiveFlags, header.FolderCount, header.FileCount, header.TotalFolderNameLength, header.TotalFileNameLength, header.ContentFlags));
    }

    [Fact]
    public async Task WriteAsync_FolderRecords_OffsetsPointToBlocksPlusTotalFileNameLength()
    {
        // Arrange
        List<ArchiveFile> files =
        [
            Source(@"textures\one\a.dds", Compressible(50, 1)),
            Source(@"textures\one\b.dds", Compressible(50, 2)),
            Source(@"textures\two\c.dds", Compressible(50, 3)),
            Source(@"textures\three\d.dds", Compressible(50, 4)),
        ];

        // Act
        string archive = await WriteAsync(files);

        // Assert: walk the folder blocks from the end of the records and compare each record's offset with the quirk applied.
        byte[] bytes = await File.ReadAllBytesAsync(archive, Token);
        Header header = ReadHeader(bytes);
        var actual = new List<ulong>();
        var expected = new List<ulong>();
        long block = 36 + (24L * header.FolderCount);
        for (int i = 0; i < header.FolderCount; i++)
        {
            int record = 36 + (24 * i);
            uint fileCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(record + 8));
            actual.Add(BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(record + 16)));
            expected.Add((ulong)(block + header.TotalFileNameLength));
            block += 1 + bytes[block] + (16L * fileCount);
        }

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task WriteAsync_FolderBlock_NameLengthByteIncludesNull()
    {
        // Act
        string archive = await WriteAsync([Source(@"textures\abc\x.dds", Compressible(50, 1))]);

        // Assert
        byte[] bytes = await File.ReadAllBytesAsync(archive, Token);
        int block = 36 + 24;
        Assert.Equal(("textures\\abc".Length + 1, "textures\\abc\0"), (bytes[block], Encoding.Latin1.GetString(bytes, block + 1, bytes[block])));
    }

    [Fact]
    public async Task WriteAsync_ExistingDestination_IsReplacedAndNoTemporaryFileRemains()
    {
        // Arrange
        string destination = Path.Combine(_directory, "out.bsa");
        await File.WriteAllTextAsync(destination, "old", Token);

        // Act
        ArchiveWriteResult result = await _writer.WriteAsync(destination, [Source(@"textures\a.dds", Compressible(100, 1))], null, Token);

        // Assert
        Assert.Equal((destination, 1, new FileInfo(destination).Length, true, false), (result.Path, result.FileCount, result.ArchiveLength, result.Validated, File.Exists(destination + ".tmp")));
    }

    [Fact]
    public async Task WriteAsync_Progress_ReportsEveryFileWithRunningByteCount()
    {
        // Arrange
        List<ArchiveFile> files = Enumerable.Range(0, 5).Select(i => Source($@"textures\p\f{i}.dds", Compressible(100 * (i + 1), i))).ToList();
        var reports = new List<ArchiveWriteProgress>();

        // Act
        await _writer.WriteAsync(Path.Combine(_directory, "p.bsa"), files, new SyncProgress(reports.Add), Token);

        // Assert
        // Files are written in hash order, so only the counts and the final byte total are fixed.
        Assert.Equal(
            ("1,2,3,4,5", true, true, 1500L),
            (string.Join(',', reports.Select(r => r.FilesWritten)),reports.All(r => r.FileCount == 5), reports.Zip(reports.Skip(1)).All(p => p.First.BytesRead < p.Second.BytesRead), reports[^1].BytesRead));
    }

    [Fact]
    public async Task WriteAsync_CancelledMidWrite_ThrowsAndLeavesNoFile()
    {
        // Arrange
        string destination = Path.Combine(_directory, "cancel.bsa");
        List<ArchiveFile> files = Enumerable.Range(0, 10).Select(i => Source($@"textures\c\f{i}.dds", Compressible(1000, i))).ToList();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var progress = new SyncProgress(p =>
        {
            if (p.FilesWritten == 3)
            {
                cts.Cancel();
            }
        });

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _writer.WriteAsync(destination, files, progress, cts.Token));

        // Assert
        Assert.Equal((false, false), (File.Exists(destination), File.Exists(destination + ".tmp")));
    }

    [Fact]
    public async Task WriteAsync_AlreadyCancelled_LeavesExistingDestinationUntouched()
    {
        // Arrange
        string destination = Path.Combine(_directory, "keep.bsa");
        await File.WriteAllTextAsync(destination, "old", Token);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _writer.WriteAsync(destination, [Source(@"textures\a.dds", Compressible(10, 1))], null, cts.Token));

        // Assert
        Assert.Equal(("old", false), (await File.ReadAllTextAsync(destination, Token), File.Exists(destination + ".tmp")));
    }

    [Fact]
    public async Task WriteAsync_OffsetsBeyondUInt32_ThrowsArgumentExceptionAndWritesNothing()
    {
        // Arrange: declared lengths are what the size check uses, so no huge files are needed.
        string destination = Path.Combine(_directory, "huge.bsa");
        ArchiveFile small = Source(@"textures\a.dds", Compressible(10, 1));
        List<ArchiveFile> files =
        [
            small with { Length = BsaWriter.MaxFileLength },
            Source(@"textures\b.dds", Compressible(10, 2)) with { Length = BsaWriter.MaxFileLength },
            Source(@"textures\c.dds", Compressible(10, 3)) with { Length = BsaWriter.MaxFileLength },
            Source(@"textures\d.dds", Compressible(10, 4)) with { Length = BsaWriter.MaxFileLength },
        ];

        // Act
        await Assert.ThrowsAsync<ArgumentException>(() => _writer.WriteAsync(destination, files, null, Token));

        // Assert
        Assert.Equal((false, false), (File.Exists(destination), File.Exists(destination + ".tmp")));
    }

    [Fact]
    public async Task WriteAsync_FileLargerThanSizeField_ThrowsArgumentException()
    {
        // Arrange
        ArchiveFile file = Source(@"textures\a.dds", Compressible(10, 1)) with { Length = BsaWriter.MaxFileLength + 1 };

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() => _writer.WriteAsync(Path.Combine(_directory, "big.bsa"), [file], null, Token));
    }

    [Fact]
    public async Task WriteAsync_DuplicatePathsDifferingInCase_ThrowsArgumentException()
    {
        // Arrange
        List<ArchiveFile> files = [Source(@"textures\a.dds", Compressible(10, 1)), Source(@"Textures\A.DDS", Compressible(10, 2))];

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() => _writer.WriteAsync(Path.Combine(_directory, "dup.bsa"), files, null, Token));
    }

    [Fact]
    public async Task WriteAsync_NoFiles_ThrowsArgumentException()
    {
        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() => _writer.WriteAsync(Path.Combine(_directory, "none.bsa"), [], null, Token));
    }

    [Fact]
    public async Task WriteAsync_MissingSource_ThrowsAndLeavesNoFile()
    {
        // Arrange
        string destination = Path.Combine(_directory, "missing.bsa");
        var file = new ArchiveFile(@"textures\a.dds", Path.Combine(_directory, "does-not-exist.dds"), 10);

        // Act
        await Assert.ThrowsAsync<FileNotFoundException>(() => _writer.WriteAsync(destination, [file], null, Token));

        // Assert
        Assert.Equal((false, false), (File.Exists(destination), File.Exists(destination + ".tmp")));
    }

    [Fact]
    public async Task WriteAsync_FilesSpanningManyLz4Blocks_RoundTrip()
    {
        // Arrange: well over the 64 KB frame block size, both compressible and not.
        byte[] flat = Compressible(700 * 1024, 5);
        byte[] noise = Random(300 * 1024, 6);
        byte[] mixed = [.. Compressible(200 * 1024, 7), .. Random(200 * 1024, 8)];
        var expected = new Dictionary<string, byte[]> { [@"textures\big\flat.dds"] = flat, [@"textures\big\noise.dds"] = noise, [@"textures\big\mixed.dds"] = mixed };

        // Act
        string archive = await WriteAsync(expected.Select(p => Source(p.Key, p.Value)).ToList());

        // Assert
        using BsaReader reader = BsaReader.Open(archive);
        Assert.Equal(expected, reader.Entries.ToDictionary(e => e.Path, reader.ReadFile));
    }

    [Fact]
    public async Task WriteAsync_NonLatin1Name_ThrowsArgumentException()
    {
        // Arrange
        ArchiveFile file = Source(@"textures\ελληνικά.dds", Compressible(10, 1));

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() => _writer.WriteAsync(Path.Combine(_directory, "greek.bsa"), [file], null, Token));
    }

    [Fact]
    public async Task WriteAsync_FolderNameLongerThan254_ThrowsArgumentException()
    {
        // Arrange
        ArchiveFile file = Source($@"textures\{new string('f', 250)}\a.dds", Compressible(10, 1));

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() => _writer.WriteAsync(Path.Combine(_directory, "long.bsa"), [file], null, Token));
    }

    [Theory]
    [InlineData(1, new[] { 0 })]
    [InlineData(8, new[] { 0, 1, 2, 3, 4, 5, 6, 7 })]
    [InlineData(15, new[] { 0, 2, 4, 6, 8, 10, 12, 14 })]
    public void SampleIndexes_Count_SpreadsFromFirstToLast(int count, int[] expected)
    {
        // Act
        IReadOnlyList<int> sample = BsaWriter.SampleIndexes(count);

        // Assert
        Assert.Equal(expected, sample);
    }

    private static byte[] Random(int length, int seed)
    {
        byte[] data = new byte[length];
        new Random(seed).NextBytes(data);

        return data;
    }

    private static byte[] Compressible(int length, int seed)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i / 16) + seed);
        }

        return data;
    }

    private static Header ReadHeader(byte[] bytes) => new(
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0)),
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)),
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)),
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)),
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)),
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20)),
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24)),
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(28)),
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(32)));

    private ArchiveFile Source(string archivePath, byte[] data)
    {
        string sourcePath = Path.Combine(_directory, "src", $"{Guid.NewGuid():N}.dds");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
        File.WriteAllBytes(sourcePath, data);

        return new ArchiveFile(archivePath, sourcePath, data.Length);
    }

    private async Task<string> WriteAsync(IReadOnlyList<ArchiveFile> files)
    {
        string destination = Path.Combine(_directory, $"{Guid.NewGuid():N}.bsa");
        ArchiveWriteResult result = await _writer.WriteAsync(destination, files, null, Token);
        Assert.True(result.Validated);

        return destination;
    }

    private readonly record struct Header(
        uint Magic,
        uint Version,
        uint FolderRecordsOffset,
        uint ArchiveFlags,
        uint FolderCount,
        uint FileCount,
        uint TotalFolderNameLength,
        uint TotalFileNameLength,
        ushort ContentFlags);

    /// <summary>Reports synchronously on the writer's thread, unlike <see cref="Progress{T}"/>.</summary>
    private sealed class SyncProgress(Action<ArchiveWriteProgress> report) : IProgress<ArchiveWriteProgress>
    {
        public void Report(ArchiveWriteProgress value) => report(value);
    }
}
