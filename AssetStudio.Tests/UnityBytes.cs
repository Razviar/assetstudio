using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetStudio;

namespace AssetStudio.Tests
{
    // Little-endian bytes as Unity writes them, to build synthetic files and objects
    internal sealed class UnityBytes
    {
        private readonly MemoryStream ms = new();
        private readonly BinaryWriter w;

        public UnityBytes() => w = new BinaryWriter(ms);

        public long Length => ms.Length;

        public UnityBytes I8(sbyte v) { w.Write(v); return this; }
        public UnityBytes U8(byte v) { w.Write(v); return this; }
        public UnityBytes Bool(bool v) { w.Write(v); return this; }
        public UnityBytes I16(short v) { w.Write(v); return this; }
        public UnityBytes U16(ushort v) { w.Write(v); return this; }
        public UnityBytes I32(int v) { w.Write(v); return this; }
        public UnityBytes U32(uint v) { w.Write(v); return this; }
        public UnityBytes I64(long v) { w.Write(v); return this; }
        public UnityBytes U64(ulong v) { w.Write(v); return this; }
        public UnityBytes F32(float v) { w.Write(v); return this; }
        public UnityBytes F32s(params float[] v) { foreach (var x in v) w.Write(x); return this; }
        public UnityBytes Raw(byte[] v) { w.Write(v); return this; }
        public UnityBytes Zeros(int n) => Raw(new byte[n]);

        public UnityBytes Align(int to = 4)
        {
            while (ms.Length % to != 0)
                w.Write((byte)0);
            return this;
        }

        // An aligned string: length, bytes, padding to 4
        public UnityBytes Str(string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            return I32(b.Length).Raw(b).Align();
        }

        public UnityBytes CStr(string s) => Raw(Encoding.UTF8.GetBytes(s)).U8(0);

        public UnityBytes BE32(uint v)
        {
            var b = BitConverter.GetBytes(v);
            Array.Reverse(b);
            return Raw(b);
        }

        public UnityBytes BE64(long v)
        {
            var b = BitConverter.GetBytes(v);
            Array.Reverse(b);
            return Raw(b);
        }

        public UnityBytes BE16(ushort v)
        {
            var b = BitConverter.GetBytes(v);
            Array.Reverse(b);
            return Raw(b);
        }

        public UnityBytes Do(Action<UnityBytes> write)
        {
            write(this);
            return this;
        }

        public byte[] ToArray() => ms.ToArray();
    }

    internal sealed record TreeNode(int Level, string Type, string Name, int MetaFlag = 0, byte TypeFlags = 0, ulong RefTypeHash = 0);

    internal static class TypeTreeBytes
    {
        public const int Align = 0x4000;

        // A shared sub-tree's hash: 16 bytes of one value
        public static byte[] Hash(byte seed) => Enumerable.Repeat(seed, 16).ToArray();

        public static string Hex(byte[] hash) => Convert.ToHexString(hash);

        // How Unity lays out a string field
        public static List<TreeNode> String(int level, string name) => new()
        {
            new(level, "string", name),
            new(level + 1, "Array", "Array", Align),
            new(level + 2, "int", "size"),
            new(level + 2, "char", "data"),
        };

        // An object with two strings, laid out as a TextAsset: m_Name and m_Script
        public static List<TreeNode> TextAsset() =>
            new List<TreeNode> { new(0, "TextAsset", "Base") }
            .Concat(String(1, "m_Name"))
            .Concat(String(1, "m_Script"))
            .ToList();

        public static byte[] TextAssetData(string name, string script) => new UnityBytes().Str(name).Str(script).ToArray();

        // The blob of format 12 and up (nodes with m_RefTypeHash from format 19)
        public static void Blob(UnityBytes b, IList<TreeNode> nodes)
        {
            var strings = new MemoryStream();
            var offsets = new Dictionary<string, uint>();
            uint Offset(string s)
            {
                if (!offsets.TryGetValue(s, out var o))
                {
                    o = (uint)strings.Length;
                    offsets[s] = o;
                    var bytes = Encoding.ASCII.GetBytes(s);
                    strings.Write(bytes, 0, bytes.Length);
                    strings.WriteByte(0);
                }
                return o;
            }
            var entries = nodes.Select(n => (Node: n, TypeOffset: Offset(n.Type), NameOffset: Offset(n.Name))).ToList();
            b.I32(nodes.Count).I32((int)strings.Length);
            for (int i = 0; i < entries.Count; i++)
            {
                var (n, typeOffset, nameOffset) = entries[i];
                b.U16(1).U8((byte)n.Level).U8(n.TypeFlags).U32(typeOffset).U32(nameOffset).I32(-1).I32(i).I32(n.MetaFlag).U64(n.RefTypeHash);
            }
            b.Raw(strings.ToArray());
        }

        // Format 23 and up: "mhtt", the tree's format, the blob, and the shared sub-trees' hashes when given
        public static byte[] Record(int format, IList<TreeNode> nodes, IList<byte[]> subTreeHashes = null)
        {
            var b = new UnityBytes().Raw(Encoding.ASCII.GetBytes("mhtt")).I32(format);
            Blob(b, nodes);
            if (subTreeHashes != null)
            {
                b.U32((uint)subTreeHashes.Count);
                foreach (var hash in subTreeHashes)
                {
                    b.Raw(hash);
                }
            }
            return b.ToArray();
        }
    }

