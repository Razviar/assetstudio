using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using AssetStudio;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace AssetStudio.Tests
{
    // SpriteHelper.GetImage on sprites built by hand: a serialized file holding RGBA32 textures (and an atlas),
    // sprites with a Unity 2018+ mesh. Only the fields SpriteHelper reads are set.
    public class SpriteHelperTests
    {
        private const float PixelsToUnits = 100f;

        private static SerializedFile MakeFile()
        {
            var file = (SerializedFile)RuntimeHelpers.GetUninitializedObject(typeof(SerializedFile));
            file.fileName = "test";
            file.ObjectsDic = new Dictionary<long, AssetStudio.Object>();
            return file;
        }

        private static PPtr<T> Pointer<T>(SerializedFile file, long pathId) where T : AssetStudio.Object => new PPtr<T>(0, pathId, file);

        // RGBA32 pixels, rows bottom-up as Unity stores them. Every pixel has its own colour; every third one has alpha 0
        // and every fifth alpha 128, so a test sees whether the colour under a transparent alpha survives.
        private static byte[] TextureData(int width, int height, int seed)
        {
            var data = new byte[width * height * 4];
            new Random(seed).NextBytes(data);
            for (var i = 0; i < width * height; i++)
            {
                data[i * 4 + 3] = i % 3 == 0 ? (byte)0 : i % 5 == 0 ? (byte)128 : (byte)255;
            }
            return data;
        }

        private static Texture2D AddTexture(SerializedFile file, long pathId, int width, int height, int seed = 1)
        {
            var data = TextureData(width, height, seed);
            var texture = (Texture2D)RuntimeHelpers.GetUninitializedObject(typeof(Texture2D));
            texture.m_Name = $"texture{pathId}";
            texture.m_PathID = pathId;
            texture.assetsFile = file;
            texture.m_Width = width;
            texture.m_Height = height;
            texture.m_TextureFormat = TextureFormat.RGBA32;
            texture.version = new[] { 6000, 0, 58, 2 };
            texture.platform = BuildTarget.StandaloneWindows64;
            texture.image_data = new ResourceReader(new BinaryReader(new MemoryStream(data)), 0, data.Length);
            file.ObjectsDic[pathId] = texture;
            return texture;
        }

        // The texture's pixel at (x, y), y counted from the bottom row
        private static Bgra32 Texel(Texture2D texture, int x, int y)
        {
            var data = texture.image_data.GetData();
            var at = (y * texture.m_Width + x) * 4;
            return new Bgra32(data[at], data[at + 1], data[at + 2], data[at + 3]);
        }

        private static Rectf Rect(float x, float y, float width, float height)
        {
            var stream = new MemoryStream();
            var writer = new BinaryWriter(stream);
            writer.Write(x);
            writer.Write(y);
            writer.Write(width);
            writer.Write(height);
            stream.Position = 0;
            return new Rectf(new BinaryReader(stream));
        }

        // settingsRaw: packed in bit 0, packingMode in bit 1 (0 = Tight), packingRotation in bits 2-5, meshType in bit 6
        private static SpriteSettings Settings(SpritePackingMode mode, SpriteMeshType meshType)
        {
            var raw = 1u | ((uint)mode << 1) | ((uint)meshType << 6);
            return new SpriteSettings(new BinaryReader(new MemoryStream(BitConverter.GetBytes(raw))));
        }

        // A Unity 2018+ sprite mesh: positions (float3) in stream 0, the first UV (float2, channel 4) in stream 1,
        // 16-bit indices. Positions are given in pixels of the sprite rect; they are stored in units around the pivot.
        private static void SetMesh(Sprite sprite, Vector2[] pixels, Vector2[] uvs, int[] indices)
        {
            var n = pixels.Length;
            var origin = new Vector2(sprite.m_Rect.width * sprite.m_Pivot.X, sprite.m_Rect.height * sprite.m_Pivot.Y);
            var uvOffset = (n * 12 + 15) / 16 * 16;
            var data = new byte[uvOffset + n * 8];
            for (var i = 0; i < n; i++)
            {
                var p = (pixels[i] - origin) / sprite.m_PixelsToUnits;
                BitConverter.GetBytes(p.X).CopyTo(data, i * 12);
                BitConverter.GetBytes(p.Y).CopyTo(data, i * 12 + 4);
                var uv = uvs?[i] ?? Vector2.Zero;
                BitConverter.GetBytes(uv.X).CopyTo(data, uvOffset + i * 8);
                BitConverter.GetBytes(uv.Y).CopyTo(data, uvOffset + i * 8 + 4);
            }
            var channels = Enumerable.Range(0, 14).Select(_ => new ChannelInfo()).ToList();
            channels[0] = new ChannelInfo { stream = 0, offset = 0, format = 0, dimension = 3 };
            channels[4] = new ChannelInfo { stream = 1, offset = 0, format = 0, dimension = 2 };
            var vertexData = (VertexData)RuntimeHelpers.GetUninitializedObject(typeof(VertexData));
            vertexData.m_VertexCount = (uint)n;
            vertexData.m_Channels = channels;
            vertexData.m_Streams = new List<StreamInfo>
            {
                new StreamInfo { channelMask = 1, offset = 0, stride = 12 },
                new StreamInfo { channelMask = 1 << 4, offset = (uint)uvOffset, stride = 8 },
            };
            vertexData.m_DataSize = data;

            var subMesh = (SubMesh)RuntimeHelpers.GetUninitializedObject(typeof(SubMesh));
            subMesh.indexCount = (uint)indices.Length;
            subMesh.topology = GfxPrimitiveType.Triangles;
            subMesh.vertexCount = (uint)n;

            sprite.m_RD.m_VertexData = vertexData;
            sprite.m_RD.m_SubMeshes = new List<SubMesh> { subMesh };
            sprite.m_RD.m_IndexBuffer = indices.SelectMany(i => BitConverter.GetBytes((ushort)i)).ToArray();
        }

        // The two triangles of a FullRect sprite, as Unity writes them
        private static void SetQuad(Sprite sprite)
        {
            var w = sprite.m_Rect.width;
            var h = sprite.m_Rect.height;
            SetMesh(sprite, new[] { new Vector2(0, h), new Vector2(w, h), new Vector2(0, 0), new Vector2(w, 0) }, null, new[] { 0, 1, 2, 2, 1, 3 });
        }

        // A sprite cut from its own render data at (x, y) of the texture; its rect is the texture rect
        private static Sprite MakeSprite(SerializedFile file, Texture2D texture, float x, float y, float width, float height,
            SpriteMeshType meshType = SpriteMeshType.FullRect)
        {
            var sprite = (Sprite)RuntimeHelpers.GetUninitializedObject(typeof(Sprite));
            sprite.m_Name = "sprite";
            sprite.assetsFile = file;
            sprite.m_Rect = Rect(0, 0, width, height);
            sprite.m_PixelsToUnits = PixelsToUnits;
            sprite.m_Pivot = new Vector2(0.5f, 0.5f);
            sprite.m_RenderDataKey = new KeyValuePair<Guid, long>(new Guid("0a5c7f3e-1d2b-4c6e-8f90-123456789abc"), 21300000);
            sprite.m_SpriteAtlas = new PPtr<SpriteAtlas>(0, 0, file);
            var rd = (SpriteRenderData)RuntimeHelpers.GetUninitializedObject(typeof(SpriteRenderData));
            rd.texture = Pointer<Texture2D>(file, texture.m_PathID);
            rd.alphaTexture = new PPtr<Texture2D>(0, 0, file);
            rd.textureRect = Rect(x, y, width, height);
            rd.textureRectOffset = Vector2.Zero;
            // Unity marks a sprite it does not pack as Tight too, so every sprite here goes through the mesh cut
            rd.settingsRaw = Settings(SpritePackingMode.Tight, meshType);
            rd.downscaleMultiplier = 1f;
            sprite.m_RD = rd;
            SetQuad(sprite);
            return sprite;
        }

        private static SpriteAtlasData AtlasData(SerializedFile file, long texturePathId, Rectf textureRect)
        {
            var data = (SpriteAtlasData)RuntimeHelpers.GetUninitializedObject(typeof(SpriteAtlasData));
            data.texture = Pointer<Texture2D>(file, texturePathId);
            data.alphaTexture = new PPtr<Texture2D>(0, 0, file);
            data.textureRect = textureRect;
            data.textureRectOffset = Vector2.Zero;
            data.downscaleMultiplier = 1f;
            data.settingsRaw = Settings(SpritePackingMode.Tight, SpriteMeshType.FullRect);
            return data;
        }

        // Puts the sprite in an atlas whose render data map holds the given entries
        private static void PackInAtlas(SerializedFile file, Sprite sprite, Dictionary<KeyValuePair<Guid, long>, SpriteAtlasData> map)
        {
            var atlas = (SpriteAtlas)RuntimeHelpers.GetUninitializedObject(typeof(SpriteAtlas));
            atlas.m_Name = "atlas";
            atlas.m_PathID = 50;
            atlas.assetsFile = file;
            atlas.m_RenderDataMap = map;
            file.ObjectsDic[atlas.m_PathID] = atlas;
            sprite.m_SpriteAtlas = Pointer<SpriteAtlas>(file, atlas.m_PathID);
        }

        // What a sprite cut from the texture rect (x, y, width, height) looks like, image rows top-down. Pixels for
        // which kept(x, y) is false (y counted from the bottom) are transparent black.
        private static Bgra32[] Expected(Texture2D texture, int x, int y, int width, int height, Func<int, int, bool> kept = null)
        {
            var pixels = new Bgra32[width * height];
            for (var row = 0; row < height; row++)
            {
                var unityY = height - 1 - row;
                for (var column = 0; column < width; column++)
                {
                    pixels[row * width + column] = kept == null || kept(column, unityY) ? Texel(texture, x + column, y + unityY) : default;
                }
            }
            return pixels;
        }

        private static Bgra32[] Pixels(Image<Bgra32> image)
        {
            var pixels = new Bgra32[image.Width * image.Height];
            image.CopyPixelDataTo(pixels);
            return pixels;
        }

        private static void AssertImage(Bgra32[] expected, int width, int height, Image<Bgra32> image)
        {
            Assert.NotNull(image);
            Assert.Equal(width, image.Width);
            Assert.Equal(height, image.Height);
            var actual = Pixels(image);
            var wrong = Enumerable.Range(0, expected.Length).Where(i => !expected[i].Equals(actual[i])).ToArray();
            var first = wrong.FirstOrDefault();
            Assert.True(wrong.Length == 0, $"{wrong.Length} pixels differ, the first at ({first % width}, {first / width}): expected {expected[first]}, got {actual[first]}");
        }

        // ---- a sprite whose atlas entry is missing (AssetStudioMod 54d0a96) ----

        [Fact]
        public void SpriteMissingFromItsAtlasIsCutFromItsOwnRenderData()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12);
            PackInAtlas(file, sprite, new Dictionary<KeyValuePair<Guid, long>, SpriteAtlasData>());

            using var image = sprite.GetImage();
            AssertImage(Expected(texture, 4, 6, 16, 12), 16, 12, image);
        }

        [Fact]
        public void SpriteWhoseAtlasTextureIsNotLoadedIsCutFromItsOwnRenderData()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12);
            PackInAtlas(file, sprite, new Dictionary<KeyValuePair<Guid, long>, SpriteAtlasData>
            {
                [sprite.m_RenderDataKey] = AtlasData(file, 99, Rect(0, 0, 16, 12)),
            });

            using var image = sprite.GetImage();
            AssertImage(Expected(texture, 4, 6, 16, 12), 16, 12, image);
        }

        [Fact]
        public void SpriteWithAnEmptyRectInItsAtlasIsCutFromItsOwnRenderData()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            AddTexture(file, 2, 32, 32, seed: 2);
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12);
            PackInAtlas(file, sprite, new Dictionary<KeyValuePair<Guid, long>, SpriteAtlasData>
            {
                [sprite.m_RenderDataKey] = AtlasData(file, 2, Rect(0, 0, 0, 0)),
            });

            using var image = sprite.GetImage();
            AssertImage(Expected(texture, 4, 6, 16, 12), 16, 12, image);
        }

        [Fact]
        public void SpriteInItsAtlasIsCutFromTheAtlas()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var atlasTexture = AddTexture(file, 2, 64, 64, seed: 2);
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12);
            PackInAtlas(file, sprite, new Dictionary<KeyValuePair<Guid, long>, SpriteAtlasData>
            {
                [sprite.m_RenderDataKey] = AtlasData(file, 2, Rect(40, 20, 16, 12)),
            });

            using var image = sprite.GetImage();
            AssertImage(Expected(atlasTexture, 40, 20, 16, 12), 16, 12, image);
        }

        // ---- cutting out the mesh (AssetStudioMod 11b9ca3) ----

        [Theory]
        [InlineData(16, 12)]
        [InlineData(113.5f, 64)] // a column half covered: kept, as before
        [InlineData(59.52f, 62.72f)] // its top right pixel too
        public void FullRectSpriteKeepsEveryPixelAndTheColourUnderAlphaZero(float width, float height)
        {
            // Blending the mask over the whole image zeroed the colour of every pixel with alpha 0
            var file = MakeFile();
            var texture = AddTexture(file, 1, 128, 128);
            var sprite = MakeSprite(file, texture, 3, 5, width, height);

            using var image = sprite.GetImage();
            var w = (int)Math.Ceiling(width);
            var h = (int)Math.Ceiling(height);
            AssertImage(Expected(texture, 3, 5, w, h), w, h, image);
        }

        [Fact]
        public void TightMeshOfThinTrianglesLeavesNoHoles()
        {
            // A disc fanned from a point of its rim: every triangle is a long sliver. Filled as polygons of their own,
            // the slivers covered no pixel where they are thinner than one, and the disc lost some 450 pixels inside.
            var file = MakeFile();
            var texture = AddTexture(file, 1, 128, 128);
            var sprite = MakeSprite(file, texture, 10, 20, 96, 96, SpriteMeshType.Tight);
            float cx = 48.137f, cy = 47.929f, radius = 43.2f;
            var points = Enumerable.Range(0, 200).Select(i => 2 * Math.PI * i / 200 + 0.013)
                .Select(a => new Vector2(cx + radius * (float)Math.Cos(a), cy + radius * (float)Math.Sin(a))).ToArray();
            SetMesh(sprite, points, null, Enumerable.Range(1, 198).SelectMany(i => new[] { 0, i, i + 1 }).ToArray());

            using var image = sprite.GetImage();
            Assert.NotNull(image);
            var actual = Pixels(image);
            var expected = Expected(texture, 10, 20, 96, 96);
            int holes = 0, outside = 0;
            for (var row = 0; row < 96; row++)
            {
                for (var x = 0; x < 96; x++)
                {
                    var y = 95 - row;
                    var distance = Math.Sqrt((x + 0.5 - cx) * (x + 0.5 - cx) + (y + 0.5 - cy) * (y + 0.5 - cy));
                    var pixel = actual[row * 96 + x];
                    if (distance < radius - 1 && !pixel.Equals(expected[row * 96 + x]))
                    {
                        holes++;
                    }
                    else if (distance > radius + 1 && !pixel.Equals(default(Bgra32)))
                    {
                        outside++;
                    }
                }
            }
            Assert.Equal((0, 0), (holes, outside));
        }

        [Fact]
        public void TightMeshWhoseTrianglesMeetOnPixelRowsIsCutExactly()
        {
            // A disc of 2 px squares, more than a thousand triangles: in one path the even-odd rule miscounts where
            // their corners meet on a pixel row and keeps pixels outside the mesh
            var file = MakeFile();
            var texture = AddTexture(file, 1, 64, 64);
            var sprite = MakeSprite(file, texture, 0, 0, 64, 64, SpriteMeshType.Tight);
            bool InDisc(int i, int j) => Math.Pow(i * 2 + 1 - 32, 2) + Math.Pow(j * 2 + 1 - 32, 2) <= 64 * 64 / 5.0;
            var points = new List<Vector2>();
            var indices = new List<int>();
            for (var j = 0; j < 32; j++)
            {
                for (var i = 0; i < 32; i++)
                {
                    if (InDisc(i, j))
                    {
                        var b = points.Count;
                        points.AddRange(new[] { new Vector2(i * 2, j * 2), new Vector2(i * 2 + 2, j * 2), new Vector2(i * 2, j * 2 + 2), new Vector2(i * 2 + 2, j * 2 + 2) });
                        indices.AddRange(new[] { b, b + 1, b + 2, b + 2, b + 1, b + 3 });
                    }
                }
            }
            Assert.True(indices.Count / 3 > 1024);
            SetMesh(sprite, points.ToArray(), null, indices.ToArray());

            using var image = sprite.GetImage();
            AssertImage(Expected(texture, 0, 0, 64, 64, (x, y) => InDisc(x / 2, y / 2)), 64, 64, image);
        }

        [Fact]
        public void TightMeshWithOverlappingTrianglesKeepsTheOverlap()
        {
            // Two squares that overlap: in one path the even-odd rule cuts the overlap out
            var file = MakeFile();
            var texture = AddTexture(file, 1, 64, 64);
            var sprite = MakeSprite(file, texture, 7, 9, 32, 32, SpriteMeshType.Tight);
            SetMesh(sprite, new[]
            {
                new Vector2(2, 2), new Vector2(20, 2), new Vector2(2, 20), new Vector2(20, 20),
                new Vector2(10, 10), new Vector2(30, 10), new Vector2(10, 30), new Vector2(30, 30),
            }, null, new[] { 0, 1, 2, 2, 1, 3, 4, 5, 6, 6, 5, 7 });

            using var image = sprite.GetImage();
            AssertImage(Expected(texture, 7, 9, 32, 32, (x, y) => (x >= 2 && x < 20 && y >= 2 && y < 20) || (x >= 10 && x < 30 && y >= 10 && y < 30)), 32, 32, image);
        }

        [Fact]
        public void TightMeshClearsWhatItDoesNotCover()
        {
            // An L: the pixels outside it become transparent black, those inside keep their colour, alpha 0 or not
            var file = MakeFile();
            var texture = AddTexture(file, 1, 64, 64);
            var sprite = MakeSprite(file, texture, 11, 13, 32, 24, SpriteMeshType.Tight);
            SetMesh(sprite, new[] { new Vector2(0, 0), new Vector2(32, 0), new Vector2(32, 10), new Vector2(10, 10), new Vector2(10, 24), new Vector2(0, 24) },
                null, new[] { 0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 5 });

            using var image = sprite.GetImage();
            AssertImage(Expected(texture, 11, 13, 32, 24, (x, y) => y < 10 || x < 10), 32, 24, image);
        }

        [Fact]
        public void TightSpriteWhoseMeshCannotBeReadIsExportedAsItsWholeRect()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12, SpriteMeshType.Tight);
            sprite.m_RD.m_VertexData = null;

            using var image = sprite.GetImage();
            AssertImage(Expected(texture, 4, 6, 16, 12), 16, 12, image);
        }

        // ---- a sprite with an empty texture rect is still drawn from its mesh (PR 26) ----

        [Fact]
        public void SpriteWithAnEmptyTextureRectIsDrawnFromItsMesh()
        {
            // A diced sprite: two 4x4 tiles of the texture, swapped
            var file = MakeFile();
            var texture = AddTexture(file, 1, 16, 16);
            var sprite = MakeSprite(file, texture, 0, 0, 8, 4);
            sprite.m_RD.textureRect = Rect(0, 0, 0, 0);
            Vector2 Uv(float x, float y) => new Vector2(x / 16f, y / 16f);
            SetMesh(sprite,
                new[] { new Vector2(0, 0), new Vector2(4, 0), new Vector2(0, 4), new Vector2(4, 4), new Vector2(4, 0), new Vector2(8, 0), new Vector2(4, 4), new Vector2(8, 4) },
                new[] { Uv(8, 8), Uv(12, 8), Uv(8, 12), Uv(12, 12), Uv(0, 0), Uv(4, 0), Uv(0, 4), Uv(4, 4) },
                new[] { 0, 1, 2, 2, 1, 3, 4, 5, 6, 6, 5, 7 });

            using var image = sprite.GetImage();
            var expected = new Bgra32[8 * 4];
            for (var row = 0; row < 4; row++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var y = 3 - row;
                    expected[row * 8 + x] = x < 4 ? Texel(texture, 8 + x, 8 + y) : Texel(texture, x - 4, y);
                }
            }
            AssertImage(expected, 8, 4, image);
        }

        // ---- sprites with an alpha texture (ETC1 split alpha, AssetStudioMod ea09a8d) ----

        // Expected(), with each pixel's alpha taken from the red channel of the alpha texture's texel under it
        private static Bgra32[] ExpectedMasked(Texture2D texture, Texture2D alphaTexture, int x, int y, int width, int height)
        {
            var pixels = Expected(texture, x, y, width, height);
            for (var row = 0; row < height; row++)
            {
                for (var column = 0; column < width; column++)
                {
                    pixels[row * width + column].A = Texel(alphaTexture, x + column, y + height - 1 - row).R;
                }
            }
            return pixels;
        }

        private static byte[] Png(Image<Bgra32> image)
        {
            using var stream = new MemoryStream();
            image.WriteToStream(stream, ImageFormat.Png);
            return stream.ToArray();
        }

        [Fact]
        public void SpriteWithAnAlphaTextureTakesItsAlphaFromItsRedChannel()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var alphaTexture = AddTexture(file, 2, 32, 32, seed: 7);
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12);
            sprite.m_RD.alphaTexture = Pointer<Texture2D>(file, 2);

            using var image = sprite.GetImage();
            AssertImage(ExpectedMasked(texture, alphaTexture, 4, 6, 16, 12), 16, 12, image);

            // --no_alpha_mask / the setting off: the alpha texture is left alone
            using var unmasked = sprite.GetImage(alphaMask: false);
            AssertImage(Expected(texture, 4, 6, 16, 12), 16, 12, unmasked);
        }

        [Fact]
        public void SpriteInAnAtlasTakesTheAtlasEntrysAlphaTexture()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var atlasTexture = AddTexture(file, 2, 64, 64, seed: 2);
            var atlasAlpha = AddTexture(file, 3, 64, 64, seed: 3);
            AddTexture(file, 4, 32, 32, seed: 4);
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12);
            sprite.m_RD.alphaTexture = Pointer<Texture2D>(file, 4);
            var entry = AtlasData(file, 2, Rect(40, 20, 16, 12));
            entry.alphaTexture = Pointer<Texture2D>(file, 3);
            PackInAtlas(file, sprite, new Dictionary<KeyValuePair<Guid, long>, SpriteAtlasData> { [sprite.m_RenderDataKey] = entry });

            using var image = sprite.GetImage();
            AssertImage(ExpectedMasked(atlasTexture, atlasAlpha, 40, 20, 16, 12), 16, 12, image);
        }

        [Fact]
        public void AlphaTextureOfAnotherSizeIsScaledToTheTexture()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var alphaData = new byte[16 * 16 * 4];
            for (var i = 0; i < 16 * 16; i++)
            {
                alphaData[i * 4] = 77;
                alphaData[i * 4 + 1] = 77;
                alphaData[i * 4 + 2] = 77;
                alphaData[i * 4 + 3] = 255;
            }
            var alphaTexture = AddTexture(file, 2, 16, 16);
            alphaTexture.image_data = new ResourceReader(new BinaryReader(new MemoryStream(alphaData)), 0, alphaData.Length);
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12);
            sprite.m_RD.alphaTexture = Pointer<Texture2D>(file, 2);

            using var image = sprite.GetImage();
            var expected = Expected(texture, 4, 6, 16, 12);
            for (var i = 0; i < expected.Length; i++)
            {
                expected[i].A = 77;
            }
            AssertImage(expected, 16, 12, image);
        }

        [Fact]
        public void SpriteWithoutAnAlphaTextureIsTheSameByteForByteWithTheMaskOnOrOff()
        {
            // Sprites with no alpha texture (PathID 0), or one that is not loaded, export as they did before the option
            var file = MakeFile();
            var texture = AddTexture(file, 1, 64, 64);
            var sprite = MakeSprite(file, texture, 7, 9, 32, 32, SpriteMeshType.Tight);
            SetMesh(sprite, new[] { new Vector2(0, 0), new Vector2(32, 0), new Vector2(32, 10), new Vector2(10, 10), new Vector2(10, 24), new Vector2(0, 24) },
                null, new[] { 0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 5 });

            using var off = sprite.GetImage(alphaMask: false);
            using var on = sprite.GetImage(alphaMask: true);
            Assert.Equal(Png(off), Png(on));

            sprite.m_RD.alphaTexture = Pointer<Texture2D>(file, 99);
            using var missing = sprite.GetImage(alphaMask: true);
            Assert.Equal(Png(off), Png(missing));
        }

        // ---- keeping the sprite's own size (AssetStudioMod 79d192a) ----

        // A 24x20 sprite whose 16x12 texture rect starts 3 px from its left and 5 px from its bottom: Unity trimmed
        // the transparent border around it when it packed it
        private static Sprite TrimmedSprite(SerializedFile file, Texture2D texture)
        {
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12);
            sprite.m_Rect = Rect(0, 0, 24, 20);
            sprite.m_RD.textureRectOffset = new Vector2(3, 5);
            SetQuad(sprite);
            return sprite;
        }

        [Fact]
        public void TrimmedSpriteIsItsTextureRectByDefault()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var sprite = TrimmedSprite(file, texture);

            using var image = sprite.GetImage();
            AssertImage(Expected(texture, 4, 6, 16, 12), 16, 12, image);
        }

        [Fact]
        public void KeepSizePutsTheTrimmedSpriteWhereItSitsInItsRect()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var sprite = TrimmedSprite(file, texture);

            using var image = sprite.GetImage(keepSize: true);
            // Rows top-down: the trimmed rect's top is 20 - 5 - 12 = 3 rows down; everything around it is transparent
            var trimmed = Expected(texture, 4, 6, 16, 12);
            var expected = new Bgra32[24 * 20];
            for (var row = 0; row < 12; row++)
            {
                for (var x = 0; x < 16; x++)
                {
                    expected[(3 + row) * 24 + 3 + x] = trimmed[row * 16 + x];
                }
            }
            AssertImage(expected, 24, 20, image);
        }

        [Fact]
        public void KeepSizeChangesNothingForASpriteThatWasNotTrimmed()
        {
            var file = MakeFile();
            var texture = AddTexture(file, 1, 32, 32);
            var sprite = MakeSprite(file, texture, 4, 6, 16, 12);

            using var plain = sprite.GetImage();
            using var kept = sprite.GetImage(keepSize: true);
            Assert.Equal(Png(plain), Png(kept));
        }
    }
}
