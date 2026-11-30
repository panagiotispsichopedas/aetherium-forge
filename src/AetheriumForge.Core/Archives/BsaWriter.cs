using System.Buffers.Binary;
using System.Text;
using AetheriumForge.Core.Common;
using AetheriumForge.Core.Packaging;
using K4os.Compression.LZ4.Streams;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.Core.Archives;

/// <summary>
/// Writes Skyrim SE (version 105) texture archives (IMPLEMENTATION_GUIDE §6, "Writer rules").
/// </summary>
/// <remarks>
/// <para>Layout: 36-byte header, folder records sorted by folder hash, one block per folder (length-prefixed name, then file
/// records sorted by file hash), the file-name block, then the data blocks. Each folder record's offset is its block's absolute
/// offset plus the total file-name length, the historical quirk the game expects.</para>
/// <para>Data is streamed: each source file is LZ4-frame compressed straight into the archive. When the compressed block
/// (including its 4-byte original-size prefix) is not smaller than the source, the block is rewritten raw and its record carries
/// <see cref="BsaReader.CompressionToggleBit"/>. The directory is written last, once every block's offset and size is known.</para>
/// <para>The archive is written next to the destination under a temporary name, reopened with <see cref="BsaReader"/> to check the
/// directory and byte-compare a sample of files with their sources, and only then moved into place.</para>
/// <para>The writer enforces only the format's hard limit (32-bit offsets, about 4 GiB). Keeping each archive under the
/// community-safe 2 GB is the caller's job; the package planner fills archives up to <see cref="PackageOptions.MaxArchiveBytes"/>.</para>
/// </remarks>
public sealed partial class BsaWriter : IBsaArchiveWriter
{
    /// <summary>Archive flags written to every archive: folder names, file names, compressed by default (no embedded names).</summary>
    public const uint ArchiveFlags = BsaReader.FlagFolderNames | BsaReader.FlagFileNames | BsaReader.FlagCompressed;

    /// <summary>Content flags written to every archive (textures).</summary>
    public const ushort TextureContentFlags = 0x2;

    /// <summary>Largest source file the writer accepts: a record's size must stay below <see cref="BsaReader.CompressionToggleBit"/>.</summary>
    public const long MaxFileLength = BsaReader.CompressionToggleBit - 1;

    /// <summary>Number of files whose bytes are compared with their sources after writing.</summary>
    public const int ValidationSampleSize = 8;

    private const int HeaderSize = 36;
    private const int FolderRecordSize = 24;
    private const int FileRecordSize = 16;
    private const int CopyBufferSize = 1024 * 1024;
    private const string TemporarySuffix = ".tmp";

    /// <summary>
    /// LZ4 frame settings, pinned to the lz4frame defaults that BSArch and the vanilla archives use: 64 KB linked blocks, default
    /// compression level, no block or content checksums and no content size in the frame header.
    /// </summary>
    private static readonly LZ4EncoderSettings FrameSettings = new()
    {
        BlockSize = 64 * 1024,
        ChainBlocks = true,
        BlockChecksum = false,
        ContentChecksum = false,
        ContentLength = null,
        CompressionLevel = K4os.Compression.LZ4.LZ4Level.L00_FAST,
    };

    private readonly ILogger<BsaWriter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="BsaWriter"/> class.
    /// </summary>
    /// <param name="logger">Logger; <see langword="null"/> disables logging.</param>
    public BsaWriter(ILogger<BsaWriter>? logger = null) => _logger = logger ?? NullLogger<BsaWriter>.Instance;

