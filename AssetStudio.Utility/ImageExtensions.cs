using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tga;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using System.IO;
using System.Runtime.InteropServices;

namespace AssetStudio
{
    public static class ImageExtensions
    {
        // dropAlpha writes the colour channels only, every pixel opaque. It is for textures whose alpha is a mask
        // for a shader rather than transparency: the colour stored under alpha 0 then shows, as it does in a Jpeg
        // (which has no alpha), without the Jpeg's loss. A Jpeg is written the same either way.
        public static void WriteToStream(this Image image, Stream stream, ImageFormat imageFormat, bool dropAlpha = false)
        {
            if (dropAlpha && imageFormat != ImageFormat.Jpeg)
            {
                using var opaque = image.CloneAs<Rgb24>();
                WriteOpaque(opaque, stream, imageFormat);
                return;
            }
            switch (imageFormat)
            {
                case ImageFormat.Jpeg:
                    image.SaveAsJpeg(stream);
                    break;
                case ImageFormat.Png:
                    image.SaveAsPng(stream);
                    break;
                case ImageFormat.Bmp:
                    image.Save(stream, new BmpEncoder
                    {
                        BitsPerPixel = BmpBitsPerPixel.Pixel32,
                        SupportTransparency = true
                    });
                    break;
                case ImageFormat.Tga:
                    image.Save(stream, new TgaEncoder
                    {
                        BitsPerPixel = TgaBitsPerPixel.Pixel32,
                        Compression = TgaCompression.None
                    });
                    break;
                case ImageFormat.Webp:
                    image.Save(stream, WebpLossless);
                    break;
            }
        }

        // Lossless, so a WebP holds the same pixels as the PNG would
        private static readonly WebpEncoder WebpLossless = new WebpEncoder { FileFormat = WebpFileFormatType.Lossless };

        private static void WriteOpaque(Image<Rgb24> image, Stream stream, ImageFormat imageFormat)
        {
            switch (imageFormat)
            {
                case ImageFormat.Png:
                    image.Save(stream, new PngEncoder { ColorType = PngColorType.Rgb });
                    break;
                case ImageFormat.Bmp:
                    image.Save(stream, new BmpEncoder { BitsPerPixel = BmpBitsPerPixel.Pixel24 });
                    break;
                case ImageFormat.Tga:
                    image.Save(stream, new TgaEncoder
                    {
                        BitsPerPixel = TgaBitsPerPixel.Pixel24,
                        Compression = TgaCompression.None
                    });
                    break;
                case ImageFormat.Webp:
                    image.Save(stream, WebpLossless);
                    break;
            }
        }

        public static MemoryStream ConvertToStream(this Image image, ImageFormat imageFormat)
        {
            var stream = new MemoryStream();
            image.WriteToStream(stream, imageFormat);
            return stream;
        }

        public static byte[] ConvertToBytes<TPixel>(this Image<TPixel> image) where TPixel : unmanaged, IPixel<TPixel>
        {
            if (image.DangerousTryGetSinglePixelMemory(out var pixelSpan))
            {
                return MemoryMarshal.AsBytes(pixelSpan.Span).ToArray();
            }
            return null;
        }
    }
}
