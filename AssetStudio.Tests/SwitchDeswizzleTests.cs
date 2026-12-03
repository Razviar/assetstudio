using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using AssetStudio;
using SixLabors.ImageSharp;
using Xunit;

namespace AssetStudio.Tests
{
    // Textures built for the Nintendo Switch are stored swizzled (block linear). The swizzle below is a port of
    // swizzle() from UnityPy's TextureSwizzler.py (itself based on nesrak1's AssetsTools.NET SwitchSwizzle.cs).
    // It is written on its own, not copied from the deswizzler under test: the gob layout comes from UnityPy's
    // bit formula instead of lookup tables, and the 16 byte texels are moved by plain loops. A texture is swizzled
    // here, deswizzled by Texture2DSwitchDeswizzler and the bytes must come back as they were.
    public class SwitchDeswizzleTests
    {
        private const int GobXTexelCount = 4;
        private const int GobYTexelCount = 8;
        private const int TexelByteSize = 16;

        // UnityPy: GOB_MAP = [(((v >> 3) & 0b10) | ((v >> 1) & 0b1), ((v >> 1) & 0b110) | (v & 0b1)) for v in range(TEXELS_IN_GOB)]
        private static readonly (int x, int y)[] GobMap = Enumerable.Range(0, GobXTexelCount * GobYTexelCount)
            .Select(v => (((v >> 3) & 0b10) | ((v >> 1) & 0b1), ((v >> 1) & 0b110) | (v & 0b1)))
            .ToArray();

        private static int CeilDivide(int a, int b) => (a + b - 1) / b;

        // UnityPy: get_padded_texture_size(width, height, block_width, block_height, texels_per_block)
        private static (int width, int height) PaddedTextureSize(int width, int height, int blockWidth, int blockHeight, int texelsPerBlock)
        {
            width = CeilDivide(width, blockWidth * GobXTexelCount) * blockWidth * GobXTexelCount;
            height = CeilDivide(height, blockHeight * GobYTexelCount * texelsPerBlock) * blockHeight * GobYTexelCount * texelsPerBlock;
            return (width, height);
        }

        // UnityPy: swizzle(data, width, height, block_width, block_height, texels_per_block)
        private static byte[] Swizzle(byte[] data, int width, int height, int blockWidth, int blockHeight, int texelsPerBlock)
        {
            var blockCountX = CeilDivide(width, blockWidth);
            var blockCountY = CeilDivide(height, blockHeight);
            var gobCountX = blockCountX / GobXTexelCount;
            var gobCountY = blockCountY / GobYTexelCount;
            var newData = new byte[data.Length];
            var dst = 0;

            for (var i = 0; i < gobCountY / texelsPerBlock; i++)
            {
                for (var j = 0; j < gobCountX; j++)
                {
                    var baseGobDstX = j * 4;
                    for (var k = 0; k < texelsPerBlock; k++)
                    {
                        var baseGobDstY = (i * texelsPerBlock + k) * GobYTexelCount;
                        foreach (var (gobX, gobY) in GobMap)
                        {
                            var srcOffset = ((baseGobDstY + gobY) * blockCountX + (baseGobDstX + gobX)) * TexelByteSize;
                            Array.Copy(data, srcOffset, newData, dst, TexelByteSize);
                            dst += TexelByteSize;
                        }
                    }
                }
            }
            return newData;
        }

        // The texel is what fits 16 bytes (UnityPy: TEXTURE_FORMAT_BLOCK_SIZE_MAP), the block is what the format really
        // compresses (1x1 pixels for the uncompressed ones), blockBytes is the size of one block.
        private record Layout(int TexelWidth, int TexelHeight, int BlockWidth, int BlockHeight, int BlockBytes);

        private static readonly Dictionary<TextureFormat, Layout> Layouts = new Dictionary<TextureFormat, Layout>
        {
            [TextureFormat.Alpha8] = new Layout(16, 1, 1, 1, 1),
            [TextureFormat.ARGB4444] = new Layout(8, 1, 1, 1, 2),
            [TextureFormat.RGBA32] = new Layout(4, 1, 1, 1, 4),
            [TextureFormat.RGB565] = new Layout(8, 1, 1, 1, 2),
            [TextureFormat.R8] = new Layout(16, 1, 1, 1, 1),
            [TextureFormat.DXT1] = new Layout(8, 4, 4, 4, 8),
            [TextureFormat.DXT5] = new Layout(4, 4, 4, 4, 16),
            [TextureFormat.BC4] = new Layout(8, 4, 4, 4, 8),
            [TextureFormat.BC7] = new Layout(4, 4, 4, 4, 16),
            [TextureFormat.ASTC_RGBA_4x4] = new Layout(4, 4, 4, 4, 16),
            [TextureFormat.ASTC_RGB_5x5] = new Layout(5, 5, 5, 5, 16),
            [TextureFormat.ASTC_RGBA_6x6] = new Layout(6, 6, 6, 6, 16),
            [TextureFormat.ASTC_RGBA_12x12] = new Layout(12, 12, 12, 12, 16),
        };

