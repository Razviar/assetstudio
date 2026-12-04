using System;
using System.IO;
using System.Linq;
using System.Text;
using AssetStudio;
using Xunit;
using static AssetStudio.Tests.SyntheticUnityFiles;

namespace AssetStudio.Tests
{
    // MovieTexture was removed in Unity 2019.3, which still writes its objects as placeholders that end after the
    // Texture fields. Reading m_Loop, m_AudioClip and m_MovieData on from there failed with "Unable to load object".
    public class MovieTextureTests : IDisposable
    {
        private const int MovieTextureClass = 152;
        private readonly string root = Path.Combine(Path.GetTempPath(), "assetstudio-tests-" + Guid.NewGuid().ToString("N"));

        public MovieTextureTests() => Directory.CreateDirectory(root);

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

        private static void AlignedString(BinaryWriter w, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            w.Write(b.Length);
            w.Write(b);
            while (w.BaseStream.Position % 4 != 0)
                w.Write((byte)0);
        }

        private MovieTexture LoadOne(string unityVersion, byte[] objectData)
        {
            var path = Path.Combine(root, "level0");
            File.WriteAllBytes(path, AssetsFile(unityVersion, null, new SerializedObject { PathID = 1, ClassID = MovieTextureClass, Data = objectData }));
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };
            manager.LoadFiles(path);
            var assetsFile = Assert.Single(manager.assetsFileList);
            var movie = assetsFile.Objects.OfType<MovieTexture>().SingleOrDefault();
            manager.Clear();
            return movie;
        }

        [Fact]
        public void APlaceholderFromUnity6_Loads_WithoutMovieData()
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            AlignedString(w, "intro");
            w.Write(false); // m_IsAlphaChannelOptional (2020.2 on), then align
            w.Write(new byte[3]);

            var movie = LoadOne("6000.0.58f2", ms.ToArray());

            Assert.NotNull(movie);
            Assert.Equal("intro", movie.m_Name);
            Assert.Null(movie.m_MovieData);
        }

        [Fact]
        public void AMovieFromUnity2019_2_StillReadsItsData()
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            AlignedString(w, "intro");
            w.Write(0);            // m_ForcedFallbackFormat (2017.3 to 2023.1)
            w.Write(false);        // m_DownscaleFallback, then align
            w.Write(new byte[3]);
            w.Write(true);         // m_Loop, then align
            w.Write(new byte[3]);
            w.Write(0);            // m_AudioClip: file ID
            w.Write(0L);           //   path ID
            w.Write(5);            // m_MovieData
            w.Write(new byte[] { 1, 2, 3, 4, 5 });
            w.Write(new byte[3]);

            var movie = LoadOne("2019.2.21f1", ms.ToArray());

            Assert.NotNull(movie);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, movie.m_MovieData);
        }
    }
}
