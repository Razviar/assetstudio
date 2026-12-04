using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text;
using AssetStudio;
using Xunit;
using static AssetStudio.Tests.TypeTreeBytes;

namespace AssetStudio.Tests
{
    // Unity 6000.5 and up: serialized file formats 23 to 26, UnityFS bundle format 9 and "cah:/" resource paths.
    // Synthetic bytes, laid out as AssetStudioMod and UnityPy read them.
    public class NewerFormatsTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "assetstudio-tests-" + Guid.NewGuid().ToString("N"));

        public NewerFormatsTests()
        {
            Directory.CreateDirectory(root);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
        }

        private static readonly string[] TextAssetShape = TextAsset().Select(x => $"{x.Level} {x.Type} {x.Name} {x.MetaFlag}").ToArray();

        private static string[] Shape(TypeTree tree) => tree.m_Nodes.Select(x => $"{x.m_Level} {x.m_Type} {x.m_Name} {x.m_MetaFlag}").ToArray();

        // A file with one TextAsset type and one object "hello" / "world"
        private static SerializedFileBytes OneTextAsset(int format, List<TreeNode> nodes, List<byte[]> subTreeHashes = null, byte[] hash = null)
        {
            var builder = new SerializedFileBytes { Format = format, UnityVersion = "6000.7.0b2", TypeTrees = true };
            builder.Types.Add(new SerializedFileBytes.TypeEntry { ClassID = (int)ClassIDType.TextAsset, Nodes = nodes, SubTreeHashes = subTreeHashes, Hash = hash ?? Hash(0x11) });
            builder.Objects.Add(new SerializedFileBytes.ObjectEntry(1, 0, TextAssetData("hello", "world")));
            return builder;
        }

        // The object read by its type tree
        private static void AssertReadsByTree(SerializedFile file)
        {
            var tree = file.m_Types[0].m_Type;
            Assert.NotNull(tree);
            Assert.Equal(TextAssetShape, Shape(tree));
            Assert.DoesNotContain(tree.m_Nodes, x => (x.m_TypeFlags & SerializedFile.SharedSubTreeFlag) != 0);
            var obj = TypeTreeHelper.ReadType(tree.m_Nodes, SerializedFileBytes.ReaderOf(file), file.m_RefTypes);
            Assert.Equal("hello", obj["m_Name"]);
            Assert.Equal("world", obj["m_Script"]);
        }

        // Everything after the types was read from the right place
        private static void AssertRestOfFile(SerializedFile file)
        {
            Assert.Single(file.m_Objects);
            Assert.Equal(1, file.m_Objects[0].m_PathID);
            Assert.Equal("user information", file.userInformation);
        }

        [Fact]
        public void Format22_TypeTreeIsABlobAsBefore()
        {
            var file = SerializedFileBytes.Load(OneTextAsset(22, TextAsset()).Build(), SerializedFileBytes.Manager());

            Assert.False(file.HasPendingTypeTrees);
            AssertReadsByTree(file);
            AssertRestOfFile(file);
        }

        [Theory]
        [InlineData(23)]
        [InlineData(24)]
        [InlineData(25)]
        public void Format23To25_TypeTreeIsAHashedRecord(int format)
        {
            var file = SerializedFileBytes.Load(OneTextAsset(format, TextAsset()).Build(), SerializedFileBytes.Manager());

            Assert.False(file.HasPendingTypeTrees);
            AssertReadsByTree(file);
            AssertRestOfFile(file);
        }

        // UnityPy reads a sub-tree hash list after the blob from format 23, AssetStudioMod only from 26: a record
        // whose size leaves room for exactly one list has one
        [Theory]
        [InlineData(23, 0)]
        [InlineData(23, 2)]
        [InlineData(25, 1)]
        public void Format23To25_ReadsAHashListWhenTheSizeHasOne(int format, int count)
        {
            var hashes = Enumerable.Range(0, count).Select(i => Hash((byte)(0x40 + i))).ToList();
            var file = SerializedFileBytes.Load(OneTextAsset(format, TextAsset(), hashes).Build(), SerializedFileBytes.Manager());

            AssertReadsByTree(file);
            AssertRestOfFile(file);
        }

        [Fact]
        public void Format23_TreeStoredOutside_IsFoundAmongTheLoadedFiles()
        {
            var manager = SerializedFileBytes.Manager();
            var hash = Hash(0x5A);
            manager.resourceFileReaders[Hex(hash)] = new BinaryReader(new MemoryStream(Record(23, TextAsset())));

            var file = SerializedFileBytes.Load(OneTextAsset(23, null, hash: hash).Build(), manager);

            Assert.True(file.HasPendingTypeTrees);
            Assert.Null(file.m_Types[0].m_Type);
            AssertRestOfFile(file);

            file.ResolveTypeTrees();

            Assert.False(file.HasPendingTypeTrees);
            AssertReadsByTree(file);
        }

        [Fact]
        public void Format23_TreeStoredOutside_IsFoundNextToTheFile()
        {
            var hash = Hash(0x5B);
            File.WriteAllBytes(Path.Combine(root, Hex(hash)), Record(23, TextAsset()));

            var file = SerializedFileBytes.Load(OneTextAsset(23, null, hash: hash).Build(), SerializedFileBytes.Manager(), Path.Combine(root, "level0"));
            file.ResolveTypeTrees();

            AssertReadsByTree(file);
        }

        [Fact]
        public void Format23_TreeStoredOutside_NotFound_ReadsWithoutATree()
        {
            var file = SerializedFileBytes.Load(OneTextAsset(23, null).Build(), SerializedFileBytes.Manager(), Path.Combine(root, "level0"));

            file.ResolveTypeTrees();

            Assert.False(file.HasPendingTypeTrees);
            Assert.Null(file.m_Types[0].m_Type);
            AssertRestOfFile(file);
        }

        [Fact]
        public void Format23_LoadFiles_ResolvesTheTreeBeforeReadingObjects()
        {
            var hash = Hash(0x5C);
            File.WriteAllBytes(Path.Combine(root, "level0"), OneTextAsset(23, null, hash: hash).Build());
            File.WriteAllBytes(Path.Combine(root, Hex(hash)), Record(23, TextAsset()));
            var manager = SerializedFileBytes.Manager();

            manager.LoadFiles(root);

            var file = Assert.Single(manager.assetsFileList);
            AssertReadsByTree(file);
            var textAsset = Assert.IsType<TextAsset>(Assert.Single(file.Objects));
            Assert.Equal("hello", textAsset.m_Name);
            Assert.Contains("world", textAsset.Dump());
            manager.Clear();
        }

        // Format 26: a node flagged 0x20 stands for a shared sub-tree, listed after the reference types
        private static List<TreeNode> TextAssetSharingStrings() => new()
        {
            new(0, "TextAsset", "Base"),
            new(1, "string", "m_Name", TypeFlags: 0x20, RefTypeHash: 0),
            new(1, "string", "m_Script", TypeFlags: 0x20, RefTypeHash: 0),
        };

        private static List<TreeNode> StringSubTree() => String(0, "string");

        [Fact]
        public void Format26_SharedSubTree_IsSplicedIn()
        {
            var shared = Hash(0x26);
            var builder = OneTextAsset(26, TextAssetSharingStrings(), new List<byte[]> { shared });
            builder.SubTrees.Add(new SerializedFileBytes.SubTreeEntry { Hash = shared, Nodes = StringSubTree() });

            var file = SerializedFileBytes.Load(builder.Build(), SerializedFileBytes.Manager());

            Assert.False(file.HasPendingTypeTrees);
            AssertReadsByTree(file);
            AssertRestOfFile(file);
        }

        [Fact]
        public void Format26_SubTreesNest()
        {
            var stringTree = Hash(0x31);
            var charArray = Hash(0x32);
            var builder = OneTextAsset(26, TextAssetSharingStrings(), new List<byte[]> { stringTree });
            builder.SubTrees.Add(new SerializedFileBytes.SubTreeEntry
            {
                Hash = stringTree,
                Nodes = new() { new(0, "string", "string"), new(1, "Array", "Array", Align, 0x20, 0) },
                SubTreeHashes = new() { charArray },
            });
            builder.SubTrees.Add(new SerializedFileBytes.SubTreeEntry
            {
                Hash = charArray,
                Nodes = new() { new(0, "Array", "Array", Align), new(1, "int", "size"), new(1, "char", "data") },
            });

            var file = SerializedFileBytes.Load(builder.Build(), SerializedFileBytes.Manager());

            AssertReadsByTree(file);
        }

        [Fact]
        public void Format26_SubTreeOfAnotherFile_IsUsed_WhicheverLoadsFirst()
        {
            var shared = Hash(0x27);
            var holder = OneTextAsset(26, TextAsset());
            holder.SubTrees.Add(new SerializedFileBytes.SubTreeEntry { Hash = shared, Nodes = StringSubTree() });
            var user = OneTextAsset(26, TextAssetSharingStrings(), new List<byte[]> { shared });
            user.SubTrees.Add(new SerializedFileBytes.SubTreeEntry { Hash = shared, Nodes = null });

            // the holder first: the user's tree is complete as it loads
            var manager = SerializedFileBytes.Manager();
            SerializedFileBytes.Load(holder.Build(), manager);
            var after = SerializedFileBytes.Load(user.Build(), manager);
            Assert.False(after.HasPendingTypeTrees);
            AssertReadsByTree(after);

            // the user first: its tree waits for the holder
            manager = SerializedFileBytes.Manager();
            var before = SerializedFileBytes.Load(user.Build(), manager);
            Assert.True(before.HasPendingTypeTrees);
            SerializedFileBytes.Load(holder.Build(), manager);
            before.ResolveTypeTrees();
            AssertReadsByTree(before);
        }

        [Fact]
        public void Format26_SubTreeNotFound_DropsTheTree()
        {
            var shared = Hash(0x28);
            var builder = OneTextAsset(26, TextAssetSharingStrings(), new List<byte[]> { shared });
            builder.SubTrees.Add(new SerializedFileBytes.SubTreeEntry { Hash = shared, Nodes = null });

            var file = SerializedFileBytes.Load(builder.Build(), SerializedFileBytes.Manager(), Path.Combine(root, "level0"));
            file.ResolveTypeTrees();

            Assert.Null(file.m_Types[0].m_Type);
            AssertRestOfFile(file);
        }

        [Fact]
        public void Format26_SubTreeIndexOutOfRange_DropsTheTree()
        {
            var nodes = TextAssetSharingStrings();
            nodes[1] = nodes[1] with { RefTypeHash = 5 };
            var builder = OneTextAsset(26, nodes, new List<byte[]>());

            var file = SerializedFileBytes.Load(builder.Build(), SerializedFileBytes.Manager());
            file.ResolveTypeTrees();

            Assert.Null(file.m_Types[0].m_Type);
            AssertRestOfFile(file);
        }

        [Fact]
        public void FormatNewerThanKnown_ReadsAsTheLatest()
        {
            var shared = Hash(0x29);
            var builder = OneTextAsset(27, TextAssetSharingStrings(), new List<byte[]> { shared });
            builder.SubTrees.Add(new SerializedFileBytes.SubTreeEntry { Hash = shared, Nodes = StringSubTree() });

            var file = SerializedFileBytes.Load(builder.Build(), SerializedFileBytes.Manager());

            Assert.Equal(27, (int)file.header.m_Version);
            AssertReadsByTree(file);
            AssertRestOfFile(file);
        }

        // A UnityFS bundle with uncompressed blocks. From format 9 each block says where it starts, and blocks are
        // padded to 16 bytes: the padding here is junk, so a reader that ignores the offsets gets the wrong bytes.
        private static byte[] Bundle(uint format, IList<byte[]> blocks)
        {
            var padded = format >= 9;
            var info = new UnityBytes().Zeros(16).BE32((uint)blocks.Count);
            long offset = 0;
            foreach (var block in blocks)
            {
                info.BE32((uint)block.Length).BE32((uint)block.Length).BE16(0);
                if (format >= 9)
                {
                    info.BE64(offset);
                }
                offset += padded ? (block.Length + 15) / 16 * 16 : block.Length;
            }
            info.BE32(1).BE64(0).BE64(blocks.Sum(x => x.Length)).BE32(4).CStr("CAB-test");
            var infoBytes = info.ToArray();

            var b = new UnityBytes().CStr("UnityFS").BE32(format).CStr("5.x.x").CStr("6000.7.0b2")
                .BE64(0).BE32((uint)infoBytes.Length).BE32((uint)infoBytes.Length).BE32(0x40); // blocks and directory info combined
            if (format >= 7)
            {
                b.Align(16);
            }
            b.Raw(infoBytes);
            foreach (var block in blocks)
            {
                b.Raw(block);
                if (padded)
                {
                    b.Raw(Enumerable.Repeat((byte)0xEE, (16 - block.Length % 16) % 16).ToArray());
                }
            }
            return b.ToArray();
        }

        [Theory]
        [InlineData(6u)]
        [InlineData(7u)]
        [InlineData(8u)]
        [InlineData(9u)]
        public void Bundle_ReadsTheBlocksOfEachFormat(uint format)
        {
            var blocks = new List<byte[]> { Encoding.ASCII.GetBytes("ABCDE"), Encoding.ASCII.GetBytes("FGHIJK") };
            using var reader = new FileReader(Path.Combine(root, "test.bundle"), new MemoryStream(Bundle(format, blocks)));

            var bundle = new BundleFile(reader, GameManager.GetGame(GameType.Normal));

            var file = Assert.Single(bundle.fileList);
            Assert.Equal("CAB-test", file.fileName);
            Assert.Equal("ABCDEFGHIJK", Encoding.ASCII.GetString(((MemoryStream)file.stream).ToArray()));
        }

        // --- Bundle fixes from AssetStudioMod: blocks info at the end, 2019.4 padding, decompressed size checks

        private const ushort Lzma = 1;
        private const ushort Zstd = 5;

        private sealed record BundleBlock(byte[] Stored, uint Size, ushort Flags = 0)
        {
            public static BundleBlock Raw(string text) => new(Encoding.ASCII.GetBytes(text), (uint)text.Length);
        }

        // A UnityFS bundle of format 6 or 7 with one file made of its blocks
        private sealed class FsBundle
        {
            public uint Format = 6;
            public string Revision = "2019.4.40f1";
            public bool InfoAtEnd;
            public bool LzmaInfo;
            public bool PadHeader;          // zeros to 16 bytes after the header (always from format 7)
            public uint? InfoSizeClaim;     // the blocks info's size written in the header, when not its real size
            public long? SizeField;         // the bundle size written in the header, when not the real one
            public byte[] InfoHash = new byte[16];
            public string FileName = "CAB-test";
            public List<BundleBlock> Blocks = new();

            public byte[] Build()
            {
                var info = new UnityBytes().Raw(InfoHash).BE32((uint)Blocks.Count);
                foreach (var block in Blocks)
                {
                    info.BE32(block.Size).BE32((uint)block.Stored.Length).BE16(block.Flags);
                }
                info.BE32(1).BE64(0).BE64(Blocks.Sum(x => x.Size)).BE32(4).CStr(FileName);
                var infoBytes = info.ToArray();
                var claim = InfoSizeClaim ?? (uint)infoBytes.Length;
                var stored = LzmaInfo ? LzmaBytes(infoBytes, endMarker: claim != infoBytes.Length) : infoBytes;
                var flags = 0x40u | (LzmaInfo ? Lzma : 0u) | (InfoAtEnd ? 0x80u : 0u);

                byte[] Assemble(long size)
                {
                    var b = new UnityBytes().CStr("UnityFS").BE32(Format).CStr("5.x.x").CStr(Revision)
                        .BE64(size).BE32((uint)stored.Length).BE32(claim).BE32(flags);
                    if (Format >= 7 || PadHeader)
                    {
                        b.Align(16);
                    }
                    if (!InfoAtEnd)
                    {
                        b.Raw(stored);
                    }
                    foreach (var block in Blocks)
                    {
                        b.Raw(block.Stored);
                    }
                    if (InfoAtEnd)
                    {
                        b.Raw(stored);
                    }
                    return b.ToArray();
                }
                var length = Assemble(0).Length;
                return Assemble(SizeField ?? length);
            }
        }

        private static byte[] LzmaBytes(byte[] data, bool endMarker = false)
        {
            var encoder = new SevenZip.Compression.LZMA.Encoder();
            encoder.SetCoderProperties(new[] { SevenZip.CoderPropID.DictionarySize, SevenZip.CoderPropID.EndMarker }, new object[] { 1 << 16, endMarker });
            var output = new MemoryStream();
            encoder.WriteCoderProperties(output);
            encoder.Code(new MemoryStream(data), output, data.Length, -1, null);
            return output.ToArray();
        }

        private static byte[] ZstdBytes(byte[] data)
        {
            using var compressor = new ZstdSharp.Compressor();
            return compressor.Wrap(data).ToArray();
        }

        private BundleFile ReadBundle(byte[] bytes) => ReadBundle(new MemoryStream(bytes));

        private BundleFile ReadBundle(Stream stream)
        {
            using var reader = new FileReader(Path.Combine(root, "test.bundle"), stream, true);
            return new BundleFile(reader, GameManager.GetGame(GameType.Normal));
        }

        private static string Contents(BundleFile bundle, string fileName = "CAB-test")
        {
            var file = Assert.Single(bundle.fileList);
            Assert.Equal(fileName, file.fileName);
            return Encoding.ASCII.GetString(((MemoryStream)file.stream).ToArray());
        }

        // Theirs 585b69f: the blocks info ends where the bundle ends, which is not always the end of the stream
        [Theory]
        [InlineData(6u)]
        [InlineData(7u)]
        public void Bundle_BlocksInfoAtTheEnd_IsReadFromTheEndOfTheBundle(uint format)
        {
            var bundle = new FsBundle { Format = format, InfoAtEnd = true, LzmaInfo = true, Blocks = { BundleBlock.Raw("ABCDE") } }.Build();
            var padded = bundle.Concat(Enumerable.Repeat((byte)0xEE, 48)).ToArray();

            Assert.Equal("ABCDE", Contents(ReadBundle(padded)));
        }

        [Fact]
        public void Bundle_BlocksInfoAtTheEnd_OfEachBundleInABlockFile()
        {
            var first = new FsBundle { InfoAtEnd = true, LzmaInfo = true, FileName = "CAB-first", Blocks = { BundleBlock.Raw("first bundle") } }.Build();
            var second = new FsBundle { InfoAtEnd = true, LzmaInfo = true, FileName = "CAB-second", Blocks = { BundleBlock.Raw("second") } }.Build();
            using var stream = new OffsetStream(new MemoryStream(first.Concat(second).ToArray()), 0);

            var read = new List<string>();
            foreach (var offset in new[] { 0L, first.Length })
            {
                stream.Offset = offset;
                var bundle = ReadBundle(stream);
                read.Add(bundle.fileList.Single().fileName + ":" + Contents(bundle, bundle.fileList.Single().fileName));
            }

            Assert.Equal(new[] { "CAB-first:first bundle", "CAB-second:second" }, read);
        }

        // A bundle size that does not fit the stream: read the blocks info from the end of the stream, as before
        [Theory]
        [InlineData(0L)]
        [InlineData(1L << 40)]
        public void Bundle_BlocksInfoAtTheEnd_SizeThatDoesNotFit_ReadsFromTheEndOfTheStream(long size)
        {
            var bundle = new FsBundle { InfoAtEnd = true, LzmaInfo = true, SizeField = size, Blocks = { BundleBlock.Raw("ABCDE") } }.Build();

            Assert.Equal("ABCDE", Contents(ReadBundle(bundle)));
        }

        // Theirs 90ec395 + 4e991d8: some 2019.4 builds pad the header of a format 6 bundle to 16 bytes
        [Theory]
        [InlineData("2019.4.40f1", true, false)]
        [InlineData("2019.4.40f1", false, false)]
        [InlineData("2020.3.48f1", true, false)]
        [InlineData("2019.4.40f1", true, true)]
        [InlineData("2019.4.40f1", false, true)]
        public void Bundle_Format6From2019_4_SkipsZeroPaddingAfterTheHeader(string revision, bool padded, bool infoAtEnd)
        {
            var bundle = new FsBundle { Revision = revision, PadHeader = padded, InfoAtEnd = infoAtEnd, LzmaInfo = true, Blocks = { BundleBlock.Raw("ABCDE") } };

            Assert.Equal("ABCDE", Contents(ReadBundle(bundle.Build())));
        }

        // Before 2019.4 zeros after the header are data: here, the first block's (the header is 50 bytes, so
        // the 14 bytes up to 64 would be taken for padding)
        [Fact]
        public void Bundle_Format6Before2019_4_DoesNotLookForPadding()
        {
            var data = new string('\0', 16) + "ABCD";
            var bundle = new FsBundle { Revision = "2019.3.15f1", InfoAtEnd = true, Blocks = { BundleBlock.Raw(data) } };

            Assert.Equal(data, Contents(ReadBundle(bundle.Build())));
        }

        // Uncompressed blocks info right after the header (flags exactly 0x40) starts with a hash that can be all zeros
        [Fact]
        public void Bundle_Format6_UncompressedBlocksInfo_IsNotTakenForPadding()
        {
            var bundle = new FsBundle { Revision = "2019.4.40f1", Blocks = { BundleBlock.Raw("ABCDE") } };

            Assert.Equal("ABCDE", Contents(ReadBundle(bundle.Build())));
        }

        // Theirs c20c07b: a block or blocks info that decompresses to another size than the header says is an error
        [Fact]
        public void Bundle_LzmaBlock_ReadsWhenItsSizeMatches()
        {
            var data = Encoding.ASCII.GetBytes("lzma block lzma block lzma block");
            var bundle = new FsBundle { Blocks = { new BundleBlock(LzmaBytes(data), (uint)data.Length, Lzma) } };

            Assert.Equal("lzma block lzma block lzma block", Contents(ReadBundle(bundle.Build())));
        }

        [Fact]
        public void Bundle_LzmaBlock_ShorterThanItsSize_Throws()
        {
            var data = Encoding.ASCII.GetBytes("lzma block lzma block lzma block");
            var bundle = new FsBundle { Blocks = { new BundleBlock(LzmaBytes(data, endMarker: true), (uint)data.Length + 8, Lzma) } };

            var e = Assert.Throws<IOException>(() => ReadBundle(bundle.Build()));
            Assert.Contains("block 0", e.Message);
        }

        [Fact]
        public void Bundle_LzmaBlocksInfo_ShorterThanItsSize_Throws()
        {
            var bundle = new FsBundle { LzmaInfo = true, InfoSizeClaim = 200, Blocks = { BundleBlock.Raw("ABCDE") } };

            var e = Assert.Throws<IOException>(() => ReadBundle(bundle.Build()));
            Assert.Contains("blocks info", e.Message);
        }

        [Fact]
        public void Bundle_ZstdBlock_ReadsWhenItsSizeMatches()
        {
            var data = Encoding.ASCII.GetBytes("zstd block zstd block zstd block");
            var bundle = new FsBundle { Blocks = { new BundleBlock(ZstdBytes(data), (uint)data.Length, Zstd) } };

            Assert.Equal("zstd block zstd block zstd block", Contents(ReadBundle(bundle.Build())));
        }

        // Ours printed the error to the console and went on with the block short
        [Fact]
        public void Bundle_ZstdBlock_ShorterThanItsSize_Throws()
        {
            var data = Encoding.ASCII.GetBytes("zstd block zstd block zstd block");
            var bundle = new FsBundle { Blocks = { new BundleBlock(ZstdBytes(data), (uint)data.Length + 8, Zstd) } };

            Assert.Throws<IOException>(() => ReadBundle(bundle.Build()));
        }

        [Fact]
        public void Bundle_ZstdBlock_LongerThanItsSize_Throws()
        {
            var data = Encoding.ASCII.GetBytes("zstd block zstd block zstd block");
            var bundle = new FsBundle { Blocks = { new BundleBlock(ZstdBytes(data), (uint)data.Length - 8, Zstd) } };

            Assert.ThrowsAny<Exception>(() => ReadBundle(bundle.Build()));
        }

        // --- Theirs efca2a7: a Unity version that does not parse is read as a stripped one

        [Theory]
        [InlineData("2019.4.40")]
        [InlineData("")]
        [InlineData("obfuscated")]
        [InlineData("x.y.z")]
        [InlineData("2019.4.99999999999f1")]
        public void Version_ThatDoesNotParse_ReadsAsStripped(string version)
        {
            var builder = OneTextAsset(22, TextAsset());
            builder.UnityVersion = version;

            var file = SerializedFileBytes.Load(builder.Build(), SerializedFileBytes.Manager());

            Assert.True(file.IsVersionStripped);
            Assert.True(file.WasOriginallyStripped);
            AssertRestOfFile(file);
        }

        [Theory]
        [InlineData("6000.0.58f2", new[] { 6000, 0, 58, 2 })]
        [InlineData("2018.4.36f1c1", new[] { 2018, 4, 36, 1, 1 })]
        [InlineData("5.6.7p3", new[] { 5, 6, 7, 3 })]
        public void Version_ThatParses_IsKept(string version, int[] expected)
        {
            var builder = OneTextAsset(22, TextAsset());
            builder.UnityVersion = version;

            var file = SerializedFileBytes.Load(builder.Build(), SerializedFileBytes.Manager());

            Assert.False(file.IsVersionStripped);
            Assert.Equal(version, file.unityVersion);
            Assert.Equal(expected, file.version);
        }

        // The version given with --unity_version (or in the GUI) is used for it
        [Fact]
        public void Version_ThatDoesNotParse_TakesTheSpecifiedVersion()
        {
            var builder = OneTextAsset(22, TextAsset());
            builder.UnityVersion = "obfuscated";
            File.WriteAllBytes(Path.Combine(root, "level0"), builder.Build());
            var manager = SerializedFileBytes.Manager();
            manager.SpecifyUnityVersion = "2022.3.62f1";

            manager.LoadFiles(root);

            var file = Assert.Single(manager.assetsFileList);
            Assert.Equal("2022.3.62f1", file.unityVersion);
            Assert.Equal(new[] { 2022, 3, 62, 1 }, file.version);
            Assert.Equal("hello", Assert.IsType<TextAsset>(Assert.Single(file.Objects)).m_Name);
            manager.Clear();
        }

        [Theory]
        [InlineData("archive:/CAB-1/CAB-1.resS", ClassIDType.Texture2D, new[] { "CAB-1.resS" })]
        [InlineData("archive:/CAB-1/CAB-1.resource", ClassIDType.AudioClip, new[] { "CAB-1.resource" })]
        [InlineData("sharedassets0.assets.resS", ClassIDType.Mesh, new[] { "sharedassets0.assets.resS" })]
        [InlineData("cah:/0a1b2c", ClassIDType.Texture2D, new[] { "0a1b2c.resS", "0a1b2c.resource", "0a1b2c" })]
        [InlineData("cah:/0a1b2c", ClassIDType.Mesh, new[] { "0a1b2c.resS", "0a1b2c.resource", "0a1b2c" })]
        [InlineData("cah:/0a1b2c", ClassIDType.AudioClip, new[] { "0a1b2c.resource", "0a1b2c.resS", "0a1b2c" })]
        [InlineData("cah:/0a1b2c", ClassIDType.VideoClip, new[] { "0a1b2c.resource", "0a1b2c.resS", "0a1b2c" })]
        [InlineData("cah:/0a1b2c.resS", ClassIDType.AudioClip, new[] { "0a1b2c.resS" })]
        public void ResourcePath_CandidateNames(string path, ClassIDType type, string[] expected)
        {
            Assert.Equal(expected, ResourceReader.CandidateNames(path, type));
        }

        [Fact]
        public void ResourcePath_Cah_ReadsFromTheFileItsClassUses()
        {
            var reader = SerializedFileBytes.ReaderFor("6000.6.0f1", new byte[4]);
            var resources = reader.assetsFile.assetsManager.resourceFileReaders;
            resources["0a1b2c.resS"] = new BinaryReader(new MemoryStream(Encoding.ASCII.GetBytes("texture data")));
            resources["0a1b2c.resource"] = new BinaryReader(new MemoryStream(Encoding.ASCII.GetBytes("audio data")));

            var texture = new ResourceReader("cah:/0a1b2c", reader.assetsFile, 0, 7, ClassIDType.Texture2D).GetData();
            var audio = new ResourceReader("cah:/0a1b2c", reader.assetsFile, 0, 5, ClassIDType.AudioClip).GetData();

            Assert.Equal("texture", Encoding.ASCII.GetString(texture));
            Assert.Equal("audio", Encoding.ASCII.GetString(audio));
        }

        [Fact]
        public void ResourcePath_Cah_FallsBackToTheOtherExtension()
        {
            var reader = SerializedFileBytes.ReaderFor("6000.6.0f1", new byte[4]);
            reader.assetsFile.assetsManager.resourceFileReaders["0a1b2c.resS"] = new BinaryReader(new MemoryStream(Encoding.ASCII.GetBytes("audio in resS")));

            var audio = new ResourceReader("cah:/0a1b2c", reader.assetsFile, 0, 5, ClassIDType.AudioClip).GetData();

            Assert.Equal("audio", Encoding.ASCII.GetString(audio));
        }
    }
}
