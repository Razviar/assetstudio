using System;
using System.IO;
using System.Linq;
using AssetStudio;
using Xunit;
using static AssetStudio.Tests.SyntheticUnityFiles;

namespace AssetStudio.Tests
{
    // Zip archives (and APKs, which are zips): resource files inside them were closed before they were cached, an
    // assets file's externals were searched for in a folder that does not exist (which closed the file), and the
    // parts of a split file in a folder of the zip were never found.
    public class ZipLoadingTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "assetstudio-tests-" + Guid.NewGuid().ToString("N"));

        public ZipLoadingTests() => Directory.CreateDirectory(root);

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

        private AssetsManager Load(string name, byte[] zip)
        {
            var path = Path.Combine(root, name);
            File.WriteAllBytes(path, zip);
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };
            manager.LoadFiles(path);
            return manager;
        }

        [Fact]
        public void ResourceFileInAZip_StaysOpenForTheAssetsThatReadFromIt()
        {
            var resource = Bytes(5000, 1);
            var manager = Load("game.zip", Zip(
                ("assets/bin/Data/CAB-test", AssetsFile("6000.0.58f2", new[] { "archive:/CAB-other/CAB-other" })),
                ("assets/bin/Data/CAB-test.resS", resource)));

            var assetsFile = Assert.Single(manager.assetsFileList);
            Assert.Equal("CAB-test", assetsFile.fileName);
            // Its externals are not searched for on disk, which threw and closed this file's reader
            Assert.True(assetsFile.reader.BaseStream.CanRead);

            Assert.True(manager.resourceFileReaders.ContainsKey("CAB-test.resS"));
            // How a texture reads its image: by the resource's name, at an offset
            var data = new ResourceReader("archive:/CAB-test/CAB-test.resS", assetsFile, 1000, 64).GetData();
            Assert.Equal(resource.AsSpan(1000, 64).ToArray(), data);
            manager.Clear();
        }

        [Fact]
        public void SplitFiles_InAFolderOfTheZipAndAtItsRoot_LoadJoined()
        {
            var nested = AssetsFile("6000.0.58f2");
            var top = AssetsFile("2022.3.62f1");
            var manager = Load("split.zip", Zip(
                ("assets/", null),
                ("assets/bin/", null),
                ("assets/bin/sharedassets0.assets.split0", nested[..50]),
                ("assets/bin/sharedassets0.assets.split1", nested[50..]),
                ("top.assets.split1", top[60..]),
                ("top.assets.split0", top[..60])));

            var files = manager.assetsFileList.OrderBy(f => f.fileName).ToList();
            Assert.Equal(new[] { "sharedassets0.assets", "top.assets" }, files.Select(f => f.fileName));
            Assert.Equal("6000.0.58f2", files[0].unityVersion);
            Assert.Equal("2022.3.62f1", files[1].unityVersion);
            // Named as entries of the zip, not relative to the working folder
            Assert.Equal(Path.Combine(root, "split.zip", "assets", "bin", "sharedassets0.assets"), files[0].fullName);
            // The parts were not loaded again on their own (as a broken file and a resource)
            Assert.Empty(manager.resourceFileReaders);
            manager.Clear();
        }

        [Theory]
        [InlineData("a/b/data.split0", true, "a/b/data")]
        [InlineData("data.assets.split12", true, "data.assets")]
        [InlineData("data.splitter", false, null)]
        [InlineData("data.split", false, null)]
        [InlineData("data.split0.bak", false, null)]
        public void SplitPartNames(string entry, bool isPart, string basePath)
        {
            Assert.Equal(isPart, AssetsManager.TryGetSplitBase(entry, out var actual));
            Assert.Equal(basePath, actual);
        }
    }
}
