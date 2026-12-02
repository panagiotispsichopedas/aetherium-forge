using System.Buffers.Binary;
using AetheriumForge.Core.Imaging;
using AetheriumForge.Core.Textures;

namespace AetheriumForge.Core.Tests.Imaging;

/// <summary>RawDds chain I/O and the texconv arguments for mip-chain encode and decode (IMPLEMENTATION_GUIDE §9a Q3).</summary>
public sealed class MipChainDdsTests
{
    [Fact]
    public void WriteChain_ThenReadChain_RoundTripsEveryLevel()
    {
        // Arrange
        IReadOnlyList<RgbaImage> levels = MipChain.Build(ImagingTestData.Noise(16, 4), new MipChainOptions(TextureKind.Specular));

        // Act
        IReadOnlyList<RgbaImage> read = RawDds.ReadMipChain(RawDds.Write(levels, srgb: false));

        // Assert
        Assert.Equal(levels.Select(l => l.Pixels), read.Select(l => l.Pixels));
    }

    [Fact]
    public void WriteChain_Header_HasMipCountMipmapCapsAndDxgi()
    {
        // Arrange
        IReadOnlyList<RgbaImage> levels = MipChain.Build(ImagingTestData.Noise(8, 2), new MipChainOptions(TextureKind.Diffuse));

        // Act
        byte[] dds = RawDds.Write(levels, srgb: true);

        // Assert: mip count 4 @28, caps COMPLEX|TEXTURE|MIPMAP @108, DXGI 29 @128, and 8×2 + 4×1 + 2×1 + 1×1 texels of data.
        var header = (BinaryPrimitives.ReadInt32LittleEndian(dds.AsSpan(28)), BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(108)),
            BinaryPrimitives.ReadInt32LittleEndian(dds.AsSpan(128)), dds.Length);
        Assert.Equal((4, 0x401008u, 29, 148 + ((16 + 4 + 2 + 1) * 4)), header);
    }

    [Fact]
    public void WriteChain_WrongLevelSize_Throws()
    {
        // Act
        void Act() => RawDds.Write([new RgbaImage(8, 8), new RgbaImage(3, 4)], srgb: false);

        // Assert
        Assert.Throws<ArgumentException>(Act);
    }

    [Fact]
    public void BuildEncodeArguments_ChainLevelCount_AsksForExactlyThatManyLevels()
    {
        // Act
        IReadOnlyList<string> arguments = Texconv.BuildEncodeArguments("in.dds", "out", srgb: false, useGpu: false, gpuAdapter: null, mipLevels: 13);

        // Assert: an explicit count equal to the input's keeps the stored mips (texconv regenerates only on a mismatch).
        Assert.Equal(["-nologo", "-y", "-f", "BC7_UNORM", "-m", "13", "-dx10", "-nogpu", "-o", "out", "in.dds"], arguments);
    }

    [Fact]
    public void BuildDecodeArguments_SourceMipCount_KeepsStoredMips()
    {
        // Act
        IReadOnlyList<string> arguments = Texconv.BuildDecodeArguments("a.dds", "out", srgb: false, mipLevels: 11);

        // Assert
        Assert.Equal(["-nologo", "-y", "-ft", "dds", "-f", "R8G8B8A8_UNORM", "-dx10", "-m", "11", "-tu", "-o", "out", "a.dds"], arguments);
    }
}