    // A serialized file of format 22 and up, little-endian, for StandaloneWindows64
    internal sealed class SerializedFileBytes
    {
        public int Format = 22;
        public string UnityVersion = "6000.0.58f2";
        public bool TypeTrees;
        public readonly List<TypeEntry> Types = new();
        public readonly List<ObjectEntry> Objects = new();
        public readonly List<SubTreeEntry> SubTrees = new();

        public sealed class TypeEntry
        {
            public int ClassID;
            public byte[] Hash = new byte[16];
            public List<TreeNode> Nodes;            // null: stored outside the file (format 23 and up)
            public List<byte[]> SubTreeHashes;      // written after the blob when not null
        }

        public sealed class SubTreeEntry
        {
            public byte[] Hash;
            public List<TreeNode> Nodes;            // null: stored outside the file
            public List<byte[]> SubTreeHashes = new();
        }

        public sealed record ObjectEntry(long PathID, int TypeIndex, byte[] Data);

        public byte[] Build()
        {
            var offsets = new List<long>();
            var data = new UnityBytes();
            foreach (var obj in Objects)
            {
                data.Align(16);
                offsets.Add(data.Length);
                data.Raw(obj.Data);
            }
            var dataBytes = data.ToArray();

            var meta = new UnityBytes();
            meta.CStr(UnityVersion).I32((int)BuildTarget.StandaloneWindows64).Bool(TypeTrees).I32(Types.Count);
            foreach (var type in Types)
            {
                meta.I32(type.ClassID).Bool(false).I16(-1);
                meta.Zeros(16); // m_OldTypeHash
                if (TypeTrees)
                {
                    if (Format >= 23)
                    {
                        meta.Raw(type.Hash);
                        if (type.Nodes == null)
                        {
                            meta.U32(0);
                        }
                        else
                        {
                            var record = TypeTreeBytes.Record(Format, type.Nodes, type.SubTreeHashes);
                            meta.U32((uint)record.Length).Raw(record);
                        }
                    }
                    else
                    {
                        TypeTreeBytes.Blob(meta, type.Nodes);
                    }
                    meta.I32(0); // m_TypeDependencies
                }
            }
            meta.I32(Objects.Count);
            for (int i = 0; i < Objects.Count; i++)
            {
                meta.Align();
                meta.I64(Objects[i].PathID).I64(offsets[i]).U32((uint)Objects[i].Data.Length).I32(Objects[i].TypeIndex);
            }
            meta.I32(0); // script types
            meta.I32(0); // externals
            meta.I32(0); // reference types
            if (Format >= 26)
            {
                meta.U32((uint)SubTrees.Count);
                foreach (var subTree in SubTrees)
                {
                    meta.Raw(subTree.Hash);
                    if (subTree.Nodes == null)
                    {
                        meta.U32(0);
                    }
                    else
                    {
                        var record = TypeTreeBytes.Record(Format, subTree.Nodes, subTree.SubTreeHashes);
                        meta.U32((uint)record.Length).Raw(record);
                    }
                }
            }
            meta.CStr("user information");
            var metaBytes = meta.ToArray();

            const int headerSize = 48;
            var dataOffset = (headerSize + metaBytes.Length + 15) / 16 * 16;
            var fileSize = dataOffset + dataBytes.Length;
            var file = new UnityBytes()
                .BE32(0).BE32(0).BE32((uint)Format).BE32(0)
                .U8(0).Zeros(3)
                .BE32((uint)metaBytes.Length).BE64(fileSize).BE64(dataOffset).BE64(0)
                .Raw(metaBytes);
            file.Zeros(dataOffset - (int)file.Length).Raw(dataBytes);
            return file.ToArray();
        }

        public static AssetsManager Manager() => new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };

        public static SerializedFile Load(byte[] bytes, AssetsManager manager, string path = null)
        {
            path ??= Path.Combine(Path.GetTempPath(), "assetstudio-tests", "level0");
            return new SerializedFile(new FileReader(path, new MemoryStream(bytes)), manager);
        }

        public static ObjectReader ReaderOf(SerializedFile file, int index = 0)
        {
            var reader = new ObjectReader(file.reader, file, file.m_Objects[index], file.assetsManager.Game);
            reader.Reset();
            return reader;
        }

        // A reader over one object's bytes in a file of the given Unity version, without type trees
        // (not a MonoBehaviour: its type would need a script ID)
        public static ObjectReader ReaderFor(string unityVersion, byte[] data, ClassIDType type = ClassIDType.TextAsset)
        {
            var builder = new SerializedFileBytes { UnityVersion = unityVersion };
            builder.Types.Add(new TypeEntry { ClassID = (int)type });
            builder.Objects.Add(new ObjectEntry(1, 0, data));
            return ReaderOf(Load(builder.Build(), Manager()));
        }
    }
}
