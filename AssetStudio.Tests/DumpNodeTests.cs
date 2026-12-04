using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text;
using AssetStudio;
using Newtonsoft.Json.Linq;
using Xunit;
using static AssetStudio.Tests.SyntheticUnityFiles;

namespace AssetStudio.Tests
{
    // The GUI's dump tree: lines built from what TypeTreeHelper.ReadType reads, children made a page at a time
    public class DumpNodeTests : IDisposable
    {
        private const int Align = 0x4000;
        private readonly string root = Path.Combine(Path.GetTempPath(), "assetstudio-tests-" + Guid.NewGuid().ToString("N"));
        private AssetsManager manager;

        public DumpNodeTests() => Directory.CreateDirectory(root);

        public void Dispose()
        {
            manager?.Clear();
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
        }

        private sealed class Tree
        {
            public readonly List<TypeTreeNode> Nodes = new();

            public Tree Node(int level, string type, string name, int metaFlag = 0, int byteSize = 0)
            {
                Nodes.Add(new TypeTreeNode { m_Level = level, m_Type = type, m_Name = name, m_MetaFlag = metaFlag, m_ByteSize = byteSize });
                return this;
            }

            public Tree String(int level, string name) =>
                Node(level, "string", name)
                .Node(level + 1, "Array", "Array", Align)
                .Node(level + 2, "int", "size", byteSize: 4)
                .Node(level + 2, "char", "data", byteSize: 1);

            public Tree PPtr(int level, string type, string name) =>
                Node(level, $"PPtr<{type}>", name)
                .Node(level + 1, "int", "m_FileID", byteSize: 4)
                .Node(level + 1, "SInt64", "m_PathID", byteSize: 8);

            public TypeTree TypeTree => new() { m_Nodes = Nodes };
        }

        private static void AlignedString(BinaryWriter w, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            w.Write(b.Length);
            w.Write(b);
            while (w.BaseStream.Position % 4 != 0)
                w.Write((byte)0);
        }

        private static DumpNode Read(Tree tree, Action<BinaryWriter> write, Func<int, long, string> resolvePPtr = null)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            write(w);
            using var reader = new EndianBinaryReader(new MemoryStream(ms.ToArray()), EndianType.LittleEndian);
            var obj = TypeTreeHelper.ReadType(tree.Nodes, reader, null);
            return DumpNode.FromType("Base", obj, tree.TypeTree, resolvePPtr);
        }

        private static string[] Lines(DumpNode node) => node.Children().Select(c => c.Text).ToArray();

        [Fact]
        public void Fields_ShowTheirNameTypeAndValue()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .String(1, "m_Name")
                .Node(1, "int", "m_Width", byteSize: 4)
                .Node(1, "bool", "m_Enabled", Align, 1)
                .Node(1, "float", "m_Scale", byteSize: 4)
                .Node(1, "SInt64", "m_Big", byteSize: 8);

            var node = Read(tree, w =>
            {
                AlignedString(w, "Hero");
                w.Write(512);
                w.Write(true);
                w.Write(new byte[3]);
                w.Write(1.5f);
                w.Write(-1234567890123L);
            });

