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

        [Fact]
        public void Overwrite_TakesWhatAnEarlierRunLeft_ButNeverAPathOfThisRun()
        {
            File.WriteAllText(Path.Combine(dir, "Card.png"), "");
            File.WriteAllText(Path.Combine(dir, "Card (1).png"), "");
            Directory.CreateDirectory(Path.Combine(dir, "Hero"));

            Assert.True(ExportPaths.TryReserve(dir, "Card", ".png", false, true, out var card));
            Assert.Equal(Path.Combine(dir, "Card.png"), card);
            Assert.False(ExportPaths.TryReserve(dir, "Card", ".png", false, true, out _));
            // With duplicates the second Card replaces the "Card (1)" an earlier run wrote
            Assert.True(ExportPaths.TryReserve(dir, "Card", ".png", true, true, out var second));
            Assert.Equal(Path.Combine(dir, "Card (1).png"), second);
            Assert.True(ExportPaths.TryReserve(dir, "Hero", "", false, true, out var hero));
            Assert.Equal(Path.Combine(dir, "Hero"), hero);
        }

        [Fact]
        public void Overwrite_NeverPutsAFileWhereAFolderIs_NorAFolderWhereAFileIs()
        {
            Directory.CreateDirectory(Path.Combine(dir, "Map.png"));
            File.WriteAllText(Path.Combine(dir, "Rig"), "");

            Assert.False(ExportPaths.TryReserve(dir, "Map", ".png", false, true, out _));
            Assert.False(ExportPaths.TryReserve(dir, "Rig", "", false, true, out _));
            Assert.Equal((0, 2), ExportPaths.SkipCounts);
        }

        [Fact]
        public void AFileWithoutExtension_IsReservedAsAFile()
        {
            File.WriteAllText(Path.Combine(dir, "README"), "");
            Directory.CreateDirectory(Path.Combine(dir, "Shared"));

            // Before, an empty extension always meant a folder: --overwrite could not replace README
            Assert.True(ExportPaths.TryReserve(dir, "README", "", false, true, false, out var readme));
            Assert.Equal(Path.Combine(dir, "README"), readme);
            Assert.False(ExportPaths.TryReserve(dir, "Shared", "", false, true, false, out _));
            Assert.Equal((0, 1), ExportPaths.SkipCounts);
        }

        [Theory]
        [InlineData("..")]
        [InlineData(".")]
        [InlineData("...")]
        [InlineData("../elsewhere")]
        [InlineData("sub/name")]
        public void ANameThatIsNotAFileOfTheFolder_IsRefused(string name)
        {
            Assert.False(ExportPaths.TryReserve(dir, name, "", true, true, true, out _));
            Assert.False(ExportPaths.TryReserve(dir, name, "", true, true, false, out _));
            Assert.Equal((0, 0), ExportPaths.SkipCounts);
        }

        [Fact]
        public void NumberedDuplicates_StayWithinTheLengthWindowsTakes()
        {
            var name = ExportPaths.FixFileName(new string('a', 400), ".png");
            Assert.True(ExportPaths.TryReserve(dir, name, ".png", true, false, false, out var first));
            Assert.True(ExportPaths.TryReserve(dir, name, ".png", true, false, false, out var second));
            Assert.NotEqual(first, second);
            Assert.True(Path.GetFileName(first).Length <= ExportPaths.MaxNameLength);
            Assert.True(Path.GetFileName(second).Length <= ExportPaths.MaxNameLength);
            Assert.EndsWith(" (1).png", second);
            File.WriteAllText(second, "written");
            Assert.Equal("written", File.ReadAllText(second));
        }

        [Fact]
        public void CharactersWindowsRejects_InAnExtension_BecomeUnderscores()
        {
            Assert.True(ExportPaths.TryReserve(dir, "Clip", ".b:c", false, out var path));
            Assert.Equal(Path.Combine(dir, "Clip.b_c"), path);
        }

        [Fact]
        public void SkipCounts_TellASameNameFromAnExistingFile()
        {
            File.WriteAllText(Path.Combine(dir, "Old.png"), "");

            Assert.True(ExportPaths.TryReserve(dir, "Card", ".png", false, out _));
            Assert.False(ExportPaths.TryReserve(dir, "Card", ".png", false, out _));
            Assert.False(ExportPaths.TryReserve(dir, "card", ".png", false, out _));
            Assert.False(ExportPaths.TryReserve(dir, "Old", ".png", false, out _));
            Assert.Equal((2, 1), ExportPaths.SkipCounts);

            ExportPaths.Reset();
            Assert.Equal((0, 0), ExportPaths.SkipCounts);
        }

        [Fact]
        public void Summary_GivesEachReasonWithItsHint()
        {
            Assert.Equal("Finished exporting 5 assets.", ExportPaths.Summary(5, 5, 0, 0, "dup", "over"));
            Assert.Equal("Nothing exported. 2 assets skipped: 2 had nothing to export or failed (errors are in the log).",
                ExportPaths.Summary(2, 0, 0, 0, "dup", "over"));
            Assert.Equal("Finished exporting 37 assets. 35 assets skipped: 32 had the same name as another exported asset (dup); "
                + "2 would have replaced a file already in the output folder (over); 1 had nothing to export or failed (errors are in the log).",
                ExportPaths.Summary(72, 37, 32, 2, "dup", "over"));
            // Counts never add up to more than were skipped
            Assert.Equal("Finished exporting 1 asset. 1 asset skipped: 1 had the same name as another exported asset (dup).",
                ExportPaths.Summary(2, 1, 3, 4, "dup", "over"));
        }
    }
}
