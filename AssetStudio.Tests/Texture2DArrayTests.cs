using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using Newtonsoft.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace AssetStudio.Tests
{
    // Texture2DArray objects written by hand in each Unity layout: read by version, from the type tree when the
    // version's layout does not fit, and cut into slices
    public class Texture2DArrayTests
    {
        private const int Align = 0x4000;

        // Which fields a layout has, by Unity version (see Texture2DArray.ReadByVersion)
        public sealed record Layout(
            bool FallbackFormat,     // Texture: m_ForcedFallbackFormat, m_DownscaleFallback (2017.3 to 2023.1)
            bool AlphaOptional,      // Texture: m_IsAlphaChannelOptional (2020.2 on)
            bool FormatFirst,        // m_ColorSpace and m_Format before the size (2019 on)
            bool MipsStripped,       // 2023.2 on
            bool UsageMode,          // 2020.2 on
            bool MipmapLimit,        // m_IgnoreMipmapLimit, m_MipmapLimitGroupName (after 2023.2)
            bool LongStreamOffset);  // StreamingInfo.offset is 64-bit (2020 on)

        private static readonly Layout Unity2018 = new(true, false, false, false, false, false, false);
        private static readonly Layout Unity2022 = new(true, true, true, false, true, false, true);
        private static readonly Layout Unity6 = new(false, true, true, true, true, true, true);

        // 2x1 RGBA32 slices, each pixel its own colour
        private static byte[] SliceData(int slices)
        {
            var data = new byte[slices * 8];
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i * 7 + 3);
            }
            return data;
        }

        private sealed class Writer
        {
            private readonly MemoryStream ms = new();
            private readonly BinaryWriter w;
            public Writer() => w = new BinaryWriter(ms);
            public Writer Int(int v) { w.Write(v); return this; }
            public Writer UInt(uint v) { w.Write(v); return this; }
            public Writer Long(long v) { w.Write(v); return this; }
            public Writer Float(float v) { w.Write(v); return this; }
            public Writer Bool(bool v) { w.Write(v); return this; }
            public Writer Bytes(byte[] b) { w.Write(b); return this; }
            public Writer AlignTo4() { while (ms.Position % 4 != 0) w.Write((byte)0); return this; }
            public Writer Str(string s) { var b = Encoding.UTF8.GetBytes(s); w.Write(b.Length); w.Write(b); return AlignTo4(); }
            public byte[] ToArray() => ms.ToArray();
        }

        private static byte[] Write(Layout layout, string name, GraphicsFormat format, int width, int height, byte[] data, int depth)
        {
            var b = new Writer().Str(name);
            if (layout.FallbackFormat) b.Int(4).Bool(true);
            if (layout.AlphaOptional) b.Bool(false);
            b.AlignTo4();
            if (layout.FormatFirst) b.Int(1).Int((int)format);
            b.Int(width).Int(height).Int(depth);
            if (!layout.FormatFirst) b.Int((int)format);
            b.Int(1);                                                       // m_MipCount
            if (layout.MipsStripped) b.Int(0);
            b.UInt((uint)data.Length);                                      // m_DataSize
            b.Int(1).Int(2).Float(0.5f).Int(1).Int(1).Int(1);               // m_TextureSettings, wrap clamp
            if (!layout.FormatFirst) b.Int(1);                              // m_ColorSpace
            if (layout.UsageMode) b.Int(0);
            b.Bool(true);                                                   // m_IsReadable
            if (layout.MipmapLimit) b.Bool(false).AlignTo4().Str("");
            b.AlignTo4();
            b.Int(data.Length).Bytes(data).AlignTo4();                      // image data
            if (layout.LongStreamOffset) b.Long(0); else b.UInt(0);         // m_StreamData: nothing streamed
            return b.UInt(0).Str("").ToArray();
        }

        private static List<TypeTreeNode> Tree(Layout layout)
        {
            var nodes = new List<TypeTreeNode>();
            void Node(int level, string type, string name, int metaFlag = 0) =>
                nodes.Add(new TypeTreeNode { m_Level = level, m_Type = type, m_Name = name, m_MetaFlag = metaFlag });
            void String(int level, string name)
            {
                Node(level, "string", name, Align);
                Node(level + 1, "Array", "Array", Align);
                Node(level + 2, "int", "size");
                Node(level + 2, "char", "data");
            }
            Node(0, "Texture2DArray", "Base");
            String(1, "m_Name");
            if (layout.FallbackFormat)
            {
                Node(1, "int", "m_ForcedFallbackFormat");
                Node(1, "bool", "m_DownscaleFallback", layout.AlphaOptional ? 0 : Align);
            }
            if (layout.AlphaOptional) Node(1, "bool", "m_IsAlphaChannelOptional", Align);
            if (layout.FormatFirst)
            {
                Node(1, "int", "m_ColorSpace");
                Node(1, "int", "m_Format");
            }
            Node(1, "int", "m_Width");
            Node(1, "int", "m_Height");
            Node(1, "int", "m_Depth");
            if (!layout.FormatFirst) Node(1, "int", "m_Format");
            Node(1, "int", "m_MipCount");
            if (layout.MipsStripped) Node(1, "int", "m_MipsStripped");
            Node(1, "unsigned int", "m_DataSize");
            Node(1, "GLTextureSettings", "m_TextureSettings");
            Node(2, "int", "m_FilterMode");
            Node(2, "int", "m_Aniso");
            Node(2, "float", "m_MipBias");
            Node(2, "int", "m_WrapU");
            Node(2, "int", "m_WrapV");
            Node(2, "int", "m_WrapW");
            if (!layout.FormatFirst) Node(1, "int", "m_ColorSpace");
            if (layout.UsageMode) Node(1, "int", "m_UsageMode");
            if (layout.MipmapLimit)
            {
                Node(1, "bool", "m_IsReadable");
                Node(1, "bool", "m_IgnoreMipmapLimit", Align);
                String(1, "m_MipmapLimitGroupName");
            }
            else
            {
                Node(1, "bool", "m_IsReadable", Align);
            }
            Node(1, "TypelessData", "image data", Align);
            Node(2, "int", "size");
            Node(2, "UInt8", "data");
            Node(1, "StreamingInfo", "m_StreamData");
            Node(2, layout.LongStreamOffset ? "UInt64" : "unsigned int", "offset");
            Node(2, "unsigned int", "size");
            String(2, "path");
            return nodes;
        }

        private static Texture2DArray Read(byte[] bytes, string unityVersion, List<TypeTreeNode> tree = null)
        {
            var assetsFile = (SerializedFile)RuntimeHelpers.GetUninitializedObject(typeof(SerializedFile));
            assetsFile.version = new[] { 0, 0, 0, 0 };
            assetsFile.SetVersion(unityVersion);
            assetsFile.header = new SerializedFileHeader { m_Version = SerializedFileFormatVersion.LargeFilesSupport };
            assetsFile.m_TargetPlatform = BuildTarget.StandaloneWindows64;
            assetsFile.game = GameManager.GetGame(GameType.Normal);
            var objectInfo = new ObjectInfo
            {
                byteStart = 0,
                byteSize = (uint)bytes.Length,
                classID = (int)ClassIDType.Texture2DArray,
                m_PathID = 7,
                serializedType = tree == null ? null : new SerializedType { classID = (int)ClassIDType.Texture2DArray, m_Type = new TypeTree { m_Nodes = tree } },
            };
            var stream = new EndianBinaryReader(new MemoryStream(bytes), EndianType.LittleEndian);
            var reader = new ObjectReader(stream, assetsFile, objectInfo, assetsFile.game);
            return new Texture2DArray(reader);
        }

        private static byte[] Pixels(Image<Bgra32> image)
        {
            var bytes = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(bytes);
            return bytes;
        }

        private static void AssertSlices(Texture2DArray array, byte[] data)
        {
            Assert.Equal(8, array.SliceSize);
            for (var i = 0; i < array.m_Depth; i++)
            {
                using var image = array.ConvertSliceToImage(i, false);
                Assert.NotNull(image);
                Assert.Equal(2, image.Width);
                Assert.Equal(1, image.Height);
                // RGBA32 in, BGRA out
                var expected = new byte[8];
                for (var p = 0; p < 2; p++)
                {
                    var src = i * 8 + p * 4;
                    expected[p * 4] = data[src + 2];
                    expected[p * 4 + 1] = data[src + 1];
                    expected[p * 4 + 2] = data[src];
                    expected[p * 4 + 3] = data[src + 3];
                }
                Assert.Equal(expected, Pixels(image));
            }
        }

        public static IEnumerable<object[]> Layouts() => new[]
        {
            new object[] { "2018.4.36f1", Unity2018 },
            new object[] { "2022.3.10f1", Unity2022 },
            new object[] { "6000.0.58f2", Unity6 },
        };

        [Theory]
        [MemberData(nameof(Layouts))]
        public void ReadsEachVersionsLayout(string unityVersion, Layout layout)
        {
            var data = SliceData(3);
            var array = Read(Write(layout, "Terrain", GraphicsFormat.R8G8B8A8_UNorm, 2, 1, data, 3), unityVersion);
            Assert.False(array.ReadFromTypeTree);
            Assert.Equal("Terrain", array.m_Name);
            Assert.Equal((2, 1, 3), (array.m_Width, array.m_Height, array.m_Depth));
            Assert.Equal(GraphicsFormat.R8G8B8A8_UNorm, array.m_Format);
            Assert.Equal(1, array.m_ColorSpace);
            Assert.Equal((uint)data.Length, array.m_DataSize);
            Assert.Equal(1, array.m_TextureSettings.m_WrapMode);
            AssertSlices(array, data);
        }

        [Fact]
        public void LayoutThatDoesNotFitTheVersion_IsReadFromTheTypeTree()
        {
            // a Unity 6 object in a file whose version says 2022.3, as a version gate that is wrong would read it
            var data = SliceData(2);
            var array = Read(Write(Unity6, "Clouds", GraphicsFormat.R8G8B8A8_SRGB, 2, 1, data, 2), "2022.3.10f1", Tree(Unity6));
            Assert.True(array.ReadFromTypeTree);
            Assert.Equal((2, 1, 2), (array.m_Width, array.m_Height, array.m_Depth));
            Assert.Equal(GraphicsFormat.R8G8B8A8_SRGB, array.m_Format);
            Assert.Equal(1, array.m_TextureSettings.m_WrapMode);
            AssertSlices(array, data);
        }

        [Fact]
        public void StrippedVersion_IsReadFromTheTypeTree()
        {
            var data = SliceData(2);
            var array = Read(Write(Unity2022, "Clouds", GraphicsFormat.R8G8B8A8_UNorm, 2, 1, data, 2), "0.0.0", Tree(Unity2022));
            Assert.True(array.ReadFromTypeTree);
            Assert.Equal((2, 1, 2), (array.m_Width, array.m_Height, array.m_Depth));
            AssertSlices(array, data);
        }

        [Fact]
        public void LayoutThatFits_IgnoresTheTypeTree()
        {
            var data = SliceData(2);
            var array = Read(Write(Unity2022, "Clouds", GraphicsFormat.R8G8B8A8_UNorm, 2, 1, data, 2), "2022.3.10f1", Tree(Unity2022));
            Assert.False(array.ReadFromTypeTree);
            AssertSlices(array, data);
        }

        [Fact]
        public void ImageDataPastTheObjectsEnd_WithoutATypeTree_IsAnError()
        {
            var bytes = Write(Unity2022, "Clouds", GraphicsFormat.R8G8B8A8_UNorm, 2, 1, SliceData(2), 2);
            var cut = bytes[..(bytes.Length - 20)];
            var e = Assert.Throws<InvalidDataException>(() => Read(cut, "2022.3.10f1"));
            Assert.Contains("no type tree", e.Message);
        }

        [Fact]
        public void LayoutThatEndsEarly_WithoutATypeTree_IsKept()
        {
            // bytes after the fields this version has (a field of a later Unity, say): its fields are still read
            var data = SliceData(2);
            var bytes = Write(Unity2022, "Clouds", GraphicsFormat.R8G8B8A8_UNorm, 2, 1, data, 2);
            var longer = new byte[bytes.Length + 4];
            bytes.CopyTo(longer, 0);
            var array = Read(longer, "2022.3.10f1");
            Assert.False(array.ReadFromTypeTree);
            AssertSlices(array, data);
        }

        [Fact]
        public void FormatWithoutATextureFormat_GivesNoImage()
        {
            var data = SliceData(1);
            var array = Read(Write(Unity2022, "Depth", GraphicsFormat.D32_SFloat, 2, 1, data, 1), "2022.3.10f1");
            Assert.Null(array.ConvertSliceToImage(0, false));
            Assert.Throws<ArgumentOutOfRangeException>(() => array.ConvertSliceToImage(1, false));
        }

        [Theory]
        [InlineData(FileNameFormat.Name, 0, "Terrain_0")]
        [InlineData(FileNameFormat.Name, 11, "Terrain_11")]
        [InlineData(FileNameFormat.Name_PathID, 2, "Terrain @7_2")]
        [InlineData(FileNameFormat.PathID, 2, "7_2")]
        public void Slices_AreNamedAfterTheArrayAndTheirIndexFrom0(FileNameFormat format, int index, string expected)
        {
            Assert.Equal(expected, ExportPaths.SliceFileName("Terrain", 7, format, index, ".png"));
        }

        [Fact]
        public void SliceName_TooLong_IsCutAndKeepsItsIndex()
        {
            var name = ExportPaths.SliceFileName(new string('a', 300), 7, FileNameFormat.Name, 3, ".png");
            Assert.EndsWith("_3", name);
            Assert.True((name + ".png").Length <= ExportPaths.MaxNameLength);
        }

        [Fact]
        public void ResourceReaderSlice_ReadsItsPartOnly()
        {
            var bytes = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
            var whole = new ResourceReader(new BinaryReader(new MemoryStream(bytes)), 1, 8);
            Assert.Equal(new byte[] { 4, 5, 6 }, whole.Slice(2, 3).GetData());
            Assert.Throws<ArgumentOutOfRangeException>(() => whole.Slice(6, 3));
        }

        [Theory]
        [InlineData(GraphicsFormat.RGBA_DXT1_SRGB, 96)]
        [InlineData(GraphicsFormat.B8G8R8_SRGB, 56)]
        [InlineData(GraphicsFormat.D16_UNorm, 90)]
        [InlineData(GraphicsFormat.RG_BC5_UNorm, 104)]
        [InlineData(GraphicsFormat.RGBA_ASTC12X12_UNorm, 140)]
        [InlineData(GraphicsFormat.VideoAuto, 144)]
        [InlineData(GraphicsFormat.RGBA_ASTC4X4_UFloat, 145)]
        public void GraphicsFormat_HasUnitysValues(GraphicsFormat format, int value)
        {
            Assert.Equal(value, (int)format);
        }

        [Theory]
        [InlineData(GraphicsFormat.R8G8B8A8_SRGB, TextureFormat.RGBA32)]
        [InlineData(GraphicsFormat.R8G8B8A8_SNorm, TextureFormat.RGBA32_SIGNED)]
        [InlineData(GraphicsFormat.R16G16_UNorm, TextureFormat.RG32)]
        [InlineData(GraphicsFormat.B8G8R8A8_UNorm, TextureFormat.BGRA32)]
        [InlineData(GraphicsFormat.RGBA_DXT5_UNorm, TextureFormat.DXT5)]
        [InlineData(GraphicsFormat.RG_BC5_UNorm, TextureFormat.BC5)]
        [InlineData(GraphicsFormat.RGBA_BC7_SRGB, TextureFormat.BC7)]
        [InlineData(GraphicsFormat.RGBA_ETC2_SRGB, TextureFormat.ETC2_RGBA8)]
        [InlineData(GraphicsFormat.RGBA_ASTC6X6_SRGB, TextureFormat.ASTC_RGBA_6x6)]
        [InlineData(GraphicsFormat.RGBA_ASTC6X6_UFloat, TextureFormat.ASTC_HDR_6x6)]
        public void GraphicsFormat_MapsToTheTextureFormatOfItsLayout(GraphicsFormat format, TextureFormat expected)
        {
            Assert.True(format.TryGetTextureFormat(out var textureFormat));
            Assert.Equal(expected, textureFormat);
        }

        [Theory]
        [InlineData(GraphicsFormat.None)]
        [InlineData(GraphicsFormat.D24_UNorm_S8_UInt)]
        [InlineData(GraphicsFormat.RG_BC5_SNorm)]
        [InlineData(GraphicsFormat.A2B10G10R10_UNormPack32)]
        public void GraphicsFormat_WithoutATextureFormat_SaysSo(GraphicsFormat format)
        {
            Assert.False(format.TryGetTextureFormat(out _));
        }

        [Fact]
        public void SavedTypeOptions_GetTypesAddedToTheDefaults()
        {
            var defaults = "{\"Texture2D\":{\"Item1\":true,\"Item2\":true},\"Texture2DArray\":{\"Item1\":true,\"Item2\":true}}";
            var saved = "{\"Texture2D\":{\"Item1\":true,\"Item2\":false}}";
            var merged = JsonConvert.DeserializeObject<Dictionary<ClassIDType, (bool, bool)>>(TypeFlags.AddMissingTypes(saved, defaults));
            Assert.Equal((true, false), merged[ClassIDType.Texture2D]);
            Assert.Equal((true, true), merged[ClassIDType.Texture2DArray]);
        }

        [Fact]
        public void SavedTypeOptions_ThatHaveEveryType_StayAsTheyWere()
        {
            var defaults = "{\"Texture2D\":{\"Item1\":true,\"Item2\":true},\"Texture2DArray\":{\"Item1\":true,\"Item2\":true}}";
            var saved = "{\"Texture2D\":{\"Item1\":true,\"Item2\":true},\"Texture2DArray\":{\"Item1\":false,\"Item2\":false}}";
            Assert.Same(saved, TypeFlags.AddMissingTypes(saved, defaults));
            Assert.Equal("not json", TypeFlags.AddMissingTypes("not json", defaults));
        }
    }
}
