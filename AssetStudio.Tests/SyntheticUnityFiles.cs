using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace AssetStudio.Tests
{
    // Small Unity files built byte by byte, for loading tests that need a real file but not a game
    internal static class SyntheticUnityFiles
    {
        public sealed class SerializedObject
        {
            public long PathID;
            public int ClassID;
            public byte[] Data;
        }

        // A serialized file of format 22 (Unity 2020.1 on) without type trees: header, the objects' classes, the
        // object table, externals by name, and the objects' data
        public static byte[] AssetsFile(string unityVersion, IEnumerable<string> externals = null, params SerializedObject[] objects)
        {
            return Build(unityVersion, externals, null, objects);
        }

        // The same with a type tree for each class: typeTrees holds the nodes of each class ID the objects use
        public static byte[] AssetsFileWithTypeTrees(string unityVersion, IReadOnlyDictionary<int, List<TypeTreeNode>> typeTrees, params SerializedObject[] objects)
        {
            return Build(unityVersion, null, typeTrees, objects);
        }

        private static byte[] Build(string unityVersion, IEnumerable<string> externals, IReadOnlyDictionary<int, List<TypeTreeNode>> typeTrees, SerializedObject[] objects)
        {
            var meta = new MemoryStream();
            var w = new BinaryWriter(meta); // little endian, as the header's endianness byte says
            void Str(string s)
            {
                w.Write(Encoding.UTF8.GetBytes(s));
                w.Write((byte)0);
            }
            void Align()
            {
                while ((48 + meta.Position) % 4 != 0)
                    w.Write((byte)0);
            }

            Str(unityVersion);
            w.Write(19);          // StandaloneWindows64
            w.Write(typeTrees != null); // type trees or none
            var classes = new List<int>();
            foreach (var o in objects)
            {
                if (!classes.Contains(o.ClassID))
                    classes.Add(o.ClassID);
            }
            w.Write(classes.Count);
            foreach (var classID in classes)
            {
                w.Write(classID);
                w.Write(false);       // m_IsStrippedType
                w.Write((short)-1);   // m_ScriptTypeIndex
                if (classID == 114)
                    w.Write(new byte[16]); // m_ScriptID
                w.Write(new byte[16]);     // m_OldTypeHash
                if (typeTrees != null)
                    WriteTypeTree(w, typeTrees[classID]);
            }

            w.Write(objects.Length);
            var dataOffsets = new List<long>();
            long dataSize = 0;
            foreach (var o in objects)
            {
                dataOffsets.Add(dataSize);
                dataSize += o.Data.Length;
                while (dataSize % 8 != 0)
                    dataSize++;
            }
            for (int i = 0; i < objects.Length; i++)
            {
                Align();
                w.Write(objects[i].PathID);
                w.Write(dataOffsets[i]);
                w.Write((uint)objects[i].Data.Length);
                w.Write(classes.IndexOf(objects[i].ClassID));
            }
            w.Write(0); // scripts

            var externalList = new List<string>(externals ?? Array.Empty<string>());
            w.Write(externalList.Count);
            foreach (var external in externalList)
            {
                Str("");
                w.Write(new byte[16]); // guid
                w.Write(0);            // type
                Str(external);
            }
            w.Write(0); // reference types
            Str("");    // userInformation
            w.Flush();

            var metadataSize = meta.Length;
            var dataOffset = 48 + metadataSize;
            while (dataOffset % 16 != 0)
                dataOffset++;
            var fileSize = dataOffset + dataSize;

            var file = new byte[fileSize];
            // Header: big endian whatever the file's endianness
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8), 22);
            file[16] = 0; // little endian
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(20), (uint)metadataSize);
            BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(24), fileSize);
            BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(32), dataOffset);
            meta.ToArray().CopyTo(file, 48);
            for (int i = 0; i < objects.Length; i++)
            {
                objects[i].Data.CopyTo(file, dataOffset + dataOffsets[i]);
            }
            return file;
        }

        // A type tree blob as format 19 on writes it: the nodes (32 bytes each), then a buffer of their type and name
        // strings, then the class's type dependencies (none)
        private static void WriteTypeTree(BinaryWriter w, List<TypeTreeNode> nodes)
        {
            var strings = new MemoryStream();
            var offsets = new Dictionary<string, uint>();
            uint Offset(string s)
            {
                if (!offsets.TryGetValue(s, out var offset))
                {
                    offset = (uint)strings.Length;
                    offsets[s] = offset;
                    var bytes = Encoding.UTF8.GetBytes(s);
                    strings.Write(bytes, 0, bytes.Length);
                    strings.WriteByte(0);
                }
                return offset;
            }
            var named = new List<(uint type, uint name)>();
            foreach (var node in nodes)
                named.Add((Offset(node.m_Type), Offset(node.m_Name)));

            w.Write(nodes.Count);
            w.Write((int)strings.Length);
            for (int i = 0; i < nodes.Count; i++)
            {
                w.Write((ushort)1);                // m_Version
                w.Write((byte)nodes[i].m_Level);
                w.Write((byte)0);                  // m_TypeFlags
                w.Write(named[i].type);
                w.Write(named[i].name);
                w.Write(nodes[i].m_ByteSize);
                w.Write(i);                        // m_Index
                w.Write(nodes[i].m_MetaFlag);
                w.Write(0UL);                      // m_RefTypeHash
            }
            w.Write(strings.ToArray());
            w.Write(0); // m_TypeDependencies
        }

        // A WebGL data file (UnityWebData1.0): a header listing each file's offset, length and path, then the files
        public static byte[] WebData(params (string path, byte[] data)[] files)
        {
            var signature = Encoding.ASCII.GetBytes("UnityWebData1.0\0");
            var headLength = signature.Length + 4;
            foreach (var (path, _) in files)
                headLength += 12 + Encoding.UTF8.GetByteCount(path);

            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(signature);
            w.Write(headLength);
            var offset = headLength;
            foreach (var (path, data) in files)
            {
                var pathBytes = Encoding.UTF8.GetBytes(path);
                w.Write(offset);
                w.Write(data.Length);
                w.Write(pathBytes.Length);
                w.Write(pathBytes);
                offset += data.Length;
            }
            foreach (var (_, data) in files)
                w.Write(data);
            w.Flush();
            return ms.ToArray();
        }

        public static byte[] GZip(byte[] data)
        {
            var ms = new MemoryStream();
            using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                gz.Write(data, 0, data.Length);
            return ms.ToArray();
        }

        // Brotli as Unity writes it for WebGL: a metadata block saying "UnityWeb Compressed Content (brotli)" right
        // after the stream header, which puts "brotli" at offset 0x20 where FileReader looks for it
        public static byte[] UnityBrotli(byte[] data)
        {
            byte[] encoded;
            using (var encoder = new BrotliEncoder(5, 22))
            {
                var buffer = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
                encoder.Compress(data, buffer, out _, out var written, isFinalBlock: true);
                encoded = buffer.AsSpan(0, written).ToArray();
            }

            // The window size header: 1, 4 or 7 bits
            var headerBits = (encoded[0] & 1) == 0 ? 1 : ((encoded[0] >> 1) & 7) != 0 ? 4 : 7;
            var comment = Encoding.ASCII.GetBytes("UnityWeb Compressed Content (brotli)");
            var bits = new BitWriter();
            for (int i = 0; i < headerBits; i++)
                bits.Write(Bit(encoded, i), 1);
            bits.Write(0, 1);                  // ISLAST
            bits.Write(3, 2);                  // MNIBBLES "0": a metadata block
            bits.Write(0, 1);                  // reserved
            bits.Write(1, 2);                  // MSKIPBYTES
            bits.Write(comment.Length - 1, 8); // MSKIPLEN - 1
            bits.AlignToByte();
            foreach (var b in comment)
                bits.Write(b, 8);
            // The encoder's own blocks, after its header
            for (int i = headerBits; i < encoded.Length * 8; i++)
                bits.Write(Bit(encoded, i), 1);
            return bits.ToArray();
        }

        private static int Bit(byte[] bytes, int index) => (bytes[index / 8] >> (index % 8)) & 1;

        // Brotli packs bits from the lowest bit of each byte up
        private sealed class BitWriter
        {
            private readonly List<byte> bytes = new();
            private int bitCount;

            public void Write(int value, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    if (bitCount % 8 == 0)
                        bytes.Add(0);
                    if (((value >> i) & 1) != 0)
                        bytes[^1] |= (byte)(1 << (bitCount % 8));
                    bitCount++;
                }
            }

            public void AlignToByte() => bitCount = (bitCount + 7) / 8 * 8;

            public byte[] ToArray() => bytes.ToArray();
        }

        public static byte[] Zip(params (string path, byte[] data)[] entries)
        {
            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (path, data) in entries)
                {
                    if (data == null)
                    {
                        zip.CreateEntry(path); // a folder
                        continue;
                    }
                    using var stream = zip.CreateEntry(path).Open();
                    stream.Write(data, 0, data.Length);
                }
            }
            return ms.ToArray();
        }

        public static byte[] Bytes(int count, int seed)
        {
            var bytes = new byte[count];
            new Random(seed).NextBytes(bytes);
            return bytes;
        }
    }
}
