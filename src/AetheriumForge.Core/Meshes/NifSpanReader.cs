using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace AetheriumForge.Core.Meshes;

/// <summary>
/// A bounds-checked little-endian cursor over NIF bytes. Every overrun throws <see cref="InvalidDataException"/>.
/// </summary>
internal ref struct NifSpanReader
{
    private readonly ReadOnlySpan<byte> _data;

    /// <summary>Initializes a new instance of the <see cref="NifSpanReader"/> struct.</summary>
    /// <param name="data">The bytes to read.</param>
    /// <param name="position">The start position.</param>
    public NifSpanReader(ReadOnlySpan<byte> data, int position = 0)
    {
        _data = data;
        Position = position;
    }

    /// <summary>Gets or sets the current position.</summary>
    public int Position { get; set; }

    /// <summary>Gets the number of bytes left.</summary>
    public readonly int Remaining => _data.Length - Position;

    /// <summary>Reads one byte.</summary>
    /// <returns>The value.</returns>
    public byte ReadByte() => Take(1)[0];

    /// <summary>Reads a 16-bit unsigned integer.</summary>
    /// <returns>The value.</returns>
    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

    /// <summary>Reads a 32-bit signed integer (block references, string indices).</summary>
    /// <returns>The value.</returns>
    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

    /// <summary>Reads a 32-bit unsigned integer.</summary>
    /// <returns>The value.</returns>
    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    /// <summary>Reads a 64-bit unsigned integer.</summary>
    /// <returns>The value.</returns>
    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

    /// <summary>Reads a 32-bit float.</summary>
    /// <returns>The value.</returns>
    public float ReadSingle() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));

    /// <summary>Reads three floats.</summary>
    /// <returns>The vector.</returns>
    public Vector3 ReadVector3() => new(ReadSingle(), ReadSingle(), ReadSingle());

    /// <summary>Skips bytes.</summary>
    /// <param name="count">How many bytes to skip.</param>
    public void Skip(long count)
    {
        if (count < 0 || count > Remaining)
        {
            throw NifTruncation.Create($"Cannot skip {count} bytes at offset {Position}; only {Remaining} remain.");
        }

        Position += (int)count;
    }

    /// <summary>Skips a list of 32-bit references preceded by its 32-bit count.</summary>
    public void SkipRefList() => Skip(ReadCount(4) * 4L);

    /// <summary>Reads a list of 32-bit references preceded by its 32-bit count.</summary>
    /// <returns>The references.</returns>
    public int[] ReadRefList()
    {
        var count = ReadCount(4);
        var refs = new int[count];
        for (var i = 0; i < refs.Length; i++)
        {
            refs[i] = ReadInt32();
        }

        return refs;
    }

    /// <summary>Reads a 32-bit element count and checks that that many elements of <paramref name="elementSize"/> bytes can still fit.</summary>
    /// <param name="elementSize">The minimum size of one element in bytes.</param>
    /// <returns>The count.</returns>
    public int ReadCount(int elementSize)
    {
        var count = ReadUInt32();
        if (count > (uint)Math.Max(0, Remaining) / (uint)Math.Max(1, elementSize))
        {
            throw NifTruncation.Create($"Count {count} at offset {Position - 4} exceeds the remaining {Remaining} bytes.");
        }

        return (int)count;
    }

    /// <summary>Reads a <c>SizedString</c>: a 32-bit length followed by that many Latin-1 characters.</summary>
    /// <returns>The string, without trailing NULs.</returns>
    public string ReadSizedString()
    {
        var length = ReadCount(1);
        return Encoding.Latin1.GetString(Take(length)).TrimEnd('\0');
    }

    /// <summary>Reads an <c>ExportString</c>: an 8-bit length (NUL included) followed by the characters.</summary>
    /// <returns>The string, without trailing NULs.</returns>
    public string ReadExportString()
    {
        var length = ReadByte();
        return Encoding.Latin1.GetString(Take(length)).TrimEnd('\0');
    }

    /// <summary>Returns the next <paramref name="count"/> bytes and advances past them.</summary>
    /// <param name="count">The number of bytes.</param>
    /// <returns>The bytes.</returns>
    public ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > Remaining)
        {
            throw NifTruncation.Create($"Unexpected end of NIF data at offset {Position} (needed {count} bytes, {Remaining} remain).");
        }

        var slice = _data.Slice(Position, count);
        Position += count;
        return slice;
    }
}

/// <summary>
/// Creates and recognises the <see cref="InvalidDataException"/> thrown when NIF data ends before a field: the file is truncated, or only a
/// prefix of it was read.
/// </summary>
internal static class NifTruncation
{
    private const string Key = "AetheriumForge.NifTruncated";

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <returns>An <see cref="InvalidDataException"/> marked as a truncation.</returns>
    public static InvalidDataException Create(string message)
    {
        var exception = new InvalidDataException(message);
        exception.Data[Key] = true;
        return exception;
    }

    /// <summary>Returns whether an exception is a truncation.</summary>
    /// <param name="exception">The exception.</param>
    /// <returns><see langword="true"/> when it came from <see cref="Create"/>.</returns>
    public static bool IsTruncation(InvalidDataException exception) => exception.Data.Contains(Key);
}