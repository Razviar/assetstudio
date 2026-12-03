using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // ExportPaths is static: keep these tests out of parallel runs with each other
    [Collection(nameof(ExportPathsTests))]
    public class ExportPathsTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "assetstudio-export-" + Guid.NewGuid().ToString("N"));

        public ExportPathsTests()
        {
            Directory.CreateDirectory(dir);
            ExportPaths.Reset();
        }

        public void Dispose()
        {
            ExportPaths.Reset();
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void ParallelReservations_OfOneName_NeverShareAPath()
        {
            var paths = new ConcurrentBag<string>();
            Parallel.For(0, 200, new ParallelOptions { MaxDegreeOfParallelism = 16 }, _ =>
            {
                Assert.True(ExportPaths.TryReserve(dir, "Background", ".png", true, out var path));
                paths.Add(path);
            });

            Assert.Equal(200, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Contains(Path.Combine(dir, "Background.png"), paths);
            Assert.Contains(Path.Combine(dir, "Background (199).png"), paths);
        }

        [Fact]
        public void WithoutDuplicates_OnlyTheFirstGetsTheName()
        {
            var granted = 0;
            Parallel.For(0, 100, i =>
            {
                if (ExportPaths.TryReserve(dir, "Icon", ".png", false, out _))
                {
                    System.Threading.Interlocked.Increment(ref granted);
                }
            });

            Assert.Equal(1, granted);
        }

        [Fact]
        public void ExistingFilesAndFolders_AreSkipped_AndNumberingStartsAtOne()
        {
            File.WriteAllText(Path.Combine(dir, "Card.png"), "");
            Directory.CreateDirectory(Path.Combine(dir, "Hero"));

            Assert.False(ExportPaths.TryReserve(dir, "Card", ".png", false, out _));
            Assert.True(ExportPaths.TryReserve(dir, "Card", ".png", true, out var card));
            Assert.Equal(Path.Combine(dir, "Card (1).png"), card);
            Assert.True(ExportPaths.TryReserve(dir, "Hero", "", true, out var hero));
            Assert.Equal(Path.Combine(dir, "Hero (1)"), hero);
        }

        [Fact]
        public void NamesDifferingOnlyInCase_AreTheSameFile()
        {
            Assert.True(ExportPaths.TryReserve(dir, "Logo", ".png", false, out _));
            Assert.False(ExportPaths.TryReserve(dir, "LOGO", ".png", false, out _));
        }

        [Fact]
        public void Reset_ForgetsReservations()
        {
            Assert.True(ExportPaths.TryReserve(dir, "A", ".png", false, out _));
            ExportPaths.Reset();
            Assert.True(ExportPaths.TryReserve(dir, "A", ".png", false, out _));
        }
    }
}
