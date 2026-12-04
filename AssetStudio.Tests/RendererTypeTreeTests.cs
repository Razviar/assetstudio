using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // Renderers written byte by byte in Unity 6000.0's layout (Marvel Snap's), with the type tree that describes them.
    // The field-by-field reader comes first; an object it does not fit is read from the type tree (#4, #11).
    [Collection(nameof(LogCapture))]
    public class RendererTypeTreeTests
    {
        private const int Align = 0x4000;
        private const long ObjectStart = 8; // the object does not start at the stream's start
        private const string FellBack = "the built-in reader does not fit";

        // The values the rest of the code uses
        private sealed class Values
        {
            public long GameObject = 101;
            public int MaterialFileID = 1;
            public long[] Materials = { 201, 202 };
            public ushort FirstSubMesh = 3, SubMeshCount = 2;
            public long Mesh = 301;
            public long[] Bones = { 401, 402, 403 };
            public float[] Weights = { 0.25f, 1f };
            public long RootBone = 402;
            public float[] Center = { 1, 2, 3 };
            public float[] Extent = { 4, 5, 6 };
            public long AdditionalVertexStreams = 501;
        }

        // An object's bytes and the type tree nodes that describe them, written field by field
        private sealed class Builder
        {
            public readonly List<TypeTreeNode> Nodes = new();
            private readonly MemoryStream ms = new();
            private readonly BinaryWriter w;

            public Builder(string className)
            {
                w = new BinaryWriter(ms);
                Node(0, className, "Base", false, -1);
            }

            private void Node(int level, string type, string name, bool align, int byteSize) =>
                Nodes.Add(new TypeTreeNode { m_Level = level, m_Type = type, m_Name = name, m_MetaFlag = align ? Align : 0, m_ByteSize = byteSize });

            private Builder AlignBytes(bool align)
            {
                while (align && ms.Position % 4 != 0)
                    w.Write((byte)0);
                return this;
            }

            public Builder Byte(string name, byte v, bool align = false, string type = "UInt8")
            {
                Node(1, type, name, align, 1);
                w.Write(v);
                return AlignBytes(align);
            }

            public Builder Bool(string name, bool v, bool align = false) => Byte(name, (byte)(v ? 1 : 0), align, "bool");

            public Builder Short(string name, short v, bool align = false)
            {
                Node(1, "SInt16", name, align, 2);
                w.Write(v);
                return AlignBytes(align);
            }

            public Builder UShort(string name, ushort v)
            {
                Node(1, "UInt16", name, false, 2);
                w.Write(v);
                return this;
            }

            public Builder Int(string name, int v)
            {
                Node(1, "int", name, false, 4);
                w.Write(v);
                return this;
            }

            public Builder UInt(string name, uint v)
            {
                Node(1, "unsigned int", name, false, 4);
                w.Write(v);
                return this;
            }

            public Builder Floats(string name, string type, params float[] values)
            {
                Node(1, type, name, false, values.Length * 4);
                var axes = new[] { "x", "y", "z", "w" };
                for (var i = 0; i < values.Length; i++)
                {
                    Node(2, "float", axes[i], false, 4);
                    w.Write(values[i]);
                }
                return this;
            }

            private void PPtrNodes(int level, string target, string name, bool align)
            {
                Node(level, $"PPtr<{target}>", name, align, 12);
                Node(level + 1, "int", "m_FileID", false, 4);
                Node(level + 1, "SInt64", "m_PathID", false, 8);
            }

            public Builder PPtr(string target, string name, long pathID, int fileID = 0, bool align = false)
            {
                PPtrNodes(1, target, name, align);
                w.Write(fileID);
                w.Write(pathID);
                return AlignBytes(align);
            }

            public Builder PPtrs(string target, string name, long[] pathIDs, int fileID = 0, bool align = false)
            {
                Node(1, "vector", name, align, -1);
                Node(2, "Array", "Array", true, -1);
                Node(3, "int", "size", false, 4);
                PPtrNodes(3, target, "data", false);
                w.Write(pathIDs.Length);
                foreach (var pathID in pathIDs)
                {
                    w.Write(fileID);
                    w.Write(pathID);
                }
                return AlignBytes(align);
            }

            public Builder FloatArray(string name, float[] values)
            {
                Node(1, "vector", name, false, -1);
                Node(2, "Array", "Array", true, -1);
                Node(3, "int", "size", false, 4);
                Node(3, "float", "data", false, 4);
                w.Write(values.Length);
                foreach (var v in values)
                    w.Write(v);
                return this;
            }

            public Builder StaticBatchInfo(ushort firstSubMesh, ushort subMeshCount)
            {
                Node(1, "StaticBatchInfo", "m_StaticBatchInfo", false, 4);
                Node(2, "UInt16", "firstSubMesh", false, 2);
                Node(2, "UInt16", "subMeshCount", false, 2);
                w.Write(firstSubMesh);
                w.Write(subMeshCount);
                return this;
            }

            public Builder AABB(float[] center, float[] extent)
            {
                Node(1, "AABB", "m_AABB", false, 24);
                foreach (var (name, v) in new[] { ("m_Center", center), ("m_Extent", extent) })
                {
                    Node(2, "Vector3f", name, false, 12);
                    Node(3, "float", "x", false, 4);
                    Node(3, "float", "y", false, 4);
                    Node(3, "float", "z", false, 4);
                    w.Write(v[0]);
                    w.Write(v[1]);
                    w.Write(v[2]);
                }
                return this;
            }

            public byte[] ToArray() => ms.ToArray();
        }

        // Renderer's fields in Unity 6000.0; beforeMaterials adds fields there
        private static Builder RendererFields(string className, Values v, Action<Builder> beforeMaterials = null)
        {
            var b = new Builder(className)
                .PPtr("GameObject", "m_GameObject", v.GameObject)
                .Bool("m_Enabled", true)
                .Byte("m_CastShadows", 1).Byte("m_ReceiveShadows", 1).Byte("m_DynamicOccludee", 1)
                .Byte("m_StaticShadowCaster", 0).Byte("m_MotionVectors", 1).Byte("m_LightProbeUsage", 1)
                .Byte("m_ReflectionProbeUsage", 1).Byte("m_RayTracingMode", 2).Byte("m_RayTraceProcedural", 0)
                .Byte("m_RayTracingAccelStructBuildFlagsOverride", 0).Byte("m_RayTracingAccelStructBuildFlags", 1)
                .Byte("m_SmallMeshCulling", 1, align: true)
                .UInt("m_RenderingLayerMask", 1).Int("m_RendererPriority", 0)
                .UShort("m_LightmapIndex", 0xFFFF).UShort("m_LightmapIndexDynamic", 0xFFFF)
                .Floats("m_LightmapTilingOffset", "Vector4f", 1, 1, 0, 0)
                .Floats("m_LightmapTilingOffsetDynamic", "Vector4f", 1, 1, 0, 0);
            beforeMaterials?.Invoke(b);
            return b.PPtrs("Material", "m_Materials", v.Materials, v.MaterialFileID)
                .StaticBatchInfo(v.FirstSubMesh, v.SubMeshCount)
                .PPtr("Transform", "m_StaticBatchRoot", 0)
                .PPtr("Transform", "m_ProbeAnchor", 0)
                .PPtr("GameObject", "m_LightProbeVolumeOverride", 0, align: true)
                .Int("m_SortingLayerID", 0).Short("m_SortingLayer", 0).Short("m_SortingOrder", 0, align: true);
        }

        private static Builder SkinnedMeshRendererFields(Values v, Action<Builder> beforeMaterials = null, Action<Builder> beforeMesh = null)
        {
            var b = RendererFields("SkinnedMeshRenderer", v, beforeMaterials)
                .Int("m_Quality", 0).Bool("m_UpdateWhenOffscreen", false).Bool("m_SkinnedMotionVectors", true, align: true);
            beforeMesh?.Invoke(b);
            return b.PPtr("Mesh", "m_Mesh", v.Mesh)
                .PPtrs("Transform", "m_Bones", v.Bones, align: true)
                .FloatArray("m_BlendShapeWeights", v.Weights)
                .PPtr("Transform", "m_RootBone", v.RootBone)
                .AABB(v.Center, v.Extent)
                .Bool("m_DirtyAABB", false, align: true);
        }

        // A field of a game's own, which the field-by-field reader does not know
        private static void GameField(Builder b) => b.Int("m_GameField", 1000);

        private static ObjectReader Reader(ClassIDType classID, byte[] bytes, List<TypeTreeNode> nodes)
        {
            var assetsFile = (SerializedFile)RuntimeHelpers.GetUninitializedObject(typeof(SerializedFile));
            assetsFile.SetVersion("6000.0.58f2");
            assetsFile.header = new SerializedFileHeader { m_Version = SerializedFileFormatVersion.LargeFilesSupport };
            assetsFile.m_TargetPlatform = BuildTarget.StandaloneWindows64;
            assetsFile.game = GameManager.GetGame(GameType.Normal);
            assetsFile.fileName = "renderers";
            var serializedType = new SerializedType { classID = (int)classID };
            if (nodes != null)
                serializedType.m_Type = new TypeTree { m_Nodes = nodes };
            var objectInfo = new ObjectInfo { byteStart = ObjectStart, byteSize = (uint)bytes.Length, classID = (int)classID, m_PathID = 7, serializedType = serializedType };
            var stream = new EndianBinaryReader(new MemoryStream(new byte[ObjectStart].Concat(bytes).ToArray()), EndianType.LittleEndian);
            return new ObjectReader(stream, assetsFile, objectInfo, assetsFile.game);
        }

        private static ObjectReader Reader(ClassIDType classID, Builder bytes, Builder tree) =>
            Reader(classID, bytes.ToArray(), tree?.Nodes);

        private static void AssertRendererValues(Values v, Renderer r)
        {
            Assert.Equal(0, r.m_GameObject.m_FileID);
            Assert.Equal(v.GameObject, r.m_GameObject.m_PathID);
            Assert.Equal(v.Materials, r.m_Materials.Select(x => x.m_PathID));
            Assert.All(r.m_Materials, x => Assert.Equal(v.MaterialFileID, x.m_FileID));
            Assert.Equal(v.FirstSubMesh, r.m_StaticBatchInfo.firstSubMesh);
            Assert.Equal(v.SubMeshCount, r.m_StaticBatchInfo.subMeshCount);
            Assert.Null(r.m_SubsetIndices);
        }

        private static void AssertValues(Values v, SkinnedMeshRenderer r)
        {
            AssertRendererValues(v, r);
            Assert.Equal(v.Mesh, r.m_Mesh.m_PathID);
            Assert.Equal(v.Bones, r.m_Bones.Select(x => x.m_PathID));
            Assert.Equal(v.Weights, r.m_BlendShapeWeights);
            Assert.Equal(v.RootBone, r.m_RootBone.m_PathID);
            Assert.Equal(v.Center, new[] { r.m_AABB.m_Center.X, r.m_AABB.m_Center.Y, r.m_AABB.m_Center.Z });
            Assert.Equal(v.Extent, new[] { r.m_AABB.m_Extent.X, r.m_AABB.m_Extent.Y, r.m_AABB.m_Extent.Z });
            Assert.False(r.m_DirtyAABB);
        }

        private static string[] Fallbacks(LogCapture log) => log.Of(LoggerEvent.Debug).Where(x => x.Contains(FellBack)).ToArray();

        // --- The field-by-field reader fits: nothing changes ---

        [Fact]
        public void SkinnedMeshRenderer_InUnitysLayout_IsReadFieldByField_ToTheObjectsEnd()
        {
            using var log = new LogCapture();
            var v = new Values();
            var b = SkinnedMeshRendererFields(v);
            var reader = Reader(ClassIDType.SkinnedMeshRenderer, b, b);

            var renderer = SkinnedMeshRenderer.Read(reader);

            AssertValues(v, renderer);
            Assert.Equal(ObjectStart + reader.byteSize, reader.Position); // m_RootBone, m_AABB and m_DirtyAABB read too
            Assert.Empty(Fallbacks(log));
            Assert.Empty(log.Of(LoggerEvent.Warning));

            // The type tree gives the same values
            var again = Reader(ClassIDType.SkinnedMeshRenderer, b, b);
            AssertValues(v, new SkinnedMeshRenderer(again, TypeTreeHelper.ReadType(again.serializedType.m_Type, again)));
        }

        [Fact]
        public void MeshRenderer_InUnitysLayout_IsReadFieldByField_ToTheObjectsEnd()
        {
            using var log = new LogCapture();
            var v = new Values();
            var b = RendererFields("MeshRenderer", v)
                .PPtr("Mesh", "m_AdditionalVertexStreams", v.AdditionalVertexStreams)
                .PPtr("Mesh", "m_EnlightenVertexStream", 0); // 2020.1 and up
            var reader = Reader(ClassIDType.MeshRenderer, b, b);

            var renderer = MeshRenderer.Read(reader);

            AssertRendererValues(v, renderer);
            Assert.Equal(v.AdditionalVertexStreams, renderer.m_AdditionalVertexStreams.m_PathID);
            Assert.Equal(ObjectStart + reader.byteSize, reader.Position);
            Assert.Empty(Fallbacks(log));
        }

        // --- The field-by-field reader does not fit: the type tree is read ---

        [Fact]
        public void AGameFieldBeforeMesh_ReadsWrongWithoutThrowing_SoTheTypeTreeIsRead()
        {
            using var log = new LogCapture();
            var v = new Values();
            var b = SkinnedMeshRendererFields(v, beforeMesh: GameField);

            // What the field-by-field reader alone makes of it: no exception, a wrong mesh, no bones
            var alone = Reader(ClassIDType.SkinnedMeshRenderer, b, b);
            var wrong = new SkinnedMeshRenderer(alone);
            Assert.NotEqual(v.Mesh, wrong.m_Mesh.m_PathID);
            Assert.Empty(wrong.m_Bones);
            Assert.NotEqual(ObjectStart + alone.byteSize, alone.Position);

            var renderer = SkinnedMeshRenderer.Read(Reader(ClassIDType.SkinnedMeshRenderer, b, b));

            AssertValues(v, renderer);
            var fallback = Assert.Single(Fallbacks(log));
            Assert.Contains("SkinnedMeshRenderer PathID 7 in renderers", fallback);
            Assert.Contains("ended at byte", fallback);
            Assert.Empty(log.Of(LoggerEvent.Warning));
        }

        [Fact]
        public void AGameFieldBeforeMaterials_MakesTheReaderThrow_SoTheTypeTreeIsRead()
        {
            using var log = new LogCapture();
            var v = new Values();
            var b = SkinnedMeshRendererFields(v, beforeMaterials: GameField);

            var renderer = SkinnedMeshRenderer.Read(Reader(ClassIDType.SkinnedMeshRenderer, b, b));

            AssertValues(v, renderer);
            Assert.Contains("Unable to read beyond the end of the stream", Assert.Single(Fallbacks(log)));
            Assert.Empty(log.Of(LoggerEvent.Warning));
        }

        [Fact]
        public void AMeshRendererWithAGameField_IsReadFromTheTypeTree()
        {
            using var log = new LogCapture();
            var v = new Values();
            var b = RendererFields("MeshRenderer", v, GameField)
                .PPtr("Mesh", "m_AdditionalVertexStreams", v.AdditionalVertexStreams)
                .PPtr("Mesh", "m_EnlightenVertexStream", 0);

            var renderer = MeshRenderer.Read(Reader(ClassIDType.MeshRenderer, b, b));

            AssertRendererValues(v, renderer);
            Assert.Equal(v.AdditionalVertexStreams, renderer.m_AdditionalVertexStreams.m_PathID);
            Assert.Single(Fallbacks(log));
        }

        // --- No type tree, or one that does not read either: as before ---

        [Fact]
        public void WithoutATypeTree_AReaderThatThrows_StillThrows()
        {
            using var log = new LogCapture();
            var b = SkinnedMeshRendererFields(new Values(), beforeMaterials: GameField);

            Assert.Throws<EndOfStreamException>(() => SkinnedMeshRenderer.Read(Reader(ClassIDType.SkinnedMeshRenderer, b, null)));
            Assert.Empty(Fallbacks(log));
            Assert.Empty(log.Of(LoggerEvent.Warning));
        }

        [Fact]
        public void WithoutATypeTree_ARendererThatEndsBeforeRootBone_StillLoads()
        {
            // A game's renderer that stops after m_BlendShapeWeights: only the Genshin group read the tail before,
            // so for any other game it must not make the object fail to load
            using var log = new LogCapture();
            var v = new Values();
            var b = RendererFields("SkinnedMeshRenderer", v)
                .Int("m_Quality", 0).Bool("m_UpdateWhenOffscreen", false).Bool("m_SkinnedMotionVectors", true, align: true)
                .PPtr("Mesh", "m_Mesh", v.Mesh)
                .PPtrs("Transform", "m_Bones", v.Bones, align: true)
                .FloatArray("m_BlendShapeWeights", v.Weights);

            var renderer = SkinnedMeshRenderer.Read(Reader(ClassIDType.SkinnedMeshRenderer, b, null));

            AssertRendererValues(v, renderer);
            Assert.Equal(v.Mesh, renderer.m_Mesh.m_PathID);
            Assert.Equal(v.Bones, renderer.m_Bones.Select(x => x.m_PathID));
            Assert.Equal(v.Weights, renderer.m_BlendShapeWeights);
            Assert.Null(renderer.m_RootBone);
            Assert.Null(renderer.m_AABB);
            Assert.Empty(log.Of(LoggerEvent.Warning));

            // With a type tree too: the read without the tail ends at the object's end, so it stands
            var withTree = Reader(ClassIDType.SkinnedMeshRenderer, b, b);
            var again = SkinnedMeshRenderer.Read(withTree);
            Assert.Equal(ObjectStart + withTree.byteSize, withTree.Position);
            Assert.Equal(v.Mesh, again.m_Mesh.m_PathID);
            Assert.Equal(v.Bones, again.m_Bones.Select(x => x.m_PathID));
            Assert.Empty(Fallbacks(log));
        }

        [Fact]
        public void WhenTheTypeTreeDoesNotReadEither_ItWarns_AndTheReadersExceptionStands()
        {
            using var log = new LogCapture();
            var v = new Values();
            var bytes = SkinnedMeshRendererFields(v, beforeMaterials: GameField);
            var tree = SkinnedMeshRendererFields(v); // does not know the game's field

            Assert.Throws<EndOfStreamException>(() => SkinnedMeshRenderer.Read(Reader(ClassIDType.SkinnedMeshRenderer, bytes, tree)));
            Assert.Single(Fallbacks(log));
            Assert.Contains(log.Of(LoggerEvent.Warning), x => x.Contains("SkinnedMeshRenderer PathID 7 in renderers: the type tree read failed too"));
        }

        [Fact]
        public void WhenTheTypeTreeDoesNotReadEither_ItWarns_AndWhatTheReaderReadStands()
        {
            using var log = new LogCapture();
            var v = new Values();
            var bytes = SkinnedMeshRendererFields(v, beforeMesh: GameField);
            var tree = SkinnedMeshRendererFields(v);
            var expected = new SkinnedMeshRenderer(Reader(ClassIDType.SkinnedMeshRenderer, bytes, tree));

            var renderer = SkinnedMeshRenderer.Read(Reader(ClassIDType.SkinnedMeshRenderer, bytes, tree));

            Assert.Equal(expected.m_Mesh.m_PathID, renderer.m_Mesh.m_PathID);
            Assert.Empty(renderer.m_Bones);
            Assert.Contains(log.Of(LoggerEvent.Warning), x => x.Contains("the type tree read failed too"));
        }
    }
}
