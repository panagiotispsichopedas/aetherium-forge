using System.Text;

namespace AetheriumForge.Core.Meshes;

/// <summary>
/// The parsed header of a Skyrim SE NIF (niftools <c>nif.xml</c>: <c>Header</c> and <c>BSStreamHeader</c>), plus the block offsets
/// derived from the block sizes and the root references from the footer.
/// </summary>
/// <param name="BlockTypes">Block type names, indexed by <see cref="BlockTypeIndices"/>.</param>
/// <param name="BlockTypeIndices">The type index of each block.</param>
/// <param name="BlockOffsets">Absolute offset of each block.</param>
/// <param name="BlockSizes">Size of each block in bytes.</param>
/// <param name="Strings">The header string table (block names and other <c>string</c> fields index into it).</param>
/// <param name="Roots">Root block references from the footer; block 0 when the footer is missing.</param>
/// <param name="IsLegacySkyrim">Whether this is a Skyrim LE NIF (BS version 83), accepted only by the texture pass.</param>
internal sealed record NifHeader(
    IReadOnlyList<string> BlockTypes,
    ushort[] BlockTypeIndices,
    int[] BlockOffsets,
    int[] BlockSizes,
    IReadOnlyList<string> Strings,
    IReadOnlyList<int> Roots,
    bool IsLegacySkyrim)
{
    /// <summary>The NIF file version of Skyrim and Skyrim SE: 20.2.0.7.</summary>
    public const uint SkyrimVersion = 0x14020007;

    /// <summary>The user version of Skyrim and Skyrim SE.</summary>
    public const uint SkyrimUserVersion = 12;

    /// <summary>The Bethesda stream version of Skyrim SE.</summary>
    public const uint SkyrimSeBsVersion = 100;

    /// <summary>The Bethesda stream version of the original Skyrim (LE).</summary>
    public const uint SkyrimLeBsVersion = 83;

    private const string Magic = "Gamebryo File Format, Version ";
    private const int MaxHeaderLine = 128;
    private const ushort BlockTypeIndexMask = 0x7FFF;

    /// <summary>Gets the number of blocks.</summary>
    public int BlockCount => BlockOffsets.Length;

    /// <summary>Gets the type name of a block.</summary>
    /// <param name="block">The block index.</param>
    /// <returns>The type name.</returns>
    public string TypeOf(int block) => BlockTypes[BlockTypeIndices[block]];

    /// <summary>Resolves a string-table index; -1 or out-of-range gives an empty string.</summary>
    /// <param name="index">The index.</param>
    /// <returns>The string.</returns>
    public string StringAt(int index) => index >= 0 && index < Strings.Count ? Strings[index] : string.Empty;

    /// <summary>Returns the bytes of one block.</summary>
    /// <param name="data">The whole NIF.</param>
    /// <param name="block">The block index.</param>
    /// <returns>The block bytes.</returns>
    public ReadOnlySpan<byte> BlockData(ReadOnlySpan<byte> data, int block) => data.Slice(BlockOffsets[block], BlockSizes[block]);

    /// <summary>
    /// Parses the header of a Skyrim SE NIF.
    /// </summary>
    /// <param name="data">The whole NIF, or a prefix of it that holds the whole header.</param>
    /// <param name="totalLength">
    /// The length of the whole NIF when <paramref name="data"/> is a prefix; -1 when it is the whole file; <see cref="long.MaxValue"/> when unknown.
    /// </param>
    /// <param name="allowLegacySkyrim">Also accept Skyrim LE headers (BS version 83); used by the texture pass, whose blocks are laid out the same.</param>
    /// <returns>The header.</returns>
    /// <exception cref="InvalidDataException">The data is not a NIF, is a Skyrim LE or other game's NIF, or the header is malformed or truncated.</exception>
    public static NifHeader Parse(ReadOnlySpan<byte> data, long totalLength = -1, bool allowLegacySkyrim = false)
    {
        var fileLength = totalLength < 0 ? data.Length : totalLength;
        var lineEnd = data[..Math.Min(data.Length, MaxHeaderLine)].IndexOf((byte)'\n');
        if (lineEnd < 0 || !Encoding.Latin1.GetString(data[..lineEnd]).StartsWith(Magic, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Not a NIF file (missing the 'Gamebryo File Format' header line).");
        }

        var reader = new NifSpanReader(data, lineEnd + 1);
        var version = reader.ReadUInt32();
        if (version != SkyrimVersion)
        {
            throw new InvalidDataException($"Unsupported NIF version 0x{version:X8}; only 20.2.0.7 (Skyrim SE) is supported.");
        }

        if (reader.ReadByte() != 1)
        {
            throw new InvalidDataException("Big-endian NIF files are not supported.");
        }

        var userVersion = reader.ReadUInt32();
        var blockCount = reader.ReadCount(6);
        var bsVersion = reader.ReadUInt32();
        var isLegacy = userVersion == SkyrimUserVersion && bsVersion == SkyrimLeBsVersion;
        if (isLegacy && !allowLegacySkyrim)
        {
            throw new InvalidDataException(
                $"Skyrim LE NIF (user version {userVersion}, BS version {bsVersion}) is not supported by the preview; only Skyrim SE meshes (BS version 100) are.");
        }

        if (!isLegacy && (userVersion != SkyrimUserVersion || bsVersion != SkyrimSeBsVersion))
        {
            throw new InvalidDataException($"Unsupported NIF (user version {userVersion}, BS version {bsVersion}); only Skyrim SE meshes (user version 12, BS version 100) are.");
        }

        _ = reader.ReadExportString(); // author
        _ = reader.ReadExportString(); // process script (BS version < 131)
        _ = reader.ReadExportString(); // export script

        var typeCount = reader.ReadUInt16();
        var types = new string[typeCount];
        for (var i = 0; i < types.Length; i++)
        {
            types[i] = reader.ReadSizedString();
        }

        var typeIndices = new ushort[blockCount];
        for (var i = 0; i < blockCount; i++)
        {
            typeIndices[i] = (ushort)(reader.ReadUInt16() & BlockTypeIndexMask);
            if (typeIndices[i] >= typeCount)
            {
                throw new InvalidDataException($"Block {i} has type index {typeIndices[i]} but only {typeCount} block types are declared.");
            }
        }

        var sizes = new int[blockCount];
        for (var i = 0; i < blockCount; i++)
        {
            var size = reader.ReadUInt32();
            if (size > int.MaxValue)
            {
                throw new InvalidDataException($"Block {i} declares an impossible size {size}.");
            }

            sizes[i] = (int)size;
        }

        var stringCount = reader.ReadCount(4);
        _ = reader.ReadUInt32(); // max string length
        var strings = new string[stringCount];
        for (var i = 0; i < strings.Length; i++)
        {
            strings[i] = reader.ReadSizedString();
        }

        reader.Skip(reader.ReadCount(4) * 4L); // groups

        var offsets = new int[blockCount];
        long position = reader.Position;
        for (var i = 0; i < blockCount; i++)
        {
            offsets[i] = (int)position;
            position += sizes[i];
            if (position > fileLength)
            {
                throw new InvalidDataException($"Block {i} ({types[typeIndices[i]]}) extends past the end of the file.");
            }
        }

        return new NifHeader(types, typeIndices, offsets, sizes, strings, ReadRoots(data, (int)Math.Min(position, data.Length), blockCount), isLegacy);
    }

    private static int[] ReadRoots(ReadOnlySpan<byte> data, int footerOffset, int blockCount)
    {
        if (data.Length - footerOffset >= 4)
        {
            var footer = new NifSpanReader(data, footerOffset);
            var count = footer.ReadUInt32();
            if (count > 0 && count <= (uint)(footer.Remaining / 4))
            {
                var roots = new List<int>((int)count);
                for (var i = 0; i < count; i++)
                {
                    var root = footer.ReadInt32();
                    if (root >= 0 && root < blockCount)
                    {
                        roots.Add(root);
                    }
                }

                if (roots.Count > 0)
                {
                    return [.. roots];
                }
            }
        }

        return blockCount > 0 ? [0] : [];
    }
}
