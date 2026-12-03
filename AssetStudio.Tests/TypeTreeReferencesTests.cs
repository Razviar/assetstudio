using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // [SerializeReference] data: the ManagedReferencesRegistry at the end of an object's type tree, whose entries'
    // data is laid out by the file's reference types (m_RefTypes) rather than by the object's own tree.
    public class TypeTreeReferencesTests
    {
        private const int Align = 0x4000;

        private sealed class Tree
        {
            public readonly List<TypeTreeNode> Nodes = new();

            public Tree Node(int level, string type, string name, int metaFlag = 0)
            {
                Nodes.Add(new TypeTreeNode { m_Level = level, m_Type = type, m_Name = name, m_MetaFlag = metaFlag });
                return this;
            }

            // How Unity lays out a string field: the string node over an aligned char array
            public Tree String(int level, string name) =>
                Node(level, "string", name)
                .Node(level + 1, "Array", "Array", Align)
                .Node(level + 2, "int", "size")
                .Node(level + 2, "char", "data");

            public Tree ManagedType(int level, string name) =>
                Node(level, "ReferencedManagedType", name)
                .String(level + 1, "class")
                .String(level + 1, "ns")
                .String(level + 1, "asm");

            // version 2: int version, vector RefIds of ReferencedObject { rid, type, data }
            public Tree RegistryV2(int level) =>
                Node(level, "ManagedReferencesRegistry", "references")
                .Node(level + 1, "int", "version")
                .Node(level + 1, "vector", "RefIds")
                .Node(level + 2, "Array", "Array", Align)
                .Node(level + 3, "int", "size")
                .Node(level + 3, "ReferencedObject", "data")
                .Node(level + 4, "SInt64", "rid")
                .ManagedType(level + 4, "type")
                .Node(level + 4, "ReferencedObjectData", "data");

            // version 1: int version and one ReferencedObject { type, data }, repeated in the stream until a Terminus
            public Tree RegistryV1(int level) =>
                Node(level, "ManagedReferencesRegistry", "references")
                .Node(level + 1, "int", "version")
                .Node(level + 1, "ReferencedObject", "00000000")
                .ManagedType(level + 2, "type")
                .Node(level + 2, "ReferencedObjectData", "data");
        }

        private sealed class Bytes
        {
            private readonly MemoryStream ms = new();
            private readonly BinaryWriter w;

            public Bytes() => w = new BinaryWriter(ms);

            public Bytes Int(int v) { w.Write(v); return this; }
            public Bytes Long(long v) { w.Write(v); return this; }

            public Bytes Str(string s)
            {
                var b = Encoding.UTF8.GetBytes(s);
                w.Write(b.Length);
                w.Write(b);
                while (ms.Position % 4 != 0)
                    w.Write((byte)0);
                return this;
            }

            public Bytes Type(string cls, string ns, string asm) => Str(cls).Str(ns).Str(asm);

            public byte[] ToArray() => ms.ToArray();
        }

        private static SerializedType RefType(string cls, string ns, string asm, Tree tree) => new SerializedType
        {
            m_KlassName = cls,
            m_NameSpace = ns,
            m_AsmName = asm,
            m_Type = new TypeTree { m_Nodes = tree.Nodes },
        };

        private static List<SerializedType> RefTypes() => new()
        {
            RefType("Foo", "Game.Data", "Assembly-CSharp", new Tree()
                .Node(0, "Foo", "Base")
                .Node(1, "SInt64", "x")
                .String(1, "s")),
            // A reference type that holds [SerializeReference] fields has a registry node of its own, which the stream
            // has nothing for: the object's one registry holds every entry
            RefType("Bar", "Game.Data", "Assembly-CSharp", new Tree()
                .Node(0, "Bar", "Base")
                .Node(1, "int", "y")
                .RegistryV2(1)),
        };

        private static (OrderedDictionary obj, long position, long length) Read(Tree tree, byte[] bytes, List<SerializedType> refTypes)
        {
            using var reader = new EndianBinaryReader(new MemoryStream(bytes), EndianType.LittleEndian);
            var obj = TypeTreeHelper.ReadType(tree.Nodes, reader, refTypes);
            return (obj, reader.Position, bytes.Length);
        }

        private static (string text, long position, long length) Dump(Tree tree, byte[] bytes, List<SerializedType> refTypes)
        {
            using var reader = new EndianBinaryReader(new MemoryStream(bytes), EndianType.LittleEndian);
            var text = TypeTreeHelper.ReadTypeString(tree.Nodes, reader, refTypes);
            return (text, reader.Position, bytes.Length);
        }

        private static Tree ObjectWith(System.Func<Tree, Tree> registry) =>
            registry(new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "int", "m_Value"))
            .Node(1, "int", "m_After");

        private static byte[] Version2Stream() => new Bytes()
            .Int(42)                                                     // m_Value
            .Int(2)                                                      // version
            .Int(3)                                                      // RefIds size
            .Long(0).Type("Foo", "Game.Data", "Assembly-CSharp")         // rid 0: Foo
            .Long(7).Str("hi")                                           //   x, s
            .Long(-2).Type("", "", "")                                   // rid -2: a null reference, no data
            .Long(5).Type("Bar", "Game.Data", "Assembly-CSharp")         // rid 5: Bar
            .Int(9)                                                      //   y, and nothing for its registry node
            .Int(99)                                                     // m_After
            .ToArray();

        private static byte[] Version1Stream() => new Bytes()
            .Int(42)                                                     // m_Value
            .Int(1)                                                      // version
            .Type("Foo", "Game.Data", "Assembly-CSharp").Long(1).Str("a")
            .Type("Foo", "Game.Data", "Assembly-CSharp").Long(2).Str("bc")
            .Type("Terminus", "UnityEngine.DMAT", "FAKE_ASM")            // the end, no data
            .Int(99)                                                     // m_After
            .ToArray();

        [Fact]
        public void Version2_ReadsEachEntryWithItsReferenceType()
        {
            var (obj, position, length) = Read(ObjectWith(t => t.RegistryV2(1)), Version2Stream(), RefTypes());

            Assert.Equal(length, position);
            Assert.Equal(new object[] { "m_Value", "references", "m_After" }, obj.Keys.Cast<object>().ToArray());
            Assert.Equal(42, obj["m_Value"]);
            Assert.Equal(99, obj["m_After"]);

            var references = Assert.IsType<OrderedDictionary>(obj["references"]);
            Assert.Equal(2, references["version"]);
            var refIds = Assert.IsType<List<object>>(references["RefIds"]).Cast<OrderedDictionary>().ToList();
            Assert.Equal(3, refIds.Count);

            Assert.Equal(new object[] { "rid", "type", "data" }, refIds[0].Keys.Cast<object>().ToArray());
            Assert.Equal(0L, refIds[0]["rid"]);
            var type = Assert.IsType<OrderedDictionary>(refIds[0]["type"]);
            Assert.Equal("Foo", type["class"]);
            Assert.Equal("Game.Data", type["ns"]);
            Assert.Equal("Assembly-CSharp", type["asm"]);
            var data = Assert.IsType<OrderedDictionary>(refIds[0]["data"]);
            Assert.Equal(7L, data["x"]);
            Assert.Equal("hi", data["s"]);

            // A null reference has no data, and no "data" key (as UnityPy reads it)
            Assert.Equal(-2L, refIds[1]["rid"]);
            Assert.False(refIds[1].Contains("data"));

            // A registry node inside a reference type is left out
            var bar = Assert.IsType<OrderedDictionary>(refIds[2]["data"]);
            Assert.Equal(new object[] { "y" }, bar.Keys.Cast<object>().ToArray());
            Assert.Equal(9, bar["y"]);
        }

        [Fact]
        public void Version1_ReadsEntriesUntilTheTerminus_IntoRefIdsLikeVersion2()
        {
            var (obj, position, length) = Read(ObjectWith(t => t.RegistryV1(1)), Version1Stream(), RefTypes());

            Assert.Equal(length, position);
            Assert.Equal(99, obj["m_After"]);
            var references = Assert.IsType<OrderedDictionary>(obj["references"]);
            Assert.Equal(new object[] { "version", "RefIds" }, references.Keys.Cast<object>().ToArray());
            Assert.Equal(1, references["version"]);

            // rid is the index, and the Terminus is left out
            var refIds = Assert.IsType<List<object>>(references["RefIds"]).Cast<OrderedDictionary>().ToList();
            Assert.Equal(2, refIds.Count);
            for (int i = 0; i < 2; i++)
            {
                Assert.Equal(new object[] { "rid", "type", "data" }, refIds[i].Keys.Cast<object>().ToArray());
                Assert.Equal((long)i, refIds[i]["rid"]);
                Assert.Equal("Foo", ((OrderedDictionary)refIds[i]["type"])["class"]);
            }
            Assert.Equal(1L, ((OrderedDictionary)refIds[0]["data"])["x"]);
            Assert.Equal("a", ((OrderedDictionary)refIds[0]["data"])["s"]);
            Assert.Equal(2L, ((OrderedDictionary)refIds[1]["data"])["x"]);
            Assert.Equal("bc", ((OrderedDictionary)refIds[1]["data"])["s"]);
        }

        [Fact]
        public void AnEntryOfAnUnknownType_LeavesReferencesNull_AndKeepsTheFieldsBefore()
        {
            var bytes = new Bytes()
                .Int(42).Int(2).Int(1)
                .Long(0).Type("Missing", "Game.Data", "Assembly-CSharp").Long(7)
                .Int(99)
                .ToArray();

            var (obj, _, _) = Read(ObjectWith(t => t.RegistryV2(1)), bytes, RefTypes());

            Assert.Equal(42, obj["m_Value"]);
            Assert.True(obj.Contains("references"));
            Assert.Null(obj["references"]);
            Assert.False(obj.Contains("m_After"));
        }

        [Fact]
        public void WithoutReferenceTypes_AnEntryWithDataCannotBeRead_ButANullOneCan()
        {
            var nullOnly = new Bytes()
                .Int(42).Int(2).Int(1)
                .Long(-2).Type("", "", "")
                .Int(99)
                .ToArray();
            var (obj, position, length) = Read(ObjectWith(t => t.RegistryV2(1)), nullOnly, null);
            Assert.Equal(length, position);
            Assert.Equal(99, obj["m_After"]);

            (obj, _, _) = Read(ObjectWith(t => t.RegistryV2(1)), Version2Stream(), null);
            Assert.Null(obj["references"]);
        }

        [Fact]
        public void ObjectsWithoutAReferenceRegistry_ReadAsBefore()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "int", "m_Value")
                .String(1, "m_Name")
                .Node(1, "vector", "m_List")
                .Node(2, "Array", "Array", Align)
                .Node(3, "int", "size")
                .Node(3, "Entry", "data")
                .Node(4, "SInt64", "m_Id")
                .Node(4, "bool", "m_On", Align)
                .Node(1, "float", "m_F");
            var bytes = new Bytes()
                .Int(1).Str("name")
                .Int(2)
                .Long(10).Int(1)       // m_On, padded to 4 by its align flag
                .Long(11).Int(0)
                .Int(0x3FC00000)       // 1.5f
                .ToArray();

            var (obj, position, length) = Read(tree, bytes, null);

            Assert.Equal(length, position);
            Assert.Equal(1, obj["m_Value"]);
            Assert.Equal("name", obj["m_Name"]);
            var list = Assert.IsType<List<object>>(obj["m_List"]).Cast<OrderedDictionary>().ToList();
            Assert.Equal(new[] { 10L, 11L }, list.Select(e => (long)e["m_Id"]));
            Assert.Equal(new[] { true, false }, list.Select(e => (bool)e["m_On"]));
            Assert.Equal(1.5f, obj["m_F"]);
        }

        [Fact]
        public void Dump_PrintsEachEntrysDataUnderItsReferenceType()
        {
            var (text, position, length) = Dump(ObjectWith(t => t.RegistryV2(1)), Version2Stream(), RefTypes());

            Assert.Equal(length, position);
            var expected = string.Join("\r\n",
                "MonoBehaviour Base",
                "\tint m_Value = 42",
                "\tManagedReferencesRegistry references",
                "\t\tint version = 2",
                "\t\tvector RefIds",
                "\t\t\tArray Array",
                "\t\t\tint size = 3",
                "\t\t\t\t[0]",
                "\t\t\t\tReferencedObject data",
                "\t\t\t\t\tSInt64 rid = 0",
                "\t\t\t\t\tReferencedManagedType type",
                "\t\t\t\t\t\tstring class = \"Foo\"",
                "\t\t\t\t\t\tstring ns = \"Game.Data\"",
                "\t\t\t\t\t\tstring asm = \"Assembly-CSharp\"",
                "\t\t\t\t\tFoo data",
                "\t\t\t\t\t\tSInt64 x = 7",
                "\t\t\t\t\t\tstring s = \"hi\"",
                "\t\t\t\t[1]",
                "\t\t\t\tReferencedObject data",
                "\t\t\t\t\tSInt64 rid = -2",
                "\t\t\t\t\tReferencedManagedType type",
                "\t\t\t\t\t\tstring class = \"\"",
                "\t\t\t\t\t\tstring ns = \"\"",
                "\t\t\t\t\t\tstring asm = \"\"",
                "\t\t\t\t[2]",
                "\t\t\t\tReferencedObject data",
                "\t\t\t\t\tSInt64 rid = 5",
                "\t\t\t\t\tReferencedManagedType type",
                "\t\t\t\t\t\tstring class = \"Bar\"",
                "\t\t\t\t\t\tstring ns = \"Game.Data\"",
                "\t\t\t\t\t\tstring asm = \"Assembly-CSharp\"",
                "\t\t\t\t\tBar data",
                "\t\t\t\t\t\tint y = 9",
                "\tint m_After = 99",
                "");
            Assert.Equal(expected, text);
        }

        [Fact]
        public void Dump_Version1_PrintsEveryEntryInTheStream_TheTerminusIncluded()
        {
            var (text, position, length) = Dump(ObjectWith(t => t.RegistryV1(1)), Version1Stream(), RefTypes());

            Assert.Equal(length, position);
            Assert.Contains("\t\tint version = 1\r\n\t\t[0]\r\n\t\tReferencedObject 00000000\r\n", text);
            Assert.Contains("\t\t\tFoo data\r\n\t\t\t\tSInt64 x = 2\r\n\t\t\t\tstring s = \"bc\"\r\n", text);
            Assert.Contains("\t\t[2]\r\n\t\tReferencedObject 00000000\r\n\t\t\tReferencedManagedType type\r\n\t\t\t\tstring class = \"Terminus\"", text);
            Assert.DoesNotContain("[3]", text);
            Assert.EndsWith("\tint m_After = 99\r\n", text);
        }
    }
}
