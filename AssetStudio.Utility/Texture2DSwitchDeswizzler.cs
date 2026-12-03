// Nintendo Switch (Tegra X1) block-linear texture deswizzler.
//
// Ported from AssetStudioMod (https://github.com/aelurum/AssetStudio, Texture2DSwitchDeswizzler.cs by aelurum, MIT license),
// which is itself based on nesrak1's Switch texture swizzling code from AssetsTools.NET
// (https://github.com/nesrak1/AssetsTools.NET, AssetsTools.NET.Texture/Swizzle/SwitchSwizzle.cs, MIT license)
// and his AssetStudio switch-tex-deswizzle branch (https://github.com/nesrak1/AssetStudio/tree/switch-tex-deswizzle).
// Changes from AssetStudioMod: the entry points are public and report failure through their result,
// buffers come from ArrayPool<byte>.Shared, and formats without a known layout are reported instead of throwing.

using SixLabors.ImageSharp;
using System;
using System.Buffers;

namespace AssetStudio
{
    public static class Texture2DSwitchDeswizzler
    {
        // referring to block here as a compressed texture block, not a gob one
        const int GOB_X_TEXEL_COUNT = 4;
        const int GOB_Y_TEXEL_COUNT = 8;
        const int TEXEL_BYTE_SIZE = 16;
        const int BLOCKS_IN_GOB = GOB_X_TEXEL_COUNT * GOB_Y_TEXEL_COUNT;
        static readonly int[] GOB_X_POSES = {
            0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 2, 2, 3, 3, 2, 2, 3, 3, 2, 2, 3, 3, 2, 2, 3, 3
        };
        static readonly int[] GOB_Y_POSES = {
            0, 1, 0, 1, 2, 3, 2, 3, 4, 5, 4, 5, 6, 7, 6, 7, 0, 1, 0, 1, 2, 3, 2, 3, 4, 5, 4, 5, 6, 7, 6, 7
        };

        /*
        sector:
        A
        B

        gob (made of sectors):
        ABIJ
        CDKL
        EFMN
        GHOP

        gob blocks (example with height 2):
        ACEGIK... from left to right of image
        BDFHJL...
        --------- start new row of blocks
        MOQSUW...
        NPRTVX...
        */

