using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Drawing;
using SixLabors.ImageSharp.Drawing.Processing;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace AssetStudio
{
    public static class SpriteHelper
    {
        /// <summary>
        /// The sprite's image, or null. With alphaMask, a sprite whose render data names an alpha texture (Unity's
        /// ETC1 split alpha: the alpha kept in a second texture) takes its alpha from that texture's red channel, as
        /// Unity's sprite shader does. A sprite without an alpha texture comes out the same either way.
        /// With keepSize, a sprite whose transparent border Unity trimmed away when it packed it is put back in an
        /// image of its own rect's size, where it sits in that rect; without, the image is the trimmed part only.
        /// </summary>
        public static Image<Bgra32> GetImage(this Sprite m_Sprite, bool alphaMask = true, bool keepSize = false)
        {
            // A sprite packed in a SpriteAtlas is cut from the atlas's render data. When the atlas has no entry for the
            // sprite, its texture is not loaded, or its rect is empty, the sprite's own render data is used instead
            // (ported from AssetStudioMod 54d0a96): it used to give no image at all.
            if (m_Sprite.m_SpriteAtlas != null && m_Sprite.m_SpriteAtlas.TryGet(out var m_SpriteAtlas)
                && m_SpriteAtlas.m_RenderDataMap != null
                && m_SpriteAtlas.m_RenderDataMap.TryGetValue(m_Sprite.m_RenderDataKey, out var spriteAtlasData)
                && spriteAtlasData.textureRect != null && spriteAtlasData.textureRect.width > 0f && spriteAtlasData.textureRect.height > 0f
                && spriteAtlasData.texture.TryGet(out var m_AtlasTexture2D))
            {
                var atlasAlpha = alphaMask ? spriteAtlasData.alphaTexture : null;
                return CutImage(m_Sprite, m_AtlasTexture2D, atlasAlpha, spriteAtlasData.textureRect, spriteAtlasData.textureRectOffset, spriteAtlasData.downscaleMultiplier, spriteAtlasData.settingsRaw, keepSize);
            }
            if (m_Sprite.m_RD.texture.TryGet(out var m_Texture2D))
            {
                var alpha = alphaMask ? m_Sprite.m_RD.alphaTexture : null;
                return CutImage(m_Sprite, m_Texture2D, alpha, m_Sprite.m_RD.textureRect, m_Sprite.m_RD.textureRectOffset, m_Sprite.m_RD.downscaleMultiplier, m_Sprite.m_RD.settingsRaw, keepSize);
            }
            return null;
        }

        private static Image<Bgra32> CutImage(Sprite m_Sprite, Texture2D m_Texture2D, PPtr<Texture2D> alphaTexture, Rectf textureRect, Vector2 textureRectOffset, float downscaleMultiplier, SpriteSettings settingsRaw, bool keepSize)
        {
            var originalImage = m_Texture2D.ConvertToImage(false);
            if (originalImage != null)
            {
                using (originalImage)
                {
                    if (downscaleMultiplier > 0f && downscaleMultiplier != 1f)
                    {
                        var width = (int)(m_Texture2D.m_Width / downscaleMultiplier);
                        var height = (int)(m_Texture2D.m_Height / downscaleMultiplier);
                        originalImage.Mutate(x => x.Resize(width, height));
                    }
                    // A PPtr of PathID 0 (no alpha texture) gives nothing: the sprite is cut as before
                    if (alphaTexture != null && alphaTexture.TryGet(out var m_AlphaTexture2D))
                    {
                        ApplyAlphaMask(originalImage, m_AlphaTexture2D, m_Sprite.m_Name);
                    }
                    var rectX = Math.Max((int)Math.Floor(textureRect.x), 0);
                    var rectY = Math.Max((int)Math.Floor(textureRect.y), 0);
                    var rectRight = (int)Math.Ceiling(textureRect.x + textureRect.width);
                    var rectBottom = (int)Math.Ceiling(textureRect.y + textureRect.height);
                    rectRight = Math.Min(rectRight, originalImage.Width);
                    rectBottom = Math.Min(rectBottom, originalImage.Height);
                    if (rectRight <= rectX || rectBottom <= rectY)
                    {
                        // An empty texture rect: the sprite is a mesh whose UVs pick its pieces from anywhere
                        // in the texture (diced sprites, e.g. Naninovel's SpriteDicing), so draw the mesh.
                        var meshImage = DrawMesh(m_Sprite, originalImage);
                        if (meshImage != null)
                        {
                            return meshImage;
                        }
                        Logger.Warning($"Sprite \"{m_Sprite.m_Name}\": texture rect ({textureRect.x}, {textureRect.y}, {textureRect.width}, {textureRect.height}) is outside of the {originalImage.Width}x{originalImage.Height} texture \"{m_Texture2D.m_Name}\"");
                        return null;
                    }
                    var rect = new Rectangle(rectX, rectY, rectRight - rectX, rectBottom - rectY);
                    var spriteImage = originalImage.Clone(x => x.Crop(rect));
                    if (settingsRaw.packed == 1)
                    {
                        //RotateAndFlip
                        switch (settingsRaw.packingRotation)
                        {
                            case SpritePackingRotation.FlipHorizontal:
                                spriteImage.Mutate(x => x.Flip(FlipMode.Horizontal));
                                break;
                            case SpritePackingRotation.FlipVertical:
                                spriteImage.Mutate(x => x.Flip(FlipMode.Vertical));
                                break;
                            case SpritePackingRotation.Rotate180:
                                spriteImage.Mutate(x => x.Rotate(180));
                                break;
                            case SpritePackingRotation.Rotate90:
                                spriteImage.Mutate(x => x.Rotate(270));
                                break;
                        }
                    }

                    //Tight
                    if (settingsRaw.packingMode == SpritePackingMode.Tight)
                    {
                        try
                        {
                            CutOutMesh(m_Sprite, spriteImage, textureRectOffset);
                        }
                        catch (Exception e)
                        {
                            Logger.Warning($"Sprite \"{m_Sprite.m_Name}\": unable to cut out its tight mesh, exported as its whole rect. {e.Message}");
                        }
                    }

                    //Rectangle
                    spriteImage.Mutate(x => x.Flip(FlipMode.Vertical));
                    return keepSize ? PlaceInSpriteRect(m_Sprite, spriteImage, textureRectOffset) : spriteImage;
                }
            }

            return null;
        }

        /// <summary>
        /// The trimmed sprite image (rows top-down) put where it sits in the sprite's own rect (ported from
        /// AssetStudioMod 79d192a): textureRectOffset is where the trimmed rect starts in the sprite rect, from its
        /// bottom left. Pixels are copied, not blended, so the colour under alpha 0 stays; the rest is transparent.
        /// The image itself comes back when it already has the rect's size.
        /// </summary>
        private static Image<Bgra32> PlaceInSpriteRect(Sprite m_Sprite, Image<Bgra32> image, Vector2 textureRectOffset)
        {
            var width = (int)Math.Round(m_Sprite.m_Rect.width);
            var height = (int)Math.Round(m_Sprite.m_Rect.height);
            if (width <= 0 || height <= 0 || (long)width * height > 1 << 28 || (width == image.Width && height == image.Height))
            {
                return image;
            }
            var left = (int)Math.Round(textureRectOffset.X);
            var top = height - (int)Math.Round(textureRectOffset.Y) - image.Height;
            var canvas = new Image<Bgra32>(width, height);
            image.ProcessPixelRows(canvas, (imageRows, canvasRows) =>
            {
                for (var y = 0; y < imageRows.Height; y++)
                {
                    var canvasY = top + y;
                    if (canvasY < 0 || canvasY >= canvasRows.Height)
                    {
                        continue;
                    }
                    var imageRow = imageRows.GetRowSpan(y);
                    var canvasRow = canvasRows.GetRowSpan(canvasY);
                    for (var x = 0; x < imageRow.Length; x++)
                    {
                        var canvasX = left + x;
                        if (canvasX >= 0 && canvasX < canvasRow.Length)
                        {
                            canvasRow[canvasX] = imageRow[x];
                        }
                    }
                }
            });
            image.Dispose();
            return canvas;
        }

        /// <summary>
        /// Sets the alpha of every pixel of the texture image to the red channel of the alpha texture, scaled to the
        /// image's size first when the two differ (ported from AssetStudioMod ea09a8d, which averages R, G and B;
        /// Unity's sprite shader reads the red channel, and an alpha texture is grey, so the two agree on real data).
        /// The colour channels are kept as they are. Both images have Unity's rows, bottom-up.
        /// </summary>
        public static void ApplyAlphaMask(Image<Bgra32> image, Texture2D alphaTexture, string spriteName = null)
        {
            using var mask = alphaTexture.ConvertToImage(false);
            if (mask == null)
            {
                Logger.Warning($"Sprite \"{spriteName}\": its alpha texture \"{alphaTexture.m_Name}\" could not be decoded, exported without it");
                return;
            }
            if (mask.Width != image.Width || mask.Height != image.Height)
            {
                mask.Mutate(x => x.Resize(image.Width, image.Height));
            }
            image.ProcessPixelRows(mask, (imageRows, maskRows) =>
            {
                for (var y = 0; y < imageRows.Height; y++)
                {
                    var imageRow = imageRows.GetRowSpan(y);
                    var maskRow = maskRows.GetRowSpan(y);
                    for (var x = 0; x < imageRow.Length; x++)
                    {
                        imageRow[x].A = maskRow[x].R;
                    }
                }
            });
        }

        /// <summary>
        /// Clears the pixels of a tight sprite that its mesh does not cover (image rows bottom-up, as Unity's).
        /// The pixels it covers stay exactly as they are, the colour under a transparent alpha included,
        /// which is what --drop_alpha shows. Throws if the mesh cannot be read or drawn; the image is then untouched.
        /// </summary>
        private static void CutOutMesh(Sprite m_Sprite, Image<Bgra32> spriteImage, Vector2 textureRectOffset)
        {
            var matrix = Matrix3x2.CreateScale(m_Sprite.m_PixelsToUnits);
            matrix *= Matrix3x2.CreateTranslation(m_Sprite.m_Rect.width * m_Sprite.m_Pivot.X - textureRectOffset.X, m_Sprite.m_Rect.height * m_Sprite.m_Pivot.Y - textureRectOffset.Y);
            var triangles = GetTriangles(m_Sprite.m_RD);
            // One path of closed figures, not one polygon per triangle (ported from AssetStudioMod 11b9ca3):
            // filled on its own, a triangle thinner than a pixel covers no pixel at all, so the long thin
            // triangles of a tight mesh left holes in the sprite.
            var pathBuilder = new PathBuilder(matrix);
            foreach (var triangle in triangles)
            {
                pathBuilder.AddLines(triangle.Select(x => new PointF(x.X, x.Y)));
                pathBuilder.CloseFigure();
            }
            var path = pathBuilder.Build();

            // The mesh is filled as it is, not merged into one outline first (AssetStudioMod 6b66ec7, path.Clip()):
            // with this ImageSharp.Drawing the merged outline of a rect whose sides are not whole pixels loses its
            // top right pixel, and the merge cuts a hole where two triangles overlap.
            var options = new DrawingOptions
            {
                GraphicsOptions = new GraphicsOptions
                {
                    Antialias = false
                },
                // Not the default even-odd rule: in a path of many triangles it miscounts the crossings where
                // triangles overlap or meet on a pixel row, and keeps pixels outside the mesh or drops some inside
                ShapeOptions = new ShapeOptions
                {
                    IntersectionRule = IntersectionRule.Nonzero
                }
            };
            using var mask = new Image<A8>(spriteImage.Width, spriteImage.Height);
            mask.Mutate(x => x.Fill(options, SixLabors.ImageSharp.Color.White, path));

            // Clear only what the mask leaves out. The mask used to be blended over the whole image, which also zeroed
            // the colour under every alpha 0 inside the sprite. Clearing the outside straight away, without a mask
            // (AssetStudioMod b0bf5e0), keeps that colour too, but with this ImageSharp.Drawing it also clears edge
            // pixels whose centres lie inside a sprite whose rect is not on whole pixels.
            spriteImage.ProcessPixelRows(mask, (spriteRows, maskRows) =>
            {
                for (var y = 0; y < spriteRows.Height; y++)
                {
                    var spriteRow = spriteRows.GetRowSpan(y);
                    var maskRow = maskRows.GetRowSpan(y);
                    for (var x = 0; x < spriteRow.Length; x++)
                    {
                        if (maskRow[x].PackedValue == 0)
                        {
                            spriteRow[x] = default;
                        }
                    }
                }
            });
        }

        /// <summary>
        /// Draws the sprite's mesh into an image of its rect: every pixel inside a triangle takes the
        /// texel its UVs point at (nearest, so a piece copied 1:1 comes out exact). Returns null when
        /// the mesh has no float positions and UVs to read, or covers no pixel.
        /// </summary>
        private static Image<Bgra32> DrawMesh(Sprite m_Sprite, Image<Bgra32> texture)
        {
            if (!TryGetMesh(m_Sprite.m_RD, out var positions, out var uvs, out var indices))
            {
                return null;
            }
            var width = (int)Math.Round(m_Sprite.m_Rect.width);
            var height = (int)Math.Round(m_Sprite.m_Rect.height);
            if (width <= 0 || height <= 0 || (long)width * height > 1 << 28)
            {
                return null;
            }

            var texWidth = texture.Width;
            var texHeight = texture.Height;
            var texels = new Bgra32[texWidth * texHeight];
            texture.CopyPixelDataTo(texels);
            var pixels = new Bgra32[width * height];
            // Mesh positions are in units around the pivot; image rows run bottom-up like Unity's, flipped at the end
            var origin = new Vector2(m_Sprite.m_Rect.width * m_Sprite.m_Pivot.X, m_Sprite.m_Rect.height * m_Sprite.m_Pivot.Y);
            var texSize = new Vector2(texWidth, texHeight);
            var drawn = false;
            for (var t = 0; t + 2 < indices.Length; t += 3)
            {
                int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
                if (i0 >= positions.Length || i1 >= positions.Length || i2 >= positions.Length)
                {
                    continue;
                }
                var p0 = positions[i0] * m_Sprite.m_PixelsToUnits + origin;
                var p1 = positions[i1] * m_Sprite.m_PixelsToUnits + origin;
                var p2 = positions[i2] * m_Sprite.m_PixelsToUnits + origin;
                var area = Cross(p1 - p0, p2 - p0);
                if (Math.Abs(area) < 1e-6f)
                {
                    continue;
                }
                var q0 = uvs[i0] * texSize;
                var q1 = uvs[i1] * texSize;
                var q2 = uvs[i2] * texSize;
                var minX = Math.Max((int)Math.Floor(Math.Min(p0.X, Math.Min(p1.X, p2.X))), 0);
                var maxX = Math.Min((int)Math.Ceiling(Math.Max(p0.X, Math.Max(p1.X, p2.X))), width - 1);
                var minY = Math.Max((int)Math.Floor(Math.Min(p0.Y, Math.Min(p1.Y, p2.Y))), 0);
                var maxY = Math.Min((int)Math.Ceiling(Math.Max(p0.Y, Math.Max(p1.Y, p2.Y))), height - 1);
                for (var y = minY; y <= maxY; y++)
                {
                    for (var x = minX; x <= maxX; x++)
                    {
                        // Barycentric weights of the pixel's centre; a pixel on a shared edge is drawn by both triangles
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        var w0 = Cross(p2 - p1, p - p1) / area;
                        var w1 = Cross(p0 - p2, p - p2) / area;
                        var w2 = 1f - w0 - w1;
                        if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f)
                        {
                            continue;
                        }
                        var q = q0 * w0 + q1 * w1 + q2 * w2;
                        var tx = Math.Clamp((int)Math.Floor(q.X), 0, texWidth - 1);
                        var ty = Math.Clamp((int)Math.Floor(q.Y), 0, texHeight - 1);
                        pixels[y * width + x] = texels[ty * texWidth + tx];
                        drawn = true;
                    }
                }
            }
            if (!drawn)
            {
                return null;
            }
            var image = Image.LoadPixelData<Bgra32>(pixels, width, height);
            image.Mutate(x => x.Flip(FlipMode.Vertical));
            return image;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

        /// <summary>
        /// The mesh of a Unity 5.6+ sprite: each vertex's position and first UV, and the triangle list
        /// (16-bit indices, as sprite meshes have). False when a channel is missing or not float.
        /// </summary>
        private static bool TryGetMesh(SpriteRenderData m_RD, out Vector2[] positions, out Vector2[] uvs, out int[] indices)
        {
            positions = null;
            uvs = null;
            indices = null;
            var m_VertexData = m_RD.m_VertexData;
            if (m_VertexData?.m_Channels == null || m_VertexData.m_Streams == null || m_RD.m_IndexBuffer == null)
            {
                return false;
            }
            // kShaderChannelTexCoord0 is channel 4 since Unity 2018 (14 channels) and 3 before (8 channels)
            var uvChannelIndex = m_VertexData.m_Channels.Count >= 14 ? 4 : 3;
            if (m_VertexData.m_Channels.Count <= uvChannelIndex)
            {
                return false;
            }
            var posChannel = m_VertexData.m_Channels[0];
            var uvChannel = m_VertexData.m_Channels[uvChannelIndex];
            // Format 0 is float32 in every Unity version that stores vertex data this way
            if (posChannel.dimension < 2 || uvChannel.dimension < 2 || posChannel.format != 0 || uvChannel.format != 0
                || posChannel.stream >= m_VertexData.m_Streams.Count || uvChannel.stream >= m_VertexData.m_Streams.Count)
            {
                return false;
            }

            var vertexCount = (int)m_VertexData.m_VertexCount;
            var data = m_VertexData.m_DataSize;
            positions = ReadChannel(data, m_VertexData.m_Streams[posChannel.stream], posChannel, vertexCount);
            uvs = ReadChannel(data, m_VertexData.m_Streams[uvChannel.stream], uvChannel, vertexCount);
            if (positions == null || uvs == null)
            {
                return false;
            }

            var list = new List<int>();
            foreach (var subMesh in m_RD.m_SubMeshes)
            {
                for (var i = 0u; i < subMesh.indexCount; i++)
                {
                    var at = (int)(subMesh.firstByte + i * 2);
                    if (at + 2 > m_RD.m_IndexBuffer.Length)
                    {
                        break;
                    }
                    list.Add(BitConverter.ToUInt16(m_RD.m_IndexBuffer, at) + (int)subMesh.baseVertex);
                }
            }
            indices = list.ToArray();
            return indices.Length >= 3;
        }

        // The first two floats of the channel for each vertex, or null if the data is too short
        private static Vector2[] ReadChannel(byte[] data, StreamInfo stream, ChannelInfo channel, int vertexCount)
        {
            var result = new Vector2[vertexCount];
            for (var v = 0; v < vertexCount; v++)
            {
                var at = (long)stream.offset + (long)v * stream.stride + channel.offset;
                if (at + 8 > data.Length)
                {
                    return null;
                }
                result[v] = new Vector2(BitConverter.ToSingle(data, (int)at), BitConverter.ToSingle(data, (int)at + 4));
            }
            return result;
        }

        private static Vector2[][] GetTriangles(SpriteRenderData m_RD)
        {
            if (m_RD.vertices != null) //5.6 down
            {
                var vertices = m_RD.vertices.Select(x => (Vector2)x.pos).ToArray();
                var triangleCount = m_RD.indices.Length / 3;
                var triangles = new Vector2[triangleCount][];
                for (int i = 0; i < triangleCount; i++)
                {
                    var first = m_RD.indices[i * 3];
                    var second = m_RD.indices[i * 3 + 1];
                    var third = m_RD.indices[i * 3 + 2];
                    var triangle = new[] { vertices[first], vertices[second], vertices[third] };
                    triangles[i] = triangle;
                }
                return triangles;
            }
            else //5.6 and up
            {
                var triangles = new List<Vector2[]>();
                var m_VertexData = m_RD.m_VertexData;
                var m_Channel = m_VertexData.m_Channels[0]; //kShaderChannelVertex
                var m_Stream = m_VertexData.m_Streams[m_Channel.stream];
                using (var vertexReader = new EndianBinaryReader(new MemoryStream(m_VertexData.m_DataSize), EndianType.LittleEndian))
                {
                    using (var indexReader = new EndianBinaryReader(new MemoryStream(m_RD.m_IndexBuffer), EndianType.LittleEndian))
                    {
                        foreach (var subMesh in m_RD.m_SubMeshes)
                        {
                            vertexReader.BaseStream.Position = m_Stream.offset + subMesh.firstVertex * m_Stream.stride + m_Channel.offset;

                            var vertices = new Vector2[subMesh.vertexCount];
                            for (int v = 0; v < subMesh.vertexCount; v++)
                            {
                                vertices[v] = new Vector3(vertexReader.ReadSingle(), vertexReader.ReadSingle(), vertexReader.ReadSingle());
                                vertexReader.BaseStream.Position += m_Stream.stride - 12;
                            }

                            indexReader.BaseStream.Position = subMesh.firstByte;

                            var triangleCount = subMesh.indexCount / 3u;
                            for (int i = 0; i < triangleCount; i++)
                            {
                                var first = indexReader.ReadUInt16() - subMesh.firstVertex;
                                var second = indexReader.ReadUInt16() - subMesh.firstVertex;
                                var third = indexReader.ReadUInt16() - subMesh.firstVertex;
                                var triangle = new[] { vertices[first], vertices[second], vertices[third] };
                                triangles.Add(triangle);
                            }
                        }
                    }
                }
                return triangles.ToArray();
            }
        }
    }
}
