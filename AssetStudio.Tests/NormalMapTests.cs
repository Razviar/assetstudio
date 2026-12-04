using System;
using System.IO;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace AssetStudio.Tests
{
    public class NormalMapTests
    {
        // Unity's TextureUsageMode.NormalmapDXT5nm
        private const int NormalmapDXT5nm = 3;

        private static Texture2D MakeTexture(int width, int height, TextureFormat format, byte[] imageData, int usageMode)
        {
            // the real constructor reads an object out of a serialized file, here only what the converter looks at is set
            var texture = (Texture2D)RuntimeHelpers.GetUninitializedObject(typeof(Texture2D));
            texture.m_Name = "normal";
            texture.m_Width = width;
            texture.m_Height = height;
            texture.m_TextureFormat = format;
            texture.m_LightmapFormat = usageMode;
            texture.version = new[] { 2022, 3, 0, 1 };
            texture.platform = BuildTarget.StandaloneWindows64;
            texture.image_data = new ResourceReader(new BinaryReader(new MemoryStream(imageData)), 0, imageData.Length);
            return texture;
        }

        private static byte[] Pixels(Image<Bgra32> image)
        {
            var bytes = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(bytes);
            return bytes;
        }

        private static byte[] Convert(Texture2D texture, bool unpack)
        {
            using var image = texture.ConvertToImage(false, unpack);
            Assert.NotNull(image);
            return Pixels(image);
        }

        // BGRA in, BGRA out, worked out by hand: x = red * alpha, y = green, blue = (sqrt(1 - x² - y²) + 1) / 2
        [Theory]
        // DXT5nm, flat normal: x in alpha, red at 1
        [InlineData(new byte[] { 255, 128, 255, 128 }, new byte[] { 255, 128, 128, 255 })]
        // DXT5nm, x 200, y 90: z = sqrt(255² - 145² - 75²) = 195.9, blue (195.9 + 255) / 2 = 225.4
        [InlineData(new byte[] { 255, 90, 255, 200 }, new byte[] { 225, 90, 200, 255 })]
        // BC5, the same normal with x in red and alpha at 1
        [InlineData(new byte[] { 0, 90, 200, 255 }, new byte[] { 225, 90, 200, 255 })]
        // x and y outside the unit circle: z is 0, blue the middle
        [InlineData(new byte[] { 0, 255, 255, 255 }, new byte[] { 128, 255, 255, 255 })]
        [InlineData(new byte[] { 255, 128, 255, 0 }, new byte[] { 128, 128, 0, 255 })]
        public void UnpackNormalMap_RebuildsBlueFromXAndY(byte[] packed, byte[] expected)
        {
            var pixel = (byte[])packed.Clone();
            Texture2DExtensions.UnpackNormalMap(pixel);
            Assert.Equal(expected, pixel);
        }

        [Fact]
        public void DXT5nmNormalMap_ComesOutUnpackedWithTheOptionOn()
        {
            // RGBA32 stored the DXT5nm way: (1, y, 1, x)
            var texture = MakeTexture(2, 1, TextureFormat.RGBA32, new byte[] { 255, 90, 255, 200, 255, 128, 255, 128 }, NormalmapDXT5nm);
            Assert.True(texture.IsPackedNormalMap());
            Assert.Equal(new byte[] { 225, 90, 200, 255, 255, 128, 128, 255 }, Convert(texture, true));
        }

        [Fact]
        public void DXT5CompressedNormalMap_ComesOutUnpacked()
        {
            // one DXT5 block, every pixel the same: alpha block with both endpoints 200, colour block with both
            // endpoints RGB565 (31, 32, 31), which decodes to (255, 130, 255)
            var color = (ushort)((31 << 11) | (32 << 5) | 31);
            var block = new byte[16];
            block[0] = 200;
            block[1] = 200;
            BitConverter.GetBytes(color).CopyTo(block, 8);
            BitConverter.GetBytes(color).CopyTo(block, 10);
            var texture = MakeTexture(4, 4, TextureFormat.DXT5, block, NormalmapDXT5nm);
            // x 200, y 130: z = sqrt(255² - 145² - 5²) = 209.7, blue 232.4
            var pixels = Convert(texture, true);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                Assert.Equal(new byte[] { 232, 130, 200, 255 }, pixels[i..(i + 4)]);
            }
        }

        [Fact]
        public void BC5NormalMap_ComesOutUnpacked()
        {
            // one BC5 block: a BC4 block for red and one for green, each with both endpoints equal and every index 0
            var block = new byte[16];
            block[0] = 200;
            block[1] = 200;
            block[8] = 90;
            block[9] = 90;
            var texture = MakeTexture(4, 4, TextureFormat.BC5, block, NormalmapDXT5nm);
            var raw = Convert(texture, false);
            Assert.Equal(new byte[] { 0, 90, 200, 255 }, raw[0..4]);
            var pixels = Convert(texture, true);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                Assert.Equal(new byte[] { 225, 90, 200, 255 }, pixels[i..(i + 4)]);
            }
        }

        [Fact]
        public void NormalMap_IsTheSameAsBeforeWithTheOptionOff()
        {
            var data = new byte[] { 255, 90, 255, 200, 255, 128, 255, 128 };
            var texture = MakeTexture(2, 1, TextureFormat.RGBA32, data, NormalmapDXT5nm);
            Assert.Equal(new byte[] { 255, 90, 255, 200, 255, 128, 255, 128 }, Convert(texture, false));
            using var byDefault = texture.ConvertToImage(false);
            Assert.Equal(Convert(texture, false), Pixels(byDefault));
        }

        [Fact]
        public void UsageMode_StaysOutOfTheJsonExport()
        {
            // the JSON export serializes the Texture2D object itself; it must write the same fields as before
            var field = typeof(Texture2D).GetField(nameof(Texture2D.m_LightmapFormat));
            Assert.True(field.IsDefined(typeof(Newtonsoft.Json.JsonIgnoreAttribute), false));
        }

        [Theory]
        [InlineData(0)] // Default
        [InlineData(4)] // NormalmapPlain: already x, y, z
        public void TextureThatIsNotAPackedNormalMap_IsTheSameWithTheOptionOn(int usageMode)
        {
            var data = new byte[] { 255, 90, 255, 200, 12, 34, 56, 78 };
            var texture = MakeTexture(2, 1, TextureFormat.RGBA32, data, usageMode);
            Assert.False(texture.IsPackedNormalMap());
            Assert.Equal(Convert(texture, false), Convert(texture, true));
        }
    }
}