    /// <inheritdoc/>
    /// <exception cref="ArgumentNullException"><paramref name="archivePath"/> or <paramref name="files"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="files"/> is empty, holds duplicate or invalid paths, holds names that collide on their hash, a file is larger than
    /// <see cref="MaxFileLength"/>, or the archive's offsets would exceed <see cref="uint.MaxValue"/>.
    /// </exception>
    /// <exception cref="InvalidDataException">The written archive failed validation; nothing is moved into place.</exception>
    /// <exception cref="OperationCanceledException">The write was cancelled; the partial archive is deleted.</exception>
    public async Task<ArchiveWriteResult> WriteAsync(string archivePath, IReadOnlyList<ArchiveFile> files, IProgress<ArchiveWriteProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(files);

        string destination = Path.GetFullPath(archivePath);
        Layout layout = Plan(files);
        string temporary = destination + TemporarySuffix;
        LogWriting(destination, layout.FileCount, layout.Folders.Count);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await WriteArchiveAsync(temporary, layout, progress, cancellationToken).ConfigureAwait(false);
            await ValidateAsync(temporary, layout, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        catch (OperationCanceledException)
        {
            DeleteQuietly(temporary);
            LogCancelled(destination);
            throw;
        }
        catch (Exception ex)
        {
            DeleteQuietly(temporary);
            LogFailed(ex, destination);
            throw;
        }

        long length = new FileInfo(destination).Length;
        LogWritten(destination, layout.FileCount, length);

        return new ArchiveWriteResult(destination, layout.FileCount, length, Validated: true);
    }

    /// <summary>
    /// Groups, sorts and sizes the directory, and rejects inputs the format cannot hold.
    /// </summary>
    private static Layout Plan(IReadOnlyList<ArchiveFile> files)
    {
        if (files.Count == 0)
        {
            throw new ArgumentException("An archive needs at least one file.", nameof(files));
        }

        var seen = new HashSet<string>(GamePath.Comparer);
        var byFolder = new Dictionary<string, List<PlannedFile>>(GamePath.Comparer);
        long declaredBytes = 0;
        foreach (ArchiveFile file in files)
        {
            ArgumentNullException.ThrowIfNull(file, nameof(files));
            ArgumentException.ThrowIfNullOrWhiteSpace(file.ArchivePath, nameof(files));
            ArgumentException.ThrowIfNullOrWhiteSpace(file.SourcePath, nameof(files));

            string path = GamePath.Normalize(file.ArchivePath);
            if (path.Length == 0 || path.Contains("\\\\", StringComparison.Ordinal))
            {
                throw new ArgumentException($"'{file.ArchivePath}' is not a valid archive path.", nameof(files));
            }

            if (!IsLatin1(path))
            {
                throw new ArgumentException($"'{path}' has characters that BSA names cannot store (Latin-1 only).", nameof(files));
            }

            if (!seen.Add(path))
            {
                throw new ArgumentException($"'{path}' appears more than once.", nameof(files));
            }

            if (file.Length is < 0 or > MaxFileLength)
            {
                throw new ArgumentException($"'{path}' is {file.Length} bytes; a BSA file must be at most {MaxFileLength} bytes.", nameof(files));
            }

            int separator = path.LastIndexOf('\\');
            string folder = separator < 0 ? string.Empty : path[..separator];
            string name = path[(separator + 1)..];
            if (folder.Length + 1 > byte.MaxValue)
            {
                throw new ArgumentException($"Folder '{folder}' is longer than the {byte.MaxValue - 1} characters a BSA folder name can hold.", nameof(files));
            }

            if (!byFolder.TryGetValue(folder, out List<PlannedFile>? list))
            {
                list = [];
                byFolder.Add(folder, list);
            }

            list.Add(new PlannedFile(path, name, TesHash.HashFile(name), file));
            declaredBytes += file.Length;
        }

        List<PlannedFolder> folders = byFolder
            .Select(pair => new PlannedFolder(pair.Key, TesHash.HashFolder(pair.Key), pair.Value.OrderBy(f => f.Hash).ToList()))
            .OrderBy(f => f.Hash)
            .ToList();

        if (FindHashCollision(folders) is { } collision)
        {
            throw new ArgumentException($"{collision}; the game could not tell them apart.", nameof(files));
        }

        long totalFolderNameLength = folders.Sum(f => f.Name.Length + 1L);
        long totalFileNameLength = folders.Sum(f => f.Files.Sum(file => file.Name.Length + 1L));
        long folderBlocksStart = HeaderSize + ((long)folders.Count * FolderRecordSize);
        long fileNamesStart = folderBlocksStart + folders.Sum(f => FolderBlockLength(f));
        long dataStart = fileNamesStart + totalFileNameLength;

        // A block is never larger than its source (incompressible files are stored raw), so this bounds the final size.
        if (dataStart + declaredBytes > uint.MaxValue)
        {
            throw new ArgumentException(
                $"The archive would be {dataStart + declaredBytes} bytes; BSA offsets are 32-bit, so an archive must stay at most {uint.MaxValue} bytes.",
                nameof(files));
        }

        return new Layout(folders, files.Count, (uint)totalFolderNameLength, (uint)totalFileNameLength, folderBlocksStart, dataStart);
    }

    /// <summary>
    /// Describes the first pair of folders, or files within one folder, that share a hash; <see langword="null"/> when all are unique.
    /// Both lists are sorted by hash, so equal hashes are adjacent.
    /// </summary>
    private static string? FindHashCollision(List<PlannedFolder> folders)
    {
        for (int i = 1; i < folders.Count; i++)
        {
            if (folders[i].Hash == folders[i - 1].Hash)
            {
                return $"Folders '{folders[i - 1].Name}' and '{folders[i].Name}' have the same hash";
            }
        }

        foreach (PlannedFolder folder in folders)
        {
            for (int i = 1; i < folder.Files.Count; i++)
            {
                if (folder.Files[i].Hash == folder.Files[i - 1].Hash)
                {
                    return $"'{folder.Files[i - 1].Path}' and '{folder.Files[i].Path}' have the same hash";
                }
            }
        }

        return null;
    }

    private static long FolderBlockLength(PlannedFolder folder) => 1 + folder.Name.Length + 1 + ((long)folder.Files.Count * FileRecordSize);

    private static bool IsLatin1(string value)
    {
        foreach (char c in value)
        {
            if (c > 'ÿ')
            {
                return false;
            }
        }

        return true;
    }

    private static async Task WriteArchiveAsync(string temporary, Layout layout, IProgress<ArchiveWriteProgress>? progress, CancellationToken cancellationToken)
    {
        var output = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None, CopyBufferSize, FileOptions.Asynchronous);
        await using (output.ConfigureAwait(false))
        {
            output.Position = layout.DataStart;
            int written = 0;
            long bytesRead = 0;
            foreach (PlannedFolder folder in layout.Folders)
            {
                foreach (PlannedFile file in folder.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bytesRead += await WriteBlockAsync(output, file, cancellationToken).ConfigureAwait(false);
                    written++;
                    progress?.Report(new ArchiveWriteProgress(written, layout.FileCount, bytesRead));
                }
            }

            output.Position = 0;
            byte[] directory = BuildDirectory(layout);
            await output.WriteAsync(directory, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Writes one data block at the stream's position and records its offset, size and compression on <paramref name="file"/>.
    /// </summary>
    /// <returns>The number of source bytes the block holds.</returns>
    private static async Task<long> WriteBlockAsync(FileStream output, PlannedFile file, CancellationToken cancellationToken)
    {
        long start = output.Position;
        var source = new FileStream(file.Source.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (source.ConfigureAwait(false))
        {
            long sourceLength = source.Length;
            if (sourceLength > MaxFileLength)
            {
                throw new InvalidDataException($"'{file.Source.SourcePath}' is {sourceLength} bytes; a BSA file must be at most {MaxFileLength} bytes.");
            }

            byte[] prefix = new byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32LittleEndian(prefix, (uint)sourceLength);
            await output.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
            var encoder = LZ4Stream.Encode(output, FrameSettings, leaveOpen: true);
            await using (encoder.ConfigureAwait(false))
            {
                await source.CopyToAsync(encoder, CopyBufferSize, cancellationToken).ConfigureAwait(false);
            }

            long blockLength = output.Position - start;
            file.Compressed = blockLength < sourceLength;
            if (!file.Compressed)
            {
                // Compression did not shrink the file: rewrite it raw and flip the toggle bit in its record.
                output.Position = start;
                output.SetLength(start);
                source.Position = 0;
                await source.CopyToAsync(output, CopyBufferSize, cancellationToken).ConfigureAwait(false);
                blockLength = output.Position - start;
            }

            if (output.Position > uint.MaxValue)
            {
                throw new InvalidDataException($"The archive grew past {uint.MaxValue} bytes while writing '{file.Path}' (a source file changed size); BSA offsets are 32-bit.");
            }

            file.Offset = (uint)start;
            file.Size = (uint)blockLength;

            return sourceLength;
        }
    }

    private static byte[] BuildDirectory(Layout layout)
    {
        using var buffer = new MemoryStream((int)layout.DataStart);
        using var writer = new BinaryWriter(buffer, Encoding.Latin1, leaveOpen: true);

        writer.Write("BSA\0"u8);
        writer.Write(BsaReader.SupportedVersion);
        writer.Write((uint)HeaderSize);
        writer.Write(ArchiveFlags);
        writer.Write((uint)layout.Folders.Count);
        writer.Write((uint)layout.FileCount);
        writer.Write(layout.TotalFolderNameLength);
        writer.Write(layout.TotalFileNameLength);
        writer.Write(TextureContentFlags);
        writer.Write((ushort)0);

        long blockOffset = layout.FolderBlocksStart;
        foreach (PlannedFolder folder in layout.Folders)
        {
            writer.Write(folder.Hash);
            writer.Write((uint)folder.Files.Count);
            writer.Write(0u);
            writer.Write((ulong)(blockOffset + layout.TotalFileNameLength));
            blockOffset += FolderBlockLength(folder);
        }

        foreach (PlannedFolder folder in layout.Folders)
        {
            writer.Write((byte)(folder.Name.Length + 1));
            writer.Write(Encoding.Latin1.GetBytes(folder.Name));
            writer.Write((byte)0);
            foreach (PlannedFile file in folder.Files)
            {
                writer.Write(file.Hash);
                writer.Write(file.Size | (file.Compressed ? 0u : BsaReader.CompressionToggleBit));
                writer.Write(file.Offset);
            }
        }

        foreach (PlannedFolder folder in layout.Folders)
        {
            foreach (PlannedFile file in folder.Files)
            {
                writer.Write(Encoding.Latin1.GetBytes(file.Name));
                writer.Write((byte)0);
            }
        }

        writer.Flush();
        if (buffer.Length != layout.DataStart)
        {
            throw new InvalidOperationException($"Directory is {buffer.Length} bytes but the layout reserved {layout.DataStart}.");
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// Reopens the written archive and checks its header, directory and a sample of file contents against the sources.
    /// </summary>
    private static async Task ValidateAsync(string temporary, Layout layout, CancellationToken cancellationToken)
    {
        using BsaReader reader = BsaReader.Open(temporary);
        if (reader.ArchiveFlags != ArchiveFlags || reader.ContentFlags != TextureContentFlags)
        {
            throw new InvalidDataException($"Written archive has flags 0x{reader.ArchiveFlags:X}/0x{reader.ContentFlags:X}, expected 0x{ArchiveFlags:X}/0x{TextureContentFlags:X}.");
        }

        List<PlannedFile> expected = layout.Folders.SelectMany(f => f.Files).ToList();
        if (reader.Entries.Count != expected.Count)
        {
            throw new InvalidDataException($"Written archive lists {reader.Entries.Count} files, expected {expected.Count}.");
        }

        for (int i = 0; i < expected.Count; i++)
        {
            if (!string.Equals(reader.Entries[i].Path, expected[i].Path, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Written archive entry {i} is '{reader.Entries[i].Path}', expected '{expected[i].Path}'.");
            }
        }

        if (reader.FindHashMismatches().Count > 0)
        {
            throw new InvalidDataException("Written archive has folder or file hashes that do not match their names.");
        }

        long archiveLength = new FileInfo(temporary).Length;
        foreach (BsaEntry entry in reader.Entries)
        {
            if (entry.Offset < layout.DataStart || entry.Offset + (long)entry.Size > archiveLength)
            {
                throw new InvalidDataException($"'{entry.Path}' data block [{entry.Offset}, {entry.Offset + (long)entry.Size}) is outside the data area of the written archive.");
            }
        }

        foreach (int index in SampleIndexes(expected.Count))
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] stored = reader.ReadFile(reader.Entries[index]);
            if (!await MatchesSourceAsync(stored, expected[index].Source.SourcePath, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException($"'{expected[index].Path}' read back from the written archive differs from its source '{expected[index].Source.SourcePath}'.");
            }
        }
    }

    /// <summary>
    /// Compares <paramref name="stored"/> with a source file by streaming the source in chunks.
    /// </summary>
    private static async Task<bool> MatchesSourceAsync(byte[] stored, string sourcePath, CancellationToken cancellationToken)
    {
        var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (source.ConfigureAwait(false))
        {
            if (source.Length != stored.Length)
            {
                return false;
            }

            byte[] chunk = new byte[Math.Min(CopyBufferSize, Math.Max(1, stored.Length))];
            int position = 0;
            while (position < stored.Length)
            {
                int read = await source.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (read == 0 || !chunk.AsSpan(0, read).SequenceEqual(stored.AsSpan(position, Math.Min(read, stored.Length - position))))
                {
                    return false;
                }

                position += read;
            }

            return true;
        }
    }

    /// <summary>
    /// Picks up to <see cref="ValidationSampleSize"/> indexes spread evenly over the archive, always including the first and last file.
    /// </summary>
    internal static IReadOnlyList<int> SampleIndexes(int count)
    {
        if (count <= ValidationSampleSize)
        {
            return Enumerable.Range(0, count).ToList();
        }

        return Enumerable.Range(0, ValidationSampleSize)
            .Select(i => (int)((long)i * (count - 1) / (ValidationSampleSize - 1)))
            .Distinct()
            .ToList();
    }

    private void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDeleteFailed(ex, path);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Writing archive {Archive}: {Files} files in {Folders} folders")]
    private partial void LogWriting(string archive, int files, int folders);

    [LoggerMessage(Level = LogLevel.Information, Message = "Wrote and validated archive {Archive}: {Files} files, {Bytes} bytes")]
    private partial void LogWritten(string archive, int files, long bytes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Archive write cancelled: {Archive}")]
    private partial void LogCancelled(string archive);

    [LoggerMessage(Level = LogLevel.Error, Message = "Archive write failed: {Archive}")]
    private partial void LogFailed(Exception exception, string archive);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete the partial archive {Path}")]
    private partial void LogDeleteFailed(Exception exception, string path);

    private sealed record Layout(IReadOnlyList<PlannedFolder> Folders, int FileCount, uint TotalFolderNameLength, uint TotalFileNameLength, long FolderBlocksStart, long DataStart);

    private sealed record PlannedFolder(string Name, ulong Hash, IReadOnlyList<PlannedFile> Files);

    private sealed class PlannedFile(string path, string name, ulong hash, ArchiveFile source)
    {
        public string Path { get; } = path;

        public string Name { get; } = name;

        public ulong Hash { get; } = hash;

        public ArchiveFile Source { get; } = source;

        public uint Offset { get; set; }

        public uint Size { get; set; }

        public bool Compressed { get; set; }
    }
}
