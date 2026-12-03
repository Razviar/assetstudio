using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace AssetStudio.Tests
{
    public class TextureFormatTests
    {
        private static readonly int[] Unity2022 = { 2022, 3, 0, 1 };
        private static readonly int[] Unity2018 = { 2018, 4, 0, 1 };
        private static readonly int[] Unity2017 = { 2017, 4, 30, 1 };
        private static readonly int[] Stripped = { 0, 0, 0, 0 };

        // Unity's values (UnityEngine.TextureFormat; UnityPy uses the same)
        [Theory]
        [InlineData(TextureFormat.R16, 9)]
        [InlineData(TextureFormat.ETC2_RGBA8Crunched, 65)]
        [InlineData(TextureFormat.ASTC_HDR_4x4, 66)]
        [InlineData(TextureFormat.ASTC_HDR_12x12, 71)]
        [InlineData(TextureFormat.RG32, 72)]
        [InlineData(TextureFormat.RGB48, 73)]
        [InlineData(TextureFormat.RGBA64, 74)]
        [InlineData(TextureFormat.R8_SIGNED, 75)]
        [InlineData(TextureFormat.R16_SIGNED, 79)]
        [InlineData(TextureFormat.RGBA64_SIGNED, 82)]
        public void EnumValues_AreUnitys(TextureFormat format, int value)
        {
            Assert.Equal(value, (int)format);
        }

        [Theory]
        [InlineData(66, TextureFormat.ASTC_HDR_4x4)]
        [InlineData(72, TextureFormat.RG32)]
        [InlineData(74, TextureFormat.RGBA64)]
        [InlineData(75, TextureFormat.R8_SIGNED)]
        [InlineData(82, TextureFormat.RGBA64_SIGNED)]
        [InlineData(9, TextureFormat.R16)]
        [InlineData(65, TextureFormat.ETC2_RGBA8Crunched)]
        public void ModernFiles_UseUnitysNumbers(int value, TextureFormat expected)
        {
            Assert.Equal(expected, Texture2D.ReadTextureFormat(value, Unity2022, GameType.Normal));
            // a version stripped to 0.0.0 is a modern build too (Marvel Snap)
            Assert.Equal(expected, Texture2D.ReadTextureFormat(value, Stripped, GameType.Normal));
        }

        [Theory]
        [InlineData(66, TextureFormat.R16)]
        [InlineData(67, TextureFormat.ASTC_HDR_4x4)]
        [InlineData(73, TextureFormat.RG32)]
        [InlineData(75, TextureFormat.RGBA64)]
        [InlineData(65, TextureFormat.ETC2_RGBA8Crunched)]
        [InlineData(76, TextureFormat.RG16_SIGNED)]
        public void MihoyoGames_KeepTheForksOldNumbers(int value, TextureFormat expected)
        {
            Assert.Equal(expected, Texture2D.ReadTextureFormat(value, Unity2017, GameType.GI));
            Assert.Equal(expected, Texture2D.ReadTextureFormat(value, Unity2022, GameType.SR));
            Assert.Equal(expected, Texture2D.ReadTextureFormat(value, Unity2022, GameType.ZZZ_CB1));
        }

        [Fact]
        public void PreUnity2019Files_ReadFormat66AsR16()
        {
            // Unity 2018 and older have no format 66; the forks this code comes from decoded it as R16
            Assert.Equal(TextureFormat.R16, Texture2D.ReadTextureFormat(66, Unity2018, GameType.Normal));
        }

        private static Texture2D MakeTexture(int width, int height, TextureFormat format, byte[] imageData)
        {
            // the real constructor reads an object out of a serialized file, here only what the converter looks at is set
            var texture = (Texture2D)RuntimeHelpers.GetUninitializedObject(typeof(Texture2D));
            texture.m_Name = "test";
            texture.m_Width = width;
            texture.m_Height = height;
            texture.m_TextureFormat = format;
            texture.version = Unity2022;
            texture.platform = BuildTarget.StandaloneWindows64;
            texture.image_data = new ResourceReader(new BinaryReader(new MemoryStream(imageData)), 0, imageData.Length);
            return texture;
        }

        // the converter writes B, G, R, A
        private static byte[] Decode(TextureFormat format, int width, int height, byte[] data)
        {
            var output = new byte[width * height * 4];
            Assert.True(new Texture2DConverter(MakeTexture(width, height, format, data)).DecodeTexture2D(output));
            return output;
        }

        private static byte[] U16(params ushort[] values)
        {
            var bytes = new byte[values.Length * 2];
            for (var i = 0; i < values.Length; i++)
            {
                BitConverter.GetBytes(values[i]).CopyTo(bytes, i * 2);
            }
            return bytes;
        }

        private static byte[] S16(params short[] values)
        {
            var bytes = new byte[values.Length * 2];
            for (var i = 0; i < values.Length; i++)
            {
                BitConverter.GetBytes(values[i]).CopyTo(bytes, i * 2);
            }
            return bytes;
        }

        [Fact]
        public void Decodes_RG32_RGB48_RGBA64()
        {
            Assert.Equal(new byte[] { 0, 128, 255, 255 }, Decode(TextureFormat.RG32, 1, 1, U16(0xffff, 0x8080)));
            Assert.Equal(new byte[] { 0, 128, 255, 255 }, Decode(TextureFormat.RGB48, 1, 1, U16(0xffff, 0x8080, 0)));
            Assert.Equal(new byte[] { 0, 128, 255, 64 }, Decode(TextureFormat.RGBA64, 1, 1, U16(0xffff, 0x8080, 0, 0x4040)));
        }

        [Fact]
        public void Decodes_8BitSignedFormats()
        {
            // -128 -> 0, 0 -> 128, 127 -> 255
            Assert.Equal(new byte[] { 0, 0, 0, 255, 0, 0, 128, 255, 0, 0, 255, 255 },
                Decode(TextureFormat.R8_SIGNED, 3, 1, new byte[] { 0x80, 0x00, 0x7f }));
            Assert.Equal(new byte[] { 0, 255, 0, 255 }, Decode(TextureFormat.RG16_SIGNED, 1, 1, new byte[] { 0x80, 0x7f }));
            Assert.Equal(new byte[] { 128, 255, 0, 255 }, Decode(TextureFormat.RGB24_SIGNED, 1, 1, new byte[] { 0x80, 0x7f, 0x00 }));
            Assert.Equal(new byte[] { 128, 255, 0, 64 }, Decode(TextureFormat.RGBA32_SIGNED, 1, 1, new byte[] { 0x80, 0x7f, 0x00, 0xc0 }));
        }

        [Fact]
        public void Decodes_16BitSignedFormats()
        {
            Assert.Equal(new byte[] { 0, 0, 0, 255, 0, 0, 128, 255, 0, 0, 255, 255 },
                Decode(TextureFormat.R16_SIGNED, 3, 1, S16(short.MinValue, 0, short.MaxValue)));
            Assert.Equal(new byte[] { 0, 255, 0, 255 }, Decode(TextureFormat.RG32_SIGNED, 1, 1, S16(short.MinValue, short.MaxValue)));
            Assert.Equal(new byte[] { 128, 255, 0, 255 }, Decode(TextureFormat.RGB48_SIGNED, 1, 1, S16(short.MinValue, short.MaxValue, 0)));
            Assert.Equal(new byte[] { 128, 255, 0, 64 }, Decode(TextureFormat.RGBA64_SIGNED, 1, 1, S16(short.MinValue, short.MaxValue, 0, -16384)));
        }
    }
}
