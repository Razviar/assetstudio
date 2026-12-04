using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text;
using AssetStudio;
using Newtonsoft.Json;
using Xunit;

namespace AssetStudio.Tests
{
    // TypeTreeHelper on hand-built type trees: char size, classes named "string", and primitive arrays read in one go
    public class TypeTreeReadTests
    {
        private const int Align = 0x4000;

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

            public Tree Vector(int level, string name, string elementType, int elementSize, bool aligned = true) =>
                Node(level, "vector", name)
                .Node(level + 1, "Array", "Array", aligned ? Align : 0)
                .Node(level + 2, "int", "size", byteSize: 4)
                .Node(level + 2, elementType, "data", byteSize: elementSize);
        }

        private sealed class Bytes
        {
            private readonly MemoryStream ms = new();
            private readonly BinaryWriter w;

            public Bytes() => w = new BinaryWriter(ms);

            public Bytes Raw(params byte[] b) { w.Write(b); return this; }
            public Bytes Int(int v) { w.Write(v); return this; }
            public Bytes Write(Action<BinaryWriter> write) { write(w); return this; }

            public Bytes Str(string s)
            {
                var b = Encoding.UTF8.GetBytes(s);
                w.Write(b.Length);
                w.Write(b);
                return AlignTo4();
            }

            public Bytes AlignTo4()
            {
                while (ms.Position % 4 != 0)
                    w.Write((byte)0);
                return this;
            }

            public byte[] ToArray() => ms.ToArray();
        }

        private static (OrderedDictionary obj, long position) Read(Tree tree, byte[] bytes, EndianType endian = EndianType.LittleEndian)
        {
            using var reader = new EndianBinaryReader(new MemoryStream(bytes), endian);
            var obj = TypeTreeHelper.ReadType(tree.Nodes, reader, null);
            return (obj, reader.Position);
        }

        private static (string text, long position) Dump(Tree tree, byte[] bytes, EndianType endian = EndianType.LittleEndian)
        {
            using var reader = new EndianBinaryReader(new MemoryStream(bytes), endian);
            var text = TypeTreeHelper.ReadTypeString(tree.Nodes, reader, null);
            return (text, reader.Position);
        }

        // A Font's m_FontData is a vector of one-byte chars. Read as two bytes each, it ran far past the object.
        [Fact]
        public void FontData_IsReadAsOneBytePerChar_AndShownAsBytes()
        {
            var tree = new Tree()
                .Node(0, "Font", "Base")
                .String(1, "m_Name")
                .Vector(1, "m_FontData", "char", 1)
                .Node(1, "int", "m_After", byteSize: 4);
            var bytes = new Bytes().Str("Arial").Int(5).Raw(0, 1, 0x41, 0xFF, 7).AlignTo4().Int(99).ToArray();

            var (obj, position) = Read(tree, bytes);
            Assert.Equal(bytes.Length, position);
            Assert.Equal(new object[] { (byte)0, (byte)1, (byte)0x41, (byte)0xFF, (byte)7 }, Assert.IsType<List<object>>(obj["m_FontData"]));
            Assert.Equal(99, obj["m_After"]);
            Assert.Equal("[0,1,65,255,7]", JsonConvert.SerializeObject(obj["m_FontData"]));

            var (text, dumped) = Dump(tree, bytes);
            Assert.Equal(bytes.Length, dumped);
            Assert.Equal(
                "Font Base\r\n" +
                "\tstring m_Name = \"Arial\"\r\n" +
                "\tvector m_FontData\r\n" +
                "\t\tArray Array\r\n" +
                "\t\tint size = 5\r\n" +
                "\t\t\t[0]\r\n\t\t\tUInt8 data = 0\r\n" +
                "\t\t\t[1]\r\n\t\t\tUInt8 data = 1\r\n" +
                "\t\t\t[2]\r\n\t\t\tUInt8 data = 65\r\n" +
                "\t\t\t[3]\r\n\t\t\tUInt8 data = 255\r\n" +
                "\t\t\t[4]\r\n\t\t\tUInt8 data = 7\r\n" +
                "\tint m_After = 99\r\n",
                text);
        }

        [Fact]
        public void AOneByteChar_IsACharacter_AndANodeWithoutASizeStillReadsTwo()
        {
            var tree = new Tree()
                .Node(0, "AudioMixerController", "Base")
                .Vector(1, "m_Letters", "char", 1)
                .Node(1, "char", "m_Wide")          // no size: a tree built from a script's System.Char
                .Node(1, "int", "m_After", byteSize: 4);
            var bytes = new Bytes().Int(2).Raw((byte)'A', (byte)'B').AlignTo4().Raw((byte)'Z', 0).Int(99).ToArray();

            var (obj, position) = Read(tree, bytes);

            Assert.Equal(bytes.Length, position);
            Assert.Equal(new object[] { 'A', 'B' }, Assert.IsType<List<object>>(obj["m_Letters"]));
            Assert.Equal('Z', obj["m_Wide"]);
            Assert.Equal(99, obj["m_After"]);
        }