        /// <summary>
        /// Deswizzles the first (largest) mip level of a Switch texture in place.
        /// The swizzled data is laid out for the padded texture size; afterwards the rows of the real texture
        /// follow each other without padding, the way a plain texture of that format is stored.
        /// </summary>
        /// <param name="data">Swizzled image data, at least as long as the padded first mip level.</param>
        /// <param name="textureSize">Real size of the texture in pixels.</param>
        /// <param name="blockSize">Size in pixels of what fits 16 bytes, see <see cref="TryGetTextureFormatBlockSize"/>.</param>
        /// <param name="gobsPerBlock">Block height in gobs, 1 &lt;&lt; the third int of m_PlatformBlob.</param>
        /// <returns>false when the data could not be deswizzled, it is left as it was then.</returns>
        public static bool Unswizzle(Span<byte> data, Size textureSize, Size blockSize, int gobsPerBlock)
        {
            if (textureSize.Width <= 0 || textureSize.Height <= 0 || blockSize.Width <= 0 || blockSize.Height <= 0 || gobsPerBlock <= 0)
            {
                Logger.Warning($"Failed to deswizzle the image: invalid size {textureSize.Width}x{textureSize.Height}, block {blockSize.Width}x{blockSize.Height}, gobs per block {gobsPerBlock}");
                return false;
            }

            var paddedSize = GetPaddedTextureSize(textureSize, blockSize, gobsPerBlock);

            int blockCountX = CeilDivide(paddedSize.Width, blockSize.Width);
            int blockCountY = CeilDivide(paddedSize.Height, blockSize.Height);

            int gobCountX = blockCountX / GOB_X_TEXEL_COUNT;
            int gobCountY = blockCountY / GOB_Y_TEXEL_COUNT;

            var paddedDataSize = (long)blockCountX * blockCountY * TEXEL_BYTE_SIZE;
            if (data.Length < paddedDataSize)
            {
                Logger.Warning($"Failed to deswizzle the image: {data.Length} bytes of data, {paddedDataSize} needed for {paddedSize.Width}x{paddedSize.Height} (texture {textureSize.Width}x{textureSize.Height})");
                return false;
            }

            var unswizzledData = ArrayPool<byte>.Shared.Rent(data.Length);
            var unswizzledDataSpan = unswizzledData.AsSpan(0, data.Length);
            try
            {
                unswizzledDataSpan.Clear();

                int srcPos = 0;
                for (int i = 0; i < gobCountY / gobsPerBlock; i++)
                {
                    for (int j = 0; j < gobCountX; j++)
                    {
                        for (int k = 0; k < gobsPerBlock; k++)
                        {
                            for (int l = 0; l < BLOCKS_IN_GOB; l++)
                            {
                                int gobX = GOB_X_POSES[l];
                                int gobY = GOB_Y_POSES[l];
                                int gobDstX = j * GOB_X_TEXEL_COUNT + gobX;
                                int gobDstY = (i * gobsPerBlock + k) * GOB_Y_TEXEL_COUNT + gobY;
                                int gobDstLinPos = gobDstY * blockCountX * TEXEL_BYTE_SIZE + gobDstX * TEXEL_BYTE_SIZE;

                                data.Slice(srcPos, TEXEL_BYTE_SIZE).CopyTo(unswizzledDataSpan.Slice(gobDstLinPos));

                                srcPos += TEXEL_BYTE_SIZE;
                            }
                        }
                    }
                }

                //Crop unswizzled image if needed
                var blockByteSize = TEXEL_BYTE_SIZE / (blockSize.Width / blockSize.Height);
                var blocksPerTexel = TEXEL_BYTE_SIZE / blockByteSize;
                var paddedTexBlockCountX = CeilDivide(paddedSize.Width * blocksPerTexel, blockSize.Width);
                var texBlockCountX = CeilDivide(textureSize.Width * blocksPerTexel, blockSize.Width);
                if (paddedTexBlockCountX - texBlockCountX > 0)
                {
                    var texBlockCountY = CeilDivide(textureSize.Height, blockSize.Height);
                    for (var y = 0; y < texBlockCountY; y++)
                    {
                        unswizzledDataSpan.Slice(y * paddedTexBlockCountX * blockByteSize, texBlockCountX * blockByteSize).CopyTo(unswizzledDataSpan.Slice(y * texBlockCountX * blockByteSize));
                    }
                    unswizzledDataSpan.Slice(texBlockCountY * texBlockCountX * blockByteSize).Clear();
                }
                unswizzledDataSpan.CopyTo(data);
                return true;
            }
            catch (Exception e)
            {
                Logger.Warning($"Failed to deswizzle the image.\n{e}");
                return false;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(unswizzledData, clearArray: true);
            }
        }

