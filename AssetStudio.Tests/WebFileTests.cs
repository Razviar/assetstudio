using System;
using System.IO;
using System.Linq;
using AssetStudio;
using Xunit;
using static AssetStudio.Tests.SyntheticUnityFiles;

namespace AssetStudio.Tests
{
    // WebGL builds keep their files in one UnityWebData1.0 file (build.data), often gzip or brotli compressed.
    // WebFile wrote each entry into an empty list by index, so every such file failed to load.
    public class WebFileTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "assetstudio-tests-" + Guid.NewGuid().ToString("N"));

        public WebFileTests() => Directory.CreateDirectory(root);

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

        private static readonly byte[] Assets = AssetsFile("6000.0.58f2");
        private static readonly byte[] Resource = Bytes(300, 7);

        private static byte[] BuildData() => WebData(
            ("data.unity3d_folder/level0", Assets),
            ("level0.resS", Resource));

        [Fact]
        public void ListsEveryFileWithItsPathAndBytes()
        {
            using var reader = new EndianBinaryReader(new MemoryStream(BuildData()));

            var webFile = new WebFile(reader);

            Assert.Equal(2, webFile.fileList.Count);
            Assert.Equal("data.unity3d_folder/level0", webFile.fileList[0].path);
            Assert.Equal("level0", webFile.fileList[0].fileName);
            Assert.Equal(Assets, ((MemoryStream)webFile.fileList[0].stream).ToArray());
            Assert.Equal("level0.resS", webFile.fileList[1].fileName);
            Assert.Equal(Resource, ((MemoryStream)webFile.fileList[1].stream).ToArray());
        }

        [Theory]
        [InlineData("build.data", "none")]
        [InlineData("build.data.gz", "gzip")]
        [InlineData("build.data.br", "brotli")]
        public void LoadsTheAssetsAndKeepsTheResources(string name, string compression)
        {
            var bytes = BuildData();
            bytes = compression switch
            {
                "gzip" => GZip(bytes),
                "brotli" => UnityBrotli(bytes),
                _ => bytes,
            };
            var path = Path.Combine(root, name);
            File.WriteAllBytes(path, bytes);
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };

            manager.LoadFiles(path);

            var assetsFile = Assert.Single(manager.assetsFileList);
            Assert.Equal("level0", assetsFile.fileName);
            Assert.Equal("6000.0.58f2", assetsFile.unityVersion);
            Assert.True(manager.resourceFileReaders.TryGetValue("level0.resS", out var resource));
            resource.BaseStream.Position = 0;
            Assert.Equal(Resource, resource.ReadBytes(Resource.Length));
            manager.Clear();
        }

        [Fact]
        public void UnityBrotliHelper_IsDetectedAsBrotli()
        {
            using var reader = new FileReader(Path.Combine(root, "x.br"), new MemoryStream(UnityBrotli(BuildData())));

            Assert.Equal(FileType.BrotliFile, reader.FileType);
            using var decompressed = ImportHelper.DecompressBrotli(reader);
            Assert.Equal(FileType.WebFile, decompressed.FileType);
            Assert.Equal(BuildData(), decompressed.ReadBytes((int)decompressed.Length));
        }
    }
}