        // Unity 6 writes PropertyName as a "string" over one "string id": the bytes of a string, read as one as before
        [Fact]
        public void APropertyName_ReadsAsTheStringItHolds()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "ExposedReference`1", "_Target")
                .Node(2, "string", "exposedName")
                .String(3, "id")
                .Node(2, "PPtr<Object>", "defaultValue")
                .Node(3, "int", "m_FileID", byteSize: 4)
                .Node(3, "SInt64", "m_PathID", byteSize: 8)
                .Node(1, "int", "m_After", byteSize: 4);
            var bytes = new Bytes().Str("fx").Int(0).Write(w => w.Write(7L)).Int(99).ToArray();

            var (obj, position) = Read(tree, bytes);
            Assert.Equal(bytes.Length, position);
            Assert.Equal("fx", ((OrderedDictionary)obj["_Target"])["exposedName"]);
            Assert.Equal(99, obj["m_After"]);

            var (text, _) = Dump(tree, bytes);
            Assert.Contains("\t\tstring exposedName = \"fx\"\r\n\t\tPPtr<Object> defaultValue\r\n", text);
        }

        // A class that happens to be named string: its fields were read as a string's length and chars
        [Fact]
        public void AClassNamedString_ReadsItsFields()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "string", "m_Thing")
                .Node(2, "int", "count", byteSize: 4)
                .String(2, "label")
                .Node(1, "int", "m_After", byteSize: 4);
            var bytes = new Bytes().Int(3).Str("abc").Int(99).ToArray();

            var (obj, position) = Read(tree, bytes);
            Assert.Equal(bytes.Length, position);
            var thing = Assert.IsType<OrderedDictionary>(obj["m_Thing"]);
            Assert.Equal(3, thing["count"]);
            Assert.Equal("abc", thing["label"]);
            Assert.Equal(99, obj["m_After"]);

            var (text, _) = Dump(tree, bytes);
            Assert.Equal(
                "MonoBehaviour Base\r\n" +
                "\tstring m_Thing\r\n" +
                "\t\tint count = 3\r\n" +
                "\t\tstring label = \"abc\"\r\n" +
                "\tint m_After = 99\r\n",
                text);
        }

        private static Tree AllPrimitiveVectors() => new Tree()
            .Node(0, "MonoBehaviour", "Base")
            .Vector(1, "s8", "SInt8", 1)
            .Vector(1, "u8", "UInt8", 1)
            .Vector(1, "flags", "bool", 1)
            .Vector(1, "s16", "SInt16", 2)
            .Vector(1, "u16", "UInt16", 2)
            .Vector(1, "s32", "int", 4)
            .Vector(1, "u32", "unsigned int", 4)
            .Vector(1, "f32", "float", 4)
            .Vector(1, "s64", "SInt64", 8)
            .Vector(1, "u64", "UInt64", 8)
            .Vector(1, "f64", "double", 8)
            .Node(1, "int", "m_After", byteSize: 4);

        private static byte[] AllPrimitiveData(bool bigEndian)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            void Put(byte[] b)
            {
                if (bigEndian)
                    Array.Reverse(b);
                w.Write(b);
            }
            void Count(int n) => Put(BitConverter.GetBytes(n));
            void AlignTo4()
            {
                while (ms.Position % 4 != 0)
                    w.Write((byte)0);
            }
            Count(3); w.Write((sbyte)-1); w.Write((sbyte)2); w.Write((sbyte)-128); AlignTo4();
            Count(2); w.Write((byte)200); w.Write((byte)3); AlignTo4();
            Count(3); w.Write((byte)1); w.Write((byte)0); w.Write((byte)5); AlignTo4();
            Count(2); Put(BitConverter.GetBytes((short)-300)); Put(BitConverter.GetBytes((short)7)); AlignTo4();
            Count(1); Put(BitConverter.GetBytes((ushort)65000)); AlignTo4();
            Count(2); Put(BitConverter.GetBytes(-5)); Put(BitConverter.GetBytes(int.MaxValue));
            Count(1); Put(BitConverter.GetBytes(4000000000u));
            Count(2); Put(BitConverter.GetBytes(1.5f)); Put(BitConverter.GetBytes(-0.1f));
            Count(1); Put(BitConverter.GetBytes(-9000000000L));
            Count(1); Put(BitConverter.GetBytes(ulong.MaxValue));
            Count(1); Put(BitConverter.GetBytes(Math.PI));
            Count(99);
            return ms.ToArray();
        }

        // Each value is what the element's own read returns, boxed as the same type, so the JSON does not change
        [Theory]
        [InlineData(EndianType.LittleEndian)]
        [InlineData(EndianType.BigEndian)]
        public void PrimitiveVectors_GiveTheValuesAndTypesOfElementReads(EndianType endian)
        {
            var bytes = AllPrimitiveData(endian == EndianType.BigEndian);

            var (obj, position) = Read(AllPrimitiveVectors(), bytes, endian);

            Assert.Equal(bytes.Length, position);
            object[] Values(string name) => Assert.IsType<List<object>>(obj[name]).ToArray();
            Assert.Equal(new object[] { (sbyte)-1, (sbyte)2, (sbyte)-128 }, Values("s8"));
            Assert.Equal(new object[] { (byte)200, (byte)3 }, Values("u8"));
            Assert.Equal(new object[] { true, false, true }, Values("flags"));
            Assert.Equal(new object[] { (short)-300, (short)7 }, Values("s16"));
            Assert.Equal(new object[] { (ushort)65000 }, Values("u16"));
            Assert.Equal(new object[] { -5, int.MaxValue }, Values("s32"));
            Assert.Equal(new object[] { 4000000000u }, Values("u32"));
            Assert.Equal(new object[] { 1.5f, -0.1f }, Values("f32"));
            Assert.Equal(new object[] { -9000000000L }, Values("s64"));
            Assert.Equal(new object[] { ulong.MaxValue }, Values("u64"));
            Assert.Equal(new object[] { Math.PI }, Values("f64"));
            Assert.Equal(99, obj["m_After"]);
            Assert.Equal("[1.5,-0.1]", JsonConvert.SerializeObject(obj["f32"]));
        }

        [Fact]
        public void PrimitiveVectors_DumpOneLinePerElement_AsElementReadsDid()
        {
            var (text, position) = Dump(AllPrimitiveVectors(), AllPrimitiveData(false));

            Assert.Equal(AllPrimitiveData(false).Length, position);
            Assert.Contains(
                "\tvector s16\r\n" +
                "\t\tArray Array\r\n" +
                "\t\tint size = 2\r\n" +
                "\t\t\t[0]\r\n\t\t\tSInt16 data = -300\r\n" +
                "\t\t\t[1]\r\n\t\t\tSInt16 data = 7\r\n" +
                "\tvector u16\r\n", text);
            Assert.Contains("\t\t\t[1]\r\n\t\t\tbool data = False\r\n", text);
            Assert.Contains("\t\t\t[0]\r\n\t\t\tfloat data = " + 1.5f + "\r\n", text);
            Assert.Contains("\t\t\t[0]\r\n\t\t\tUInt64 data = " + ulong.MaxValue + "\r\n", text);
            Assert.EndsWith("\tint m_After = 99\r\n", text);
        }

        // An array longer than what is left is read element by element, and fails where it always did
        [Fact]
        public void APrimitiveVectorPastTheEnd_FailsAsBefore()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "int", "m_Before", byteSize: 4)
                .Vector(1, "m_Values", "int", 4)
                .Node(1, "int", "m_After", byteSize: 4);
            var bytes = new Bytes().Int(1).Int(1000).Int(5).Int(6).ToArray();

            var (obj, _) = Read(tree, bytes);
            Assert.Equal(1, obj["m_Before"]);
            Assert.True(obj.Contains("m_Values"));
            Assert.Null(obj["m_Values"]);
            Assert.False(obj.Contains("m_After"));

            Assert.Throws<EndOfStreamException>(() => Dump(tree, bytes));
        }

        // An element that aligns itself after each read is left to the element reads
        [Fact]
        public void AnAlignedElement_IsReadOneByOne()
        {
            var tree = new Tree()
                .Node(0, "MonoBehaviour", "Base")
                .Node(1, "vector", "m_Flags")
                .Node(2, "Array", "Array", Align)
                .Node(3, "int", "size", byteSize: 4)
                .Node(3, "bool", "data", Align, 1)
                .Node(1, "int", "m_After", byteSize: 4);
            var bytes = new Bytes().Int(2).Raw(1, 0, 0, 0, 0, 0, 0, 0).Int(99).ToArray();

            var (obj, position) = Read(tree, bytes);

            Assert.Equal(bytes.Length, position);
            Assert.Equal(new object[] { true, false }, Assert.IsType<List<object>>(obj["m_Flags"]));
            Assert.Equal(99, obj["m_After"]);
        }
    }
}