        //this should be the amount of pixels that can fit 16 bytes
        public static bool TryGetTextureFormatBlockSize(TextureFormat m_TextureFormat, out Size blockSize)
        {
            switch (m_TextureFormat)
            {
                case TextureFormat.Alpha8: blockSize = new Size(16, 1); return true; // 1 byte per pixel
                case TextureFormat.ARGB4444: blockSize = new Size(8, 1); return true; // 2 bytes per pixel
                case TextureFormat.RGBA32: blockSize = new Size(4, 1); return true; // 4 bytes per pixel
                case TextureFormat.ARGB32: blockSize = new Size(4, 1); return true; // 4 bytes per pixel
                case TextureFormat.ARGBFloat: blockSize = new Size(1, 1); return true; // 16 bytes per pixel (?)
                case TextureFormat.RGB565: blockSize = new Size(8, 1); return true; // 2 bytes per pixel
                case TextureFormat.R16: blockSize = new Size(8, 1); return true; // 2 bytes per pixel
                case TextureFormat.DXT1: blockSize = new Size(8, 4); return true; // 8 bytes per 4x4=16 pixels
                case TextureFormat.DXT5: blockSize = new Size(4, 4); return true; // 16 bytes per 4x4=16 pixels
                case TextureFormat.RGBA4444: blockSize = new Size(8, 1); return true; // 2 bytes per pixel
                case TextureFormat.BGRA32: blockSize = new Size(4, 1); return true; // 4 bytes per pixel
                case TextureFormat.BC6H: blockSize = new Size(4, 4); return true; // 16 bytes per 4x4=16 pixels
                case TextureFormat.BC7: blockSize = new Size(4, 4); return true; // 16 bytes per 4x4=16 pixels
                case TextureFormat.BC4: blockSize = new Size(8, 4); return true; // 8 bytes per 4x4=16 pixels
                case TextureFormat.BC5: blockSize = new Size(4, 4); return true; // 16 bytes per 4x4=16 pixels
                case TextureFormat.ASTC_RGB_4x4: blockSize = new Size(4, 4); return true; // 16 bytes per 4x4=16 pixels
                case TextureFormat.ASTC_RGB_5x5: blockSize = new Size(5, 5); return true; // 16 bytes per 5x5=25 pixels
                case TextureFormat.ASTC_RGB_6x6: blockSize = new Size(6, 6); return true; // 16 bytes per 6x6=36 pixels
                case TextureFormat.ASTC_RGB_8x8: blockSize = new Size(8, 8); return true; // 16 bytes per 8x8=64 pixels
                case TextureFormat.ASTC_RGB_10x10: blockSize = new Size(10, 10); return true; // 16 bytes per 10x10=100 pixels
                case TextureFormat.ASTC_RGB_12x12: blockSize = new Size(12, 12); return true; // 16 bytes per 12x12=144 pixels
                case TextureFormat.ASTC_RGBA_4x4: blockSize = new Size(4, 4); return true; // 16 bytes per 4x4=16 pixels
                case TextureFormat.ASTC_RGBA_5x5: blockSize = new Size(5, 5); return true; // 16 bytes per 5x5=25 pixels
                case TextureFormat.ASTC_RGBA_6x6: blockSize = new Size(6, 6); return true; // 16 bytes per 6x6=36 pixels
                case TextureFormat.ASTC_RGBA_8x8: blockSize = new Size(8, 8); return true; // 16 bytes per 8x8=64 pixels
                case TextureFormat.ASTC_RGBA_10x10: blockSize = new Size(10, 10); return true; // 16 bytes per 10x10=100 pixels
                case TextureFormat.ASTC_RGBA_12x12: blockSize = new Size(12, 12); return true; // 16 bytes per 12x12=144 pixels
                case TextureFormat.RG16: blockSize = new Size(8, 1); return true; // 2 bytes per pixel
                case TextureFormat.R8: blockSize = new Size(16, 1); return true; // 1 byte per pixel
                case TextureFormat.RGBA64: blockSize = new Size(2, 1); return true; // 8 bytes per pixel
                default: blockSize = default; return false;
            }
        }

        private static Size GetPaddedTextureSize(Size textureSize, Size blockSize, int gobsPerBlock)
        {
            var width = CeilDivide(textureSize.Width, blockSize.Width * GOB_X_TEXEL_COUNT) * blockSize.Width * GOB_X_TEXEL_COUNT;
            var height = CeilDivide(textureSize.Height, blockSize.Height * GOB_Y_TEXEL_COUNT * gobsPerBlock) * blockSize.Height * GOB_Y_TEXEL_COUNT * gobsPerBlock;
            return new Size(width, height);
        }

        private static int CeilDivide(int a, int b)
        {
            return (a + b - 1) / b;
        }
    }
}
