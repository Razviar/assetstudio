using System.IO;
using AssetStudio;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace AssetStudio.Tests
{
    public class ImageExtensionsTests
    {
        // A texture whose alpha is a mask for a shader: colour under alpha 0 on the left, an opaque pixel on the right
        private static Image<Bgra32> MaskedTexture()
        {
            var image = new Image<Bgra32>(2, 1);
            image[0, 0] = new Bgra32(200, 100, 50, 0);
            image[1, 0] = new Bgra32(10, 20, 30, 255);
            return image;
        }

        private static byte[] Write(ImageFormat format, bool dropAlpha)
        {
            using var image = MaskedTexture();
            using var stream = new MemoryStream();
            image.WriteToStream(stream, format, dropAlpha);
            return stream.ToArray();
        }

        [Fact]
        public void PngKeepsAlphaByDefault()
        {
            using var image = Image.Load<Rgba32>(Write(ImageFormat.Png, false));
            Assert.Equal(new Rgba32(200, 100, 50, 0), image[0, 0]);
            Assert.Equal(new Rgba32(10, 20, 30, 255), image[1, 0]);
        }

        [Fact]
        public void DropAlphaWritesAnRgbPngWithTheColourUnderAlphaZero()
        {
            var bytes = Write(ImageFormat.Png, true);
            using (var image = Image.Load(bytes))
            {
                Assert.Equal(PngColorType.Rgb, image.Metadata.GetPngMetadata().ColorType);
            }
            using (var image = Image.Load<Rgba32>(bytes))
            {
                Assert.Equal(new Rgba32(200, 100, 50, 255), image[0, 0]);
                Assert.Equal(new Rgba32(10, 20, 30, 255), image[1, 0]);
            }
        }

        [Theory]
        [InlineData(ImageFormat.Bmp)]
        [InlineData(ImageFormat.Tga)]
        public void DropAlphaWritesOpaqueBmpAndTga(ImageFormat format)
        {
            using var image = Image.Load<Rgba32>(Write(format, true));
            Assert.Equal(new Rgba32(200, 100, 50, 255), image[0, 0]);
            Assert.Equal(new Rgba32(10, 20, 30, 255), image[1, 0]);
        }

        [Fact]
        public void WebpIsLosslessAndKeepsTheColourUnderAlphaZero()
        {
            var bytes = Write(ImageFormat.Webp, false);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.Equal("WEBP", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
            using var image = Image.Load<Rgba32>(bytes);
            Assert.Equal(new Rgba32(200, 100, 50, 0), image[0, 0]);
            Assert.Equal(new Rgba32(10, 20, 30, 255), image[1, 0]);
        }

        [Fact]
        public void DropAlphaWritesAnOpaqueWebp()
        {
            using var image = Image.Load<Rgba32>(Write(ImageFormat.Webp, true));
            Assert.Equal(new Rgba32(200, 100, 50, 255), image[0, 0]);
            Assert.Equal(new Rgba32(10, 20, 30, 255), image[1, 0]);
        }

        [Fact]
        public void ModelTexturesStayPngWhenWebpIsChosen()
        {
            Assert.Equal(ImageFormat.Png, new ModelConverter.Options { imageFormat = ImageFormat.Webp }.TextureFormat);
            Assert.Equal(ImageFormat.Tga, new ModelConverter.Options { imageFormat = ImageFormat.Tga }.TextureFormat);
        }

        [Fact]
        public void JpegIsTheSameEitherWay()
        {
            Assert.Equal(Write(ImageFormat.Jpeg, false), Write(ImageFormat.Jpeg, true));
        }
    }
}
