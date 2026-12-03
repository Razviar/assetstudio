using System;
using System.IO;
using System.Linq;
using System.Text;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    public class LoadingTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "assetstudio-tests-" + Guid.NewGuid().ToString("N"));

        public LoadingTests()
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

        private string Touch(string relative, byte[] content = null)
        {
            var path = Path.GetFullPath(Path.Combine(root, relative));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, content ?? Encoding.ASCII.GetBytes("not a unity file"));
            return path;
        }

        // The start of a UnityFS bundle: signature, format version, "5.x.x", engine revision
        private static byte[] BundleHeader(string revision)
        {
            using var ms = new MemoryStream();
            void Str(string s)
            {
                var b = Encoding.ASCII.GetBytes(s);
                ms.Write(b, 0, b.Length);
                ms.WriteByte(0);
            }
            Str("UnityFS");
            ms.Write(new byte[] { 0, 0, 0, 8 }, 0, 4);
            Str("5.x.x");
            Str(revision);
            ms.Write(new byte[64], 0, 64);
            return ms.ToArray();
        }

        [Theory]
        [InlineData("6000.0.58f2", true)]
        [InlineData("2021.3.19f1", true)]
        [InlineData("5.6.7f1", true)]
        [InlineData("0.0.0", false)]   // what AssetBundleStripUnityVersion writes
        [InlineData("5.x.x", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("garbage", false)]
        public void IsUsableUnityVersion(string version, bool expected)
        {
            Assert.Equal(expected, AssetsManager.IsUsableUnityVersion(version));
        }

        [Fact]
        public void ListFilesToLoad_SkipsUnpackedBundleFoldersOnly()
        {
            var bundle = Touch("aa/x.bundle");
            Touch("aa/x.bundle_unpacked/CAB-1234");          // loose copy of x.bundle's contents
            Touch("aa/stale.bundle_unpacked/CAB-5678");      // left behind after its bundle went away
            var apkFile = Touch("game.apk_unpacked/assets/bin/Data/data.unity3d"); // an unpacked APK is the game itself
            var nested = Touch("sub/level0");

            var files = AssetsManager.ListFilesToLoad(root);

            Assert.Equal(new[] { apkFile, bundle, nested }.OrderBy(f => f), files.OrderBy(f => f));
        }

        [Fact]
        public void ListFilesToLoad_OpenedDirectly_LoadsTheUnpackedFolder()
        {
            var cab = Touch("x.bundle_unpacked/CAB-1234");

            var files = AssetsManager.ListFilesToLoad(Path.Combine(root, "x.bundle_unpacked"));

            Assert.Equal(new[] { cab }, files);
        }

        [Fact]
        public void LoadFiles_WithTwoFolders_LoadsBothWithoutThrowing()
        {
            Touch("one/a.txt");
            Touch("two/b.txt");
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };

            manager.LoadFiles(Path.Combine(root, "one"), Path.Combine(root, "two"));

            Assert.Empty(manager.assetsFileList);
            manager.Clear();
        }

        [Fact]
        public void VersionSearch_FindsThePlayersDataFolderAboveStrippedBundles()
        {
            // Game_Data/data.unity3d keeps the real version; the bundles in StreamingAssets say 0.0.0
            Touch("Game/Game_Data/data.unity3d", BundleHeader("6000.0.58f2"));
            Touch("Game/Game_Data/StreamingAssets/aa/StandaloneWindows64/a.bundle", BundleHeader("0.0.0"));
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal) };

            var version = manager.ScanForUnityVersion(Path.Combine(root, "Game", "Game_Data", "StreamingAssets", "aa", "StandaloneWindows64"));

            Assert.Equal("6000.0.58f2", version);
        }

        [Fact]
        public void VersionSearch_FromTheGameFolder_FindsTheDataFolderBelow()
        {
            Touch("Game/Game_Data/data.unity3d", BundleHeader("2022.3.62f1"));
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal) };

            Assert.Equal("2022.3.62f1", manager.ScanForUnityVersion(Path.Combine(root, "Game")));
        }

        [Fact]
        public void VersionSearch_IgnoresStrippedHeaders()
        {
            Touch("cdn/a.bundle", BundleHeader("0.0.0"));
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal) };

            Assert.Equal("", manager.ScanForUnityVersion(Path.Combine(root, "cdn")));
        }
    }
}
