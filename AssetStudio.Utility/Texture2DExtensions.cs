using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System;
using System.Buffers;
using System.IO;

namespace AssetStudio
{
    public static class Texture2DExtensions
    {
        // Unity's TextureUsageMode.NormalmapDXT5nm, see Texture2D.m_LightmapFormat
        private const int NormalmapDXT5nm = 3;

        private static Configuration _configuration;

        static Texture2DExtensions()
        {
            _configuration = Configuration.Default.Clone();
            _configuration.PreferContiguousImageBuffers = true;
        }
        /// <summary>
        /// Decodes the texture. With <paramref name="unpackNormalMap"/>, a texture Unity marks as a packed normal map
        /// (see <see cref="IsPackedNormalMap"/>) comes out as an ordinary normal map, see <see cref="UnpackNormalMap"/>;
        /// any other texture is the same either way.
        /// </summary>
        public static Image<Bgra32> ConvertToImage(this Texture2D m_Texture2D, bool flip, bool unpackNormalMap = false)
        {
            var converter = new Texture2DConverter(m_Texture2D);
            var size = m_Texture2D.m_Width * m_Texture2D.m_Height * 4;
            var buff = ArrayPool<byte>.Shared.Rent(size);
            try
            {
                if (converter.DecodeTexture2D(buff))
                {
                    if (unpackNormalMap && m_Texture2D.IsPackedNormalMap())
                    {
                        UnpackNormalMap(buff.AsSpan(0, size));
                    }
                    var image = Image.LoadPixelData<Bgra32>(_configuration, buff, m_Texture2D.m_Width, m_Texture2D.m_Height);
                    if (flip)
                    {
                        image.Mutate(x => x.Flip(FlipMode.Vertical));
                    }
                    return image;
                }
                return null;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buff, true);
            }
        }

        /// <summary>
        /// Whether Unity stores this texture as a packed normal map (TextureUsageMode NormalmapDXT5nm): x in alpha,
        /// or in red for BC5, y in green, and no z, which Unity's shaders rebuild.
        /// </summary>
        public static bool IsPackedNormalMap(this Texture2D m_Texture2D) => m_Texture2D.m_LightmapFormat == NormalmapDXT5nm;

        /// <summary>
        /// Turns decoded BGRA pixels of a packed normal map into an ordinary one, the way Unity's
        /// UnpackNormalmapRGorAG reads them: x is red times alpha (DXT5nm keeps x in alpha with red at 1, BC5 keeps
        /// it in red with alpha at 1), y is green, and blue gets z = sqrt(1 - x² - y²) back, each mapped from
        /// [-1, 1] to [0, 255]. Alpha becomes opaque, since it held x and not transparency.
        /// </summary>
        public static void UnpackNormalMap(Span<byte> bgra)
        {
            for (var i = 0; i + 3 < bgra.Length; i += 4)
            {
                var x = (bgra[i + 2] * bgra[i + 3] + 127) / 255;
                var y = bgra[i + 1];
                double nx = x * 2 - 255;
                double ny = y * 2 - 255;
                var z = Math.Sqrt(Math.Max(0.0, 255.0 * 255.0 - nx * nx - ny * ny));
                bgra[i] = (byte)Math.Round((z + 255.0) / 2.0, MidpointRounding.AwayFromZero);
                bgra[i + 1] = y;
                bgra[i + 2] = (byte)x;
                bgra[i + 3] = 255;
            }
        }

        public static MemoryStream ConvertToStream(this Texture2D m_Texture2D, ImageFormat imageFormat, bool flip)
        {
            var image = ConvertToImage(m_Texture2D, flip);
            if (image != null)
            {
                using (image)
                {
                    return image.ConvertToStream(imageFormat);
                }
            }
            return null;
        }
    }
}
