using System.Buffers.Binary;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetheriumForge.Core.Packaging;

/// <summary>
/// Writes the ESL-flagged, record-less ESP that makes the game load its archives (IMPLEMENTATION_GUIDE §7).
/// </summary>
/// <remarks>
/// The file holds a single TES4 record: a 24-byte record header (flags <see cref="LightMasterFlag"/>, internal version
/// <see cref="InternalVersion"/>) followed by the <c>HEDR</c>, <c>CNAM</c> and <c>SNAM</c> subrecords. Strings are stored as
/// zero-terminated Latin-1; characters outside Latin-1 become <c>?</c>.
/// </remarks>
public sealed partial class EslPluginWriter : IPluginWriter
{
    /// <summary>TES4 record flag that marks the plugin as light (ESL).</summary>
    public const uint LightMasterFlag = 0x200;

    /// <summary>Form version stored in the record header (Skyrim SE).</summary>
    public const ushort InternalVersion = 44;

    /// <summary>HEDR version; 1.70 loads on every SE/AE build (1.71 needs 1.6.1130 or later).</summary>
    public const float HeaderVersion = 1.70f;

    /// <summary>HEDR next object ID: the first form ID available to a light plugin.</summary>
    public const uint NextObjectId = 0x800;

    /// <summary>Size of a record header in bytes.</summary>
    public const int RecordHeaderSize = 24;

    private const int SubrecordHeaderSize = 6;
    private const int HedrSize = 12;

    private readonly ILogger<EslPluginWriter> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="EslPluginWriter"/> class.
    /// </summary>
    /// <param name="logger">Logger; <see langword="null"/> disables logging.</param>
    public EslPluginWriter(ILogger<EslPluginWriter>? logger = null) => _logger = logger ?? NullLogger<EslPluginWriter>.Instance;

    /// <inheritdoc/>
    /// <exception cref="ArgumentNullException"><paramref name="pluginPath"/> or <paramref name="header"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The author or description does not fit in a subrecord (65,534 bytes).</exception>
    public async Task WriteAsync(string pluginPath, PluginHeader header, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginPath);
        ArgumentNullException.ThrowIfNull(header);

        byte[] bytes = Build(header);
        string fullPath = Path.GetFullPath(pluginPath);
        string temporary = fullPath + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        try
        {
            // Write next to the destination and move into place, so a cancel or IO failure never leaves a truncated plugin.
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, fullPath, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }

        LogWritten(fullPath, bytes.Length);
    }

    /// <summary>
    /// Builds the plugin's bytes.
    /// </summary>
    /// <param name="header">Author and description.</param>
    /// <returns>The complete plugin file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="header"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The author or description does not fit in a subrecord.</exception>
    public static byte[] Build(PluginHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);

        byte[] author = ZeroTerminated(header.Author ?? string.Empty, nameof(header));
        byte[] description = ZeroTerminated(header.Description ?? string.Empty, nameof(header));
        int dataSize = SubrecordHeaderSize + HedrSize + SubrecordHeaderSize + author.Length + SubrecordHeaderSize + description.Length;

        byte[] buffer = new byte[RecordHeaderSize + dataSize];
        Span<byte> span = buffer;

        "TES4"u8.CopyTo(span);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)dataSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], LightMasterFlag);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], 0); // FormID
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 0); // Version control
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..], InternalVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..], 0); // Unknown

        int position = RecordHeaderSize;
        position = WriteSubrecordHeader(span, position, "HEDR"u8, HedrSize);
        BinaryPrimitives.WriteSingleLittleEndian(span[position..], HeaderVersion);
        BinaryPrimitives.WriteInt32LittleEndian(span[(position + 4)..], 0); // Number of records
        BinaryPrimitives.WriteUInt32LittleEndian(span[(position + 8)..], NextObjectId);
        position += HedrSize;

        position = WriteSubrecordHeader(span, position, "CNAM"u8, author.Length);
        author.CopyTo(span[position..]);
        position += author.Length;

        position = WriteSubrecordHeader(span, position, "SNAM"u8, description.Length);
        description.CopyTo(span[position..]);

        return buffer;
    }

    private static int WriteSubrecordHeader(Span<byte> span, int position, ReadOnlySpan<byte> type, int size)
    {
        type.CopyTo(span[position..]);
        BinaryPrimitives.WriteUInt16LittleEndian(span[(position + 4)..], (ushort)size);

        return position + SubrecordHeaderSize;
    }

    private static byte[] ZeroTerminated(string value, string parameterName)
    {
        byte[] bytes = new byte[Encoding.Latin1.GetByteCount(value) + 1];
        Encoding.Latin1.GetBytes(value, bytes);
        if (bytes.Length > ushort.MaxValue)
        {
            throw new ArgumentException($"A plugin string must be at most {ushort.MaxValue - 1} bytes; this one is {bytes.Length - 1}.", parameterName);
        }

        return bytes;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Wrote plugin {Plugin} ({Bytes} bytes)")]
    private partial void LogWritten(string plugin, int bytes);
}