        private static readonly (int width, int height)[] Sizes =
        {
            (16, 8), (64, 64), (100, 37), (130, 70), (256, 16), (33, 129), (1, 1), (512, 300),
        };

        public static IEnumerable<object[]> RoundTripCases()
        {
            foreach (var format in Layouts.Keys)
            {
                foreach (var (width, height) in Sizes)
                {
                    foreach (var gobsPerBlock in new[] { 1, 2, 4, 8, 16 })
                    {
                        yield return new object[] { format, width, height, gobsPerBlock };
                    }
                }
            }
        }

        // A texture of the given format as the game stores it for the Switch: the real image padded to the padded
        // texture size (the padding is zero), then swizzled. image holds the rows of the real image right behind
        // each other, the way a plain texture of that format has them.
        private static byte[] SwizzleImage(byte[] image, TextureFormat format, int width, int height, int gobsPerBlock)
        {
            var layout = Layouts[format];
            var rowBytes = CeilDivide(width, layout.BlockWidth) * layout.BlockBytes;
            var rowCount = CeilDivide(height, layout.BlockHeight);
            Assert.Equal(rowBytes * rowCount, image.Length);

            var (paddedWidth, paddedHeight) = PaddedTextureSize(width, height, layout.TexelWidth, layout.TexelHeight, gobsPerBlock);
            var paddedRowBytes = paddedWidth / layout.TexelWidth * TexelByteSize;
            var paddedRowCount = paddedHeight / layout.TexelHeight;
            var padded = new byte[paddedRowBytes * paddedRowCount];
            for (var y = 0; y < rowCount; y++)
            {
                Array.Copy(image, y * rowBytes, padded, y * paddedRowBytes, rowBytes);
            }

            return Swizzle(padded, paddedWidth, paddedHeight, layout.TexelWidth, layout.TexelHeight, gobsPerBlock);
        }

        // a random image with its swizzled data
        private static (byte[] swizzled, byte[] expected) MakeSwizzled(TextureFormat format, int width, int height, int gobsPerBlock)
        {
            var layout = Layouts[format];
            var random = new Random((int)format * 1000003 + width * 7919 + height * 104729 + gobsPerBlock);

            var expected = new byte[CeilDivide(width, layout.BlockWidth) * layout.BlockBytes * CeilDivide(height, layout.BlockHeight)];
            random.NextBytes(expected);
            return (SwizzleImage(expected, format, width, height, gobsPerBlock), expected);
        }

        [Theory]
        [MemberData(nameof(RoundTripCases))]
        public void DeswizzleReturnsTheOriginalBytes(TextureFormat format, int width, int height, int gobsPerBlock)
        {
            var layout = Layouts[format];
            var (swizzled, expected) = MakeSwizzled(format, width, height, gobsPerBlock);

            Assert.True(Texture2DSwitchDeswizzler.TryGetTextureFormatBlockSize(format, out var blockSize));
            Assert.Equal(new Size(layout.TexelWidth, layout.TexelHeight), blockSize);

            var data = (byte[])swizzled.Clone();
            Assert.True(Texture2DSwitchDeswizzler.Unswizzle(data, new Size(width, height), blockSize, gobsPerBlock));

            // the real image comes first, with rows right behind each other; after it only zeros are left
            Assert.True(expected.AsSpan().SequenceEqual(data.AsSpan(0, expected.Length)),
                $"{format} {width}x{height}, {gobsPerBlock} gobs per block: deswizzled bytes differ from the original");
            Assert.True(data.AsSpan(expected.Length).IndexOfAnyExcept((byte)0) < 0,
                $"{format} {width}x{height}, {gobsPerBlock} gobs per block: bytes after the image are not cleared");
        }

        [Fact]
        public void SwizzleActuallyMovesTheData()
        {
            // guards the round trip above: the reference swizzle must not be the identity
            var (swizzled, expected) = MakeSwizzled(TextureFormat.RGBA32, 64, 64, 2);
            Assert.False(expected.AsSpan().SequenceEqual(swizzled.AsSpan(0, expected.Length)));
        }

        [Fact]
        public void DeswizzleOfDataShorterThanThePaddedTextureFailsAndKeepsTheData()
        {
            var (swizzled, _) = MakeSwizzled(TextureFormat.DXT1, 100, 37, 2);
            var data = swizzled.AsSpan(0, swizzled.Length - 1).ToArray();
            var copy = (byte[])data.Clone();

            Assert.False(Texture2DSwitchDeswizzler.Unswizzle(data, new Size(100, 37), new Size(8, 4), 2));
            Assert.Equal(copy, data);
        }

        [Fact]
        public void FormatsWithoutAKnownLayoutAreReported()
        {
            Assert.False(Texture2DSwitchDeswizzler.TryGetTextureFormatBlockSize(TextureFormat.DXT1Crunched, out _));
            Assert.False(Texture2DSwitchDeswizzler.TryGetTextureFormatBlockSize(TextureFormat.RGB24, out _));
        }

