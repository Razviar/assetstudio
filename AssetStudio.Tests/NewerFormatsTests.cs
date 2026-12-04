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