            Assert.Equal("Base (MonoBehaviour)", node.Text);
            Assert.Equal(DumpNodeKind.Class, node.Kind);
            Assert.Equal(new[]
            {
                "m_Name (string) = \"Hero\"",
                "m_Width (int) = 512",
                "m_Enabled (bool) = True",
                "m_Scale (float) = 1.5",
                "m_Big (SInt64) = -1234567890123",
            }, Lines(node));
            Assert.Equal("Hero", node.Children()[0].ValueText);
            Assert.False(node.Children()[1].HasChildren);
        }

        [Fact]
        public void ALargeArray_IsMadeAPageAtATime()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "vector", "m_Items")
                .Node(2, "Array", "Array", Align)
                .Node(3, "int", "size", byteSize: 4)
                .Node(3, "int", "data", byteSize: 4);

            var node = Read(tree, w =>
            {
                w.Write(2500);
                for (int i = 0; i < 2500; i++)
                    w.Write(i);
            });

            var items = Assert.Single(node.Children());
            Assert.Equal("m_Items (vector, 2,500 items)", items.Text);
            Assert.Equal(DumpNodeKind.Array, items.Kind);
            Assert.Equal(2500, items.Count);

            var first = items.Children(0, DumpNode.PageSize);
            Assert.Equal(1000, first.Count);
            Assert.Equal("[0] (int) = 0", first[0].Text);
            var last = items.Children(2000, DumpNode.PageSize);
            Assert.Equal(500, last.Count);
            Assert.Equal("[2000] (int) = 2000", last[0].Text);
            Assert.Equal("[2499] (int) = 2499", last[^1].Text);
            Assert.Empty(items.Children(2500, DumpNode.PageSize));
        }

        [Fact]
        public void AnArrayOfClasses_GivesEachElementItsFields()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "vector", "m_Slots")
                .Node(2, "Array", "Array", Align)
                .Node(3, "int", "size", byteSize: 4)
                .Node(3, "Slot", "data")
                .String(4, "name")
                .Node(4, "int", "count", byteSize: 4);

            var node = Read(tree, w =>
            {
                w.Write(1);
                AlignedString(w, "sword");
                w.Write(3);
            });

            var slots = Assert.Single(node.Children());
            Assert.Equal("m_Slots (vector, 1 item)", slots.Text);
            var slot = Assert.Single(slots.Children());
            Assert.Equal("[0] (Slot)", slot.Text);
            Assert.Equal(new[] { "name (string) = \"sword\"", "count (int) = 3" }, Lines(slot));
        }

        [Fact]
        public void APPtr_NamesWhatItPointsTo()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .PPtr(1, "GameObject", "m_GameObject")
                .PPtr(1, "MonoScript", "m_Script");

            var asked = new List<(int, long)>();
            var node = Read(tree, w =>
            {
                w.Write(0);
                w.Write(5L);
                w.Write(1);
                w.Write(0L);
            }, (fileID, pathID) =>
            {
                asked.Add((fileID, pathID));
                return pathID == 5 ? "Hero (GameObject)" : null;
            });

            var children = node.Children();
            Assert.Equal("m_GameObject (PPtr<GameObject>) -> Hero (GameObject)", children[0].Text);
            Assert.Equal("Hero (GameObject)", children[0].ValueText);
            Assert.Equal(new[] { "m_FileID (int) = 0", "m_PathID (SInt64) = 5" }, Lines(children[0]));
            Assert.Equal("m_Script (PPtr<MonoScript>)", children[1].Text);
            Assert.Null(children[1].ValueText);
            Assert.Equal(new[] { (0, 5L), (1, 0L) }, asked);
        }

        [Fact]
        public void WithoutAResolver_APPtrShowsItsIDsOnly()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .PPtr(1, "GameObject", "m_GameObject");

            var node = Read(tree, w =>
            {
                w.Write(0);
                w.Write(5L);
            });

            Assert.Equal("m_GameObject (PPtr<GameObject>)", node.Children()[0].Text);
        }

        [Fact]
        public void AMap_ShowsItsPairs()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "map", "m_Map")
                .Node(2, "Array", "Array", Align)
                .Node(3, "int", "size", byteSize: 4)
                .Node(3, "pair", "data")
                .String(4, "first")
                .Node(4, "int", "second", byteSize: 4);

            var node = Read(tree, w =>
            {
                w.Write(2);
                AlignedString(w, "a");
                w.Write(1);
                AlignedString(w, "b");
                w.Write(2);
            });

            var map = Assert.Single(node.Children());
            Assert.Equal("m_Map (map, 2 items)", map.Text);
            Assert.Equal(DumpNodeKind.Map, map.Kind);
            Assert.Equal(new[] { "[0] (pair)", "[1] (pair)" }, Lines(map));
            Assert.Equal(new[] { "first (string) = \"b\"", "second (int) = 2" }, Lines(map.Children()[1]));
        }

        [Fact]
        public void TypelessData_ShowsItsBytes()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "TypelessData", "m_Data")
                .Node(2, "int", "size", byteSize: 4)
                .Node(2, "UInt8", "data", byteSize: 1);

            var node = Read(tree, w =>
            {
                w.Write(3);
                w.Write(new byte[] { 7, 8, 9, 0 });
            });

            var data = Assert.Single(node.Children());
            Assert.Equal("m_Data (TypelessData, 3 items)", data.Text);
            Assert.Equal(new[] { "[0] (UInt8) = 7", "[1] (UInt8) = 8", "[2] (UInt8) = 9" }, Lines(data));
        }

        [Fact]
        public void LongAndMultilineStrings_StayOnOneShortLine()
        {
            var tree = new Tree()
                .Node(0, "TextAsset", "Base")
                .String(1, "m_Lines")
                .String(1, "m_Long");
            var lines = "one\r\ntwo\tthree\0";
            var longText = new string('x', 300);

            var node = Read(tree, w =>
            {
                AlignedString(w, lines);
                AlignedString(w, longText);
            });

            var children = node.Children();
            Assert.Equal("m_Lines (string) = \"one\\r\\ntwo\\tthree\\0\"", children[0].Text);
            Assert.Equal(lines, children[0].ValueText);
            Assert.Equal("m_Long (string) = \"" + new string('x', DumpNode.MaxValueLength - 1) + "...", children[1].Text);
            Assert.Equal(longText, children[1].ValueText);
        }

        [Fact]
        public void AnObjectWithoutATypeTree_ShowsItsJsonWithoutTypes()
        {
            var json = JObject.Parse("{\"m_Name\":\"x\",\"m_List\":[1,2],\"m_Ptr\":{\"m_FileID\":0,\"m_PathID\":3},\"m_None\":null}");

            var node = DumpNode.FromValue("Thing", json, (fileID, pathID) => pathID == 3 ? "Grass (Texture2D)" : null);

            Assert.Equal("Thing", node.Text);
            Assert.Equal(new[] { "m_Name = \"x\"", "m_List (2 items)", "m_Ptr -> Grass (Texture2D)", "m_None = null" }, Lines(node));
            Assert.Equal(new[] { "[0] = 1", "[1] = 2" }, Lines(node.Children()[1]));
        }

        [Fact]
        public void ChildrenOutOfRange_AreNone()
        {
            var node = DumpNode.FromValue("List", new List<object> { 1, 2, 3 });

            Assert.Equal(2, node.Children(1, 5).Count);
            Assert.Empty(node.Children(3));
            Assert.Empty(node.Children(0, 0));
            Assert.Equal("List (3 items)", node.Text);
        }

        [Fact]
        public void ALoadedObject_NamesItsPPtrTargetsInItsFile()
        {
            var textTree = new Tree()
                .Node(0, "TextAsset", "Base")
                .String(1, "m_Name")
                .String(1, "m_Script");
            var monoTree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .PPtr(1, "GameObject", "m_GameObject")
                .Node(1, "UInt8", "m_Enabled", Align, 1)
                .PPtr(1, "MonoScript", "m_Script")
                .String(1, "m_Name");

            var text = new MemoryStream();
            var w = new BinaryWriter(text);
            AlignedString(w, "notes");
            AlignedString(w, "hello");
            var mono = new MemoryStream();
            w = new BinaryWriter(mono);
            w.Write(0);
            w.Write(1L);           // m_GameObject points at the TextAsset, to have something loaded to point at
            w.Write((byte)1);
            w.Write(new byte[3]);
            w.Write(0);
            w.Write(0L);
            AlignedString(w, "Spawner");

            var path = Path.Combine(root, "level0");
            File.WriteAllBytes(path, AssetsFileWithTypeTrees("2022.3.10f1",
                new Dictionary<int, List<TypeTreeNode>> { [49] = textTree.Nodes, [114] = monoTree.Nodes },
                new SerializedObject { PathID = 1, ClassID = 49, Data = text.ToArray() },
                new SerializedObject { PathID = 2, ClassID = 114, Data = mono.ToArray() }));
            manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };
            manager.LoadFiles(path);
            var assetsFile = Assert.Single(manager.assetsFileList);
            var behaviour = assetsFile.Objects.OfType<MonoBehaviour>().Single();

            var node = DumpNode.FromType("Spawner", behaviour.ToType(), behaviour.serializedType.m_Type, DumpNode.TargetsIn(assetsFile));

            Assert.Equal(new[]
            {
                "m_GameObject (PPtr<GameObject>) -> notes (TextAsset)",
                "m_Enabled (UInt8) = 1",
                "m_Script (PPtr<MonoScript>)",
                "m_Name (string) = \"Spawner\"",
            }, Lines(node));
        }
    }
}
