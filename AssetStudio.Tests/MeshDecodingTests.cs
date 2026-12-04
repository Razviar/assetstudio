using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // Mesh objects written byte by byte in Unity 6000.0's layout (Marvel Snap's), read by the Mesh reader
    [Collection(nameof(LogCapture))]
    public class MeshDecodingTests
    {
        private const byte Float = 0;   // VertexFormat.Float
        private const byte UInt32 = 10; // VertexFormat.UInt32

        private sealed class Bytes
        {
            private readonly MemoryStream ms = new();
            private readonly BinaryWriter w;

            public Bytes() => w = new BinaryWriter(ms);

            public Bytes Int(int v) { w.Write(v); return this; }
            public Bytes UInt(uint v) { w.Write(v); return this; }
            public Bytes Long(long v) { w.Write(v); return this; }
            public Bytes Float(float v) { w.Write(v); return this; }
            public Bytes Byte(byte v) { w.Write(v); return this; }
            public Bytes Raw(byte[] v) { w.Write(v); return this; }
            public Bytes Floats(int count) { for (var i = 0; i < count; i++) w.Write(0f); return this; }

            public Bytes Align()
            {
                while (ms.Position % 4 != 0)
                    w.Write((byte)0);
                return this;
            }

            public Bytes Str(string s)
            {
                var b = Encoding.UTF8.GetBytes(s);
                return Int(b.Length).Raw(b).Align();
            }

            public byte[] ToArray() => ms.ToArray();
        }

        private sealed class Spec
        {
            public string Name = "test";
            public List<(uint firstByte, uint indexCount, GfxPrimitiveType topology)> SubMeshes = new();
            public int IndexFormat; // 0: 16-bit, 1: 32-bit
            public uint[] Indices = Array.Empty<uint>();
            public uint VertexCount = 3;
            // channel number -> (offset in stream 0, format, dimension)
            public Dictionary<int, (byte offset, byte format, byte dimension)> Channels = new() { [0] = (0, Float, 3) };
            public byte[] VertexData = new byte[3 * 12];
            // m_CompressedMesh.m_Triangles
            public (uint numItems, byte bitSize, byte[] data) Triangles = (0, 0, Array.Empty<byte>());
        }

        private static Bytes EmptyPackedFloats(Bytes b) => b.UInt(0).Float(0).Float(0).Int(0).Align().Byte(0).Align();

        private static Bytes PackedInts(Bytes b, uint numItems, byte bitSize, byte[] data) =>
            b.UInt(numItems).Int(data.Length).Raw(data).Align().Byte(bitSize).Align();

        private static byte[] Write(Spec spec)
        {
            var b = new Bytes().Str(spec.Name);

            b.Int(spec.SubMeshes.Count);
            foreach (var (firstByte, indexCount, topology) in spec.SubMeshes)
            {
                b.UInt(firstByte).UInt(indexCount).Int((int)topology)
                    .UInt(0)                    // baseVertex
                    .UInt(0).UInt(spec.VertexCount) // firstVertex, vertexCount
                    .Floats(6);                 // localAABB
            }

            b.Int(0).Int(0).Int(0).Int(0);      // blend shapes: vertices, shapes, channels, fullWeights
            b.Int(0).Int(0).UInt(0);            // m_BindPose, m_BoneNameHashes, m_RootBoneNameHash
            b.Int(0).Int(0);                    // m_BonesAABB, m_VariableBoneCountWeights
            b.Byte(0).Byte(1).Byte(1).Byte(1).Align(); // m_MeshCompression, m_IsReadable, m_KeepVertices, m_KeepIndices

            b.Int(spec.IndexFormat);
            if (spec.IndexFormat == 0)
            {
                b.Int(spec.Indices.Length * 2);
                foreach (var index in spec.Indices)
                    b.Raw(BitConverter.GetBytes((ushort)index));
                b.Align();
            }
            else
            {
                b.Int(spec.Indices.Length * 4);
                foreach (var index in spec.Indices)
                    b.UInt(index);
            }

            // m_VertexData: every channel in stream 0
            b.UInt(spec.VertexCount).Int(14);
            for (var chn = 0; chn < 14; chn++)
            {
                if (spec.Channels.TryGetValue(chn, out var c))
                    b.Byte(0).Byte(c.offset).Byte(c.format).Byte(c.dimension);
                else
                    b.Byte(0).Byte(0).Byte(0).Byte(0);
            }
            b.Int(spec.VertexData.Length).Raw(spec.VertexData).Align();

            // m_CompressedMesh: all empty but m_Triangles
            EmptyPackedFloats(b);                  // m_Vertices
            EmptyPackedFloats(b);                  // m_UV
            EmptyPackedFloats(b);                  // m_Normals
            EmptyPackedFloats(b);                  // m_Tangents
            PackedInts(b, 0, 0, Array.Empty<byte>()); // m_Weights
            PackedInts(b, 0, 0, Array.Empty<byte>()); // m_NormalSigns
            PackedInts(b, 0, 0, Array.Empty<byte>()); // m_TangentSigns
            EmptyPackedFloats(b);                  // m_FloatColors
            PackedInts(b, 0, 0, Array.Empty<byte>()); // m_BoneIndices
            PackedInts(b, spec.Triangles.numItems, spec.Triangles.bitSize, spec.Triangles.data);
            b.UInt(0);                             // m_UVInfo

            b.Floats(6);                           // m_LocalAABB
            b.Int(0).Int(0);                       // m_MeshUsageFlags, m_CookingOptions
            b.Int(0).Align().Int(0).Align();       // m_BakedConvexCollisionMesh, m_BakedTriangleCollisionMesh
            b.Float(0).Float(0);                   // m_MeshMetrics
            b.Align().Long(0).UInt(0).Str("");     // m_StreamData: nothing streamed
            return b.ToArray();
        }

        private static Mesh Read(Spec spec)
        {
            var bytes = Write(spec);
            var assetsFile = (SerializedFile)RuntimeHelpers.GetUninitializedObject(typeof(SerializedFile));
            assetsFile.SetVersion("6000.0.58f2");
            assetsFile.header = new SerializedFileHeader { m_Version = SerializedFileFormatVersion.LargeFilesSupport };
            assetsFile.m_TargetPlatform = BuildTarget.StandaloneWindows64;
            assetsFile.game = GameManager.GetGame(GameType.Normal);
            var objectInfo = new ObjectInfo { byteStart = 0, byteSize = (uint)bytes.Length, classID = (int)ClassIDType.Mesh, m_PathID = 1 };
            var stream = new EndianBinaryReader(new MemoryStream(bytes), EndianType.LittleEndian);
            var reader = new ObjectReader(stream, assetsFile, objectInfo, assetsFile.game);
            var mesh = new Mesh(reader);
            Assert.Equal(bytes.Length, reader.Position); // every field read, no more
            return mesh;
        }

        // Values packed LSB first, bitSize bits each, as Unity's PackedBitVector holds them
        private static byte[] Pack(byte bitSize, params uint[] values)
        {
            var data = new byte[(values.Length * bitSize + 7) / 8];
            var pos = 0;
            foreach (var v in values)
            {
                for (var bit = 0; bit < bitSize; bit++, pos++)
                {
                    if (((v >> bit) & 1) != 0)
                        data[pos / 8] |= (byte)(1 << (pos % 8));
                }
            }
            return data;
        }

        private static byte[] Vertices(int count, Func<int, byte[]> perVertex) =>
            Enumerable.Range(0, count).SelectMany(perVertex).ToArray();

        private static byte[] Floats(params float[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();

        // --- Skin: the weight channel left out ---

        [Fact]
        public void BlendIndicesWithoutWeights_OneBonePerVertex_WeighOne()
        {
            // Unity leaves out the weight channel when every vertex follows one bone: blend indices only, dimension 1
            using var log = new LogCapture();
            var mesh = Read(new Spec
            {
                SubMeshes = { (0, 3, GfxPrimitiveType.Triangles) },
                Indices = new uint[] { 0, 1, 2 },
                Channels = { [0] = (0, Float, 3), [13] = (12, UInt32, 1) },
                VertexData = Vertices(3, v => Floats(v, 0, 0).Concat(BitConverter.GetBytes(v + 4)).ToArray()),
            });

            Assert.Equal(3, mesh.m_Skin.Count);
            for (var v = 0; v < 3; v++)
            {
                Assert.Equal(new[] { 1f, 0f, 0f, 0f }, mesh.m_Skin[v].weight);
                Assert.Equal(new[] { v + 4, 0, 0, 0 }, mesh.m_Skin[v].boneIndex);
            }
        }

        [Fact]
        public void BlendIndicesWithWeights_ReadTheStoredWeights()
        {
            using var log = new LogCapture();
            var mesh = Read(new Spec
            {
                SubMeshes = { (0, 3, GfxPrimitiveType.Triangles) },
                Indices = new uint[] { 0, 1, 2 },
                Channels = { [0] = (0, Float, 3), [12] = (12, Float, 2), [13] = (20, UInt32, 2) },
                VertexData = Vertices(3, v => Floats(v, 0, 0, 0.25f, 0.75f)
                    .Concat(BitConverter.GetBytes(1)).Concat(BitConverter.GetBytes(2)).ToArray()),
            });

            foreach (var skin in mesh.m_Skin)
            {
                Assert.Equal(new[] { 0.25f, 0.75f, 0f, 0f }, skin.weight);
                Assert.Equal(new[] { 1, 2, 0, 0 }, skin.boneIndex);
            }
        }

        // --- Submeshes without faces ---

        [Theory]
        [InlineData(GfxPrimitiveType.Lines)]
        [InlineData(GfxPrimitiveType.LineStrip)]
        [InlineData(GfxPrimitiveType.Points)]
        public void LinesOrPointsSubmesh_IsLeftEmpty_AndTheTrianglesStay(GfxPrimitiveType topology)
        {
            // This used to throw "Submesh topology is lines or points", and the whole Mesh failed to load
            using var log = new LogCapture();
            var mesh = Read(new Spec
            {
                SubMeshes = { (0, 3, GfxPrimitiveType.Triangles), (6, 2, topology) },
                Indices = new uint[] { 0, 1, 2, 1, 2 },
            });

            Assert.Equal(new uint[] { 0, 1, 2 }, mesh.m_Indices);
            Assert.Equal(3u, mesh.m_SubMeshes[0].indexCount);
            Assert.Equal(0u, mesh.m_SubMeshes[1].indexCount);
            Assert.Contains(log.Of(LoggerEvent.Warning), x => x.Contains("\"test\"") && x.Contains("submesh 1") && x.Contains(topology.ToString()));
        }

        [Fact]
        public void NoIndexBuffer_WhileSubmeshesCountIndices_ReadsWithoutFaces()
        {
            // An empty index buffer used to throw IndexOutOfRange in GetTriangles
            using var log = new LogCapture();
            var mesh = Read(new Spec
            {
                SubMeshes = { (0, 3, GfxPrimitiveType.Triangles), (6, 3, GfxPrimitiveType.Triangles) },
            });

            Assert.Empty(mesh.m_Indices);
            Assert.All(mesh.m_SubMeshes, x => Assert.Equal(0u, x.indexCount));
            Assert.Equal(3, mesh.m_VertexCount);
            Assert.Contains(log.Of(LoggerEvent.Warning), x => x.Contains("\"test\"") && x.Contains("no index buffer"));
        }

        [Fact]
        public void NoIndexBuffer_AndNoIndicesCounted_IsQuiet()
        {
            using var log = new LogCapture();
            var mesh = Read(new Spec
            {
                SubMeshes = { (0, 0, GfxPrimitiveType.Triangles) },
            });

            Assert.Empty(mesh.m_Indices);
            Assert.Empty(log.Of(LoggerEvent.Warning));
        }

        // --- Compressed index buffer of a mesh with 32-bit indices (AssetStudioMod issue 147) ---

        private static uint[] OldReading(Mesh mesh)
        {
            // What the reader did before for every compressed index buffer: unpack m_Triangles item by item
            var compressed = (CompressedMesh)typeof(Mesh).GetField("m_CompressedMesh", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(mesh);
            return Array.ConvertAll(compressed.m_Triangles.UnpackInts(), x => (uint)x);
        }

        [Fact]
        public void CompressedIndices_32Bit_KeptAsRawBytes_ReadAsWholeIndices()
        {
            // Three 32-bit indices stored as their bytes, counted as six 16-bit items: twice the index count
            using var log = new LogCapture();
            var raw = new uint[] { 0, 1, 65538 }.SelectMany(BitConverter.GetBytes).ToArray();
            var mesh = Read(new Spec
            {
                SubMeshes = { (0, 3, GfxPrimitiveType.Triangles) },
                IndexFormat = 1,
                Triangles = (6, 16, raw),
            });

            Assert.Equal(new uint[] { 0, 1, 65538 }, mesh.m_Indices);
            // The old reading took each 16-bit half for an index
            Assert.Equal(new uint[] { 0, 0, 1, 0, 2, 1 }, OldReading(mesh));
        }

        [Fact]
        public void CompressedIndices_32Bit_PackedOnePerIndex_ReadAsBefore()
        {
            // Unity's own packing: one item per index, as many bits as the largest index needs
            using var log = new LogCapture();
            var mesh = Read(new Spec
            {
                SubMeshes = { (0, 3, GfxPrimitiveType.Triangles) },
                IndexFormat = 1,
                Triangles = (3, 17, Pack(17, 0, 1, 65538)),
            });

            Assert.Equal(new uint[] { 0, 1, 65538 }, mesh.m_Indices);
            Assert.Equal(new uint[] { 0, 1, 65538 }, OldReading(mesh));
        }

        [Fact]
        public void CompressedIndices_16Bit_TwiceTheIndexCount_ReadAsBefore()
        {
            // With 16-bit indices the item count never means raw 32-bit bytes: the first items are the indices
            using var log = new LogCapture();
            var mesh = Read(new Spec
            {
                SubMeshes = { (0, 3, GfxPrimitiveType.Triangles) },
                IndexFormat = 0,
                Triangles = (6, 16, Pack(16, 2, 1, 0, 0, 0, 0)),
            });

            Assert.Equal(new uint[] { 2, 1, 0 }, mesh.m_Indices);
            Assert.Equal(new uint[] { 2, 1, 0, 0, 0, 0 }, OldReading(mesh));
        }
    }
}