        private static Texture2D MakeTexture(int width, int height, TextureFormat format, BuildTarget platform, byte[] platformBlob, byte[] imageData)
        {
            // the real constructor reads an object out of a serialized file, here only what the converter looks at is set
            var texture = (Texture2D)RuntimeHelpers.GetUninitializedObject(typeof(Texture2D));
            texture.m_Name = "test";
            texture.m_Width = width;
            texture.m_Height = height;
            texture.m_TextureFormat = format;
            texture.version = new[] { 2022, 3, 0, 1 };
            texture.platform = platform;
            texture.m_PlatformBlob = platformBlob;
            texture.image_data = new ResourceReader(new BinaryReader(new MemoryStream(imageData)), 0, imageData.Length);
            return texture;
        }

        // m_PlatformBlob of a Switch texture, the third int is log2 of the block height in gobs
        private static byte[] PlatformBlob(int gobsPerBlock)
        {
            var blob = new byte[12];
            BitConverter.GetBytes(1).CopyTo(blob, 0);
            BitConverter.GetBytes(2).CopyTo(blob, 4);
            BitConverter.GetBytes(Convert.ToInt32(Math.Log2(gobsPerBlock))).CopyTo(blob, 8);
            return blob;
        }

        // what the converter makes of RGBA32 data: B, G, R, A
        private static byte[] Bgra(byte[] rgba)
        {
            var bgra = new byte[rgba.Length];
            for (var i = 0; i < rgba.Length; i += 4)
            {
                bgra[i] = rgba[i + 2];
                bgra[i + 1] = rgba[i + 1];
                bgra[i + 2] = rgba[i];
                bgra[i + 3] = rgba[i + 3];
            }
            return bgra;
        }

        [Theory]
        [InlineData(100, 37, 1)]
        [InlineData(100, 37, 2)]
        [InlineData(130, 70, 4)]
        [InlineData(64, 64, 16)]
        [InlineData(33, 129, 8)]
        public void ConverterDeswizzlesSwitchTexturesAndCropsThemToTheRealSize(int width, int height, int gobsPerBlock)
        {
            var (swizzled, expected) = MakeSwizzled(TextureFormat.RGBA32, width, height, gobsPerBlock);
            var texture = MakeTexture(width, height, TextureFormat.RGBA32, BuildTarget.Switch, PlatformBlob(gobsPerBlock), swizzled);

            var output = new byte[width * height * 4];
            Assert.True(new Texture2DConverter(texture).DecodeTexture2D(output));
            Assert.Equal(Bgra(expected), output);
        }

        [Fact]
        public void ConverterTreatsSwitchRgb24AsSwizzledRgba32()
        {
            var (_, expected) = MakeSwizzled(TextureFormat.RGBA32, 100, 37, 2);
            for (var i = 3; i < expected.Length; i += 4)
            {
                expected[i] = 255;
            }
            var swizzled = SwizzleImage(expected, TextureFormat.RGBA32, 100, 37, 2);

            var texture = MakeTexture(100, 37, TextureFormat.RGB24, BuildTarget.Switch, PlatformBlob(2), swizzled);
            var output = new byte[100 * 37 * 4];
            Assert.True(new Texture2DConverter(texture).DecodeTexture2D(output));
            Assert.Equal(Bgra(expected), output);
        }

        [Fact]
        public void ConverterReturnsFalseWhenTheSwitchDataIsTooShort()
        {
            var (swizzled, _) = MakeSwizzled(TextureFormat.RGBA32, 100, 37, 2);
            var texture = MakeTexture(100, 37, TextureFormat.RGBA32, BuildTarget.Switch, PlatformBlob(2), swizzled.AsSpan(0, 100 * 37 * 4).ToArray());

            Assert.False(new Texture2DConverter(texture).DecodeTexture2D(new byte[100 * 37 * 4]));
        }

        [Fact]
        public void ConverterLeavesOtherTexturesAlone()
        {
            var width = 100;
            var height = 37;
            var plain = new byte[width * height * 4];
            new Random(7).NextBytes(plain);
            var blob = PlatformBlob(2);

            // not a Switch texture, even with a platform blob: the data is used as it is
            var windows = MakeTexture(width, height, TextureFormat.RGBA32, BuildTarget.StandaloneWindows64, blob, plain);
            var output = new byte[plain.Length];
            Assert.True(new Texture2DConverter(windows).DecodeTexture2D(output));
            Assert.Equal(Bgra(plain), output);

            // a Switch texture without a platform blob (or with one that is too short): used as it is as well
            foreach (var shortBlob in new[] { null, Array.Empty<byte>(), new byte[11] })
            {
                var noBlob = MakeTexture(width, height, TextureFormat.RGBA32, BuildTarget.Switch, shortBlob, plain);
                output = new byte[plain.Length];
                Assert.True(new Texture2DConverter(noBlob).DecodeTexture2D(output));
                Assert.Equal(Bgra(plain), output);
            }
        }
    }
}
