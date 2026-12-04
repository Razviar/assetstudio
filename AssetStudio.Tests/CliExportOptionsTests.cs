using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AssetStudio.CLI;
using Xunit;

namespace AssetStudio.Tests
{
    // The CLI's filters (--exclude_names, --exclude_containers, --path_ids) and export options
    // (--filename_format, --strip_prefix, --max_export_tasks, --extract). Program.Run sets static
    // state: these share the collection of CommandLineTests, which runs on its own.
    [Collection(nameof(CommandLineTests))]
    public class CliExportOptionsTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "assetstudio-cli-options-" + Guid.NewGuid().ToString("N"));

        public CliExportOptionsTests()
        {
            Directory.CreateDirectory(dir);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
        }

        private static (OptionsBinder binder, ParseResult result) Parse(params string[] options)
        {
            var binder = new OptionsBinder();
            var command = new RootCommand
            {
                binder.NameFilter, binder.ContainerFilter, binder.ExcludeNameFilter, binder.ExcludeContainerFilter,
                binder.PathIDFilter, binder.GroupAssetsType, binder.StripPrefix, binder.FileNameFormat,
                binder.MaxExportTasks, binder.Extract, binder.GameName, binder.Input, binder.Output,
                binder.DropAlpha, binder.NoAlphaMask, binder.KeepSpriteSize, binder.UnpackNormalMaps
            };
            return (binder, command.Parse(new[] { "in", "out", "--game", "Normal" }.Concat(options).ToArray()));
        }

        private static Regex[] Regexes(params string[] patterns) => patterns.Select(x => new Regex(x, RegexOptions.IgnoreCase)).ToArray();

        [Fact]
        public void ExcludeFilters_TakeRegexesAndFilesAsNamesDoes()
        {
            var list = Path.Combine(dir, "exclude list.txt");
            File.WriteAllText(list, "_mask$\r\n\r\n^Temp ");

            var (binder, result) = Parse("--exclude_names", "Shadow", list, "--exclude_containers", "assets/debug/", "tests");
            Assert.Empty(result.Errors);
            Assert.Equal(new[] { "Shadow", "_mask$", "^Temp " }, result.GetValueForOption(binder.ExcludeNameFilter).Select(r => r.ToString()));
            Assert.Equal(new[] { "assets/debug/", "tests" }, result.GetValueForOption(binder.ExcludeContainerFilter).Select(r => r.ToString()));
        }

        [Fact]
        public void ExcludeFilters_ABadRegex_IsAParseErrorNamingTheOption()
        {
            var (_, result) = Parse("--exclude_containers", "(");
            Assert.Contains(result.Errors, e => e.Message.Contains("--exclude_containers") && e.Message.Contains("neither a file nor a valid regex"));
        }

        [Fact]
        public void PathIDs_TakeNegativeValues_SeparateOrJoined()
        {
            var (binder, result) = Parse("--path_ids", "-123", "456", "--path_ids=-7,8");
            Assert.Empty(result.Errors);
            Assert.Equal(new long[] { -123, 456, -7, 8 }, result.GetValueForOption(binder.PathIDFilter));
        }

        [Fact]
        public void PathIDs_FromAFile_OnePerLine()
        {
            var list = Path.Combine(dir, "ids.txt");
            File.WriteAllText(list, "-1234567890123456789\r\n\r\n 42 \n");

            var (binder, result) = Parse("--path_ids", list);
            Assert.Empty(result.Errors);
            Assert.Equal(new long[] { -1234567890123456789, 42 }, result.GetValueForOption(binder.PathIDFilter));
        }

        [Theory]
        [InlineData("12a")]
        [InlineData("1,,2")]
        [InlineData("99999999999999999999")]
        public void PathIDs_NotANumber_IsAParseError(string value)
        {
            var (_, result) = Parse("--path_ids", value);
            Assert.Contains(result.Errors, e => e.Message.Contains("--path_ids"));
        }

        [Fact]
        public void PathIDs_ABadLineInAFile_IsAParseErrorNamingTheLine()
        {
            var list = Path.Combine(dir, "ids.txt");
            File.WriteAllText(list, "1\nabc\n");
            var (_, result) = Parse("--path_ids", list);
            Assert.Contains(result.Errors, e => e.Message.Contains("line 2"));
        }

        [Theory]
        [InlineData("Name", FileNameFormat.Name)]
        [InlineData("Name_PathID", FileNameFormat.Name_PathID)]
        [InlineData("pathid", FileNameFormat.PathID)]
        public void FileNameFormat_TakesEachFormat(string value, FileNameFormat expected)
        {
            var (binder, result) = Parse("--filename_format", value);
            Assert.Empty(result.Errors);
            Assert.Equal(expected, result.GetValueForOption(binder.FileNameFormat));
        }

        [Fact]
        public void NewOptions_WhenNotGiven_ChangeNothing()
        {
            var (binder, result) = Parse();
            Assert.Empty(result.Errors);
            Assert.Equal(FileNameFormat.Name, result.GetValueForOption(binder.FileNameFormat));
            Assert.Equal(0, result.GetValueForOption(binder.MaxExportTasks));
            Assert.False(result.GetValueForOption(binder.Extract));
            Assert.Null(result.GetValueForOption(binder.StripPrefix));
            Assert.True(result.GetValueForOption(binder.PathIDFilter).IsNullOrEmpty());
            Assert.True(result.GetValueForOption(binder.ExcludeNameFilter).IsNullOrEmpty());
            Assert.True(result.GetValueForOption(binder.ExcludeContainerFilter).IsNullOrEmpty());
        }

        [Fact]
        public void ImageOptions_WhenNotGiven_KeepTheDefaults()
        {
            var (binder, result) = Parse();
            Assert.Empty(result.Errors);
            Assert.False(result.GetValueForOption(binder.DropAlpha));
            // Sprite alpha masks are applied unless --no_alpha_mask is given
            Assert.False(result.GetValueForOption(binder.NoAlphaMask));
            Assert.False(result.GetValueForOption(binder.KeepSpriteSize));
            Assert.False(result.GetValueForOption(binder.UnpackNormalMaps));
        }

        [Fact]
        public void NoAlphaMask_IsAFlag()
        {
            var (binder, result) = Parse("--no_alpha_mask");
            Assert.Empty(result.Errors);
            Assert.True(result.GetValueForOption(binder.NoAlphaMask));
        }

        [Fact]
        public void KeepSpriteSize_IsAFlag()
        {
            var (binder, result) = Parse("--keep_sprite_size");
            Assert.Empty(result.Errors);
            Assert.True(result.GetValueForOption(binder.KeepSpriteSize));
        }

        [Fact]
        public void UnpackNormalMaps_IsAFlag()
        {
            var (binder, result) = Parse("--unpack_normal_maps");
            Assert.Empty(result.Errors);
            Assert.True(result.GetValueForOption(binder.UnpackNormalMaps));
        }

        [Fact]
        public void MaxExportTasks_Negative_IsAParseError()
        {
            var (binder, result) = Parse("--max_export_tasks", "4");
            Assert.Empty(result.Errors);
            Assert.Equal(4, result.GetValueForOption(binder.MaxExportTasks));

            var (_, negative) = Parse("--max_export_tasks", "-1");
            Assert.NotEmpty(negative.Errors);
        }

        [Fact]
        public void StripPrefix_KeepsBackslashes()
        {
            var (binder, result) = Parse("--group_assets", "ByContainer", "--strip_prefix", "assets\\art\\");
            Assert.Empty(result.Errors);
            Assert.Equal("assets\\art\\", result.GetValueForOption(binder.StripPrefix));
        }

        [Fact]
        public void Filter_WithNothingGiven_LetsEveryAssetThrough()
        {
            var filter = new AssetFilter();
            Assert.True(filter.Matches("Card", "assets/cards/card.png", ClassIDType.Texture2D, -5));
            Assert.True(filter.Matches("", "", ClassIDType.Font, 0));
            Assert.True(filter.Matches(null, null, ClassIDType.Font, 0));
        }

        [Fact]
        public void Filter_PathIDs_MatchExactly()
        {
            var filter = new AssetFilter { PathIDs = new HashSet<long> { 123, -45 } };
            Assert.True(filter.Matches("a", "", ClassIDType.Sprite, 123));
            Assert.True(filter.Matches("a", "", ClassIDType.Sprite, -45));
            // AssetStudioMod matched a substring of the PathID: 12, 1234 and 45 were exported too
            Assert.False(filter.Matches("a", "", ClassIDType.Sprite, 12));
            Assert.False(filter.Matches("a", "", ClassIDType.Sprite, 1234));
            Assert.False(filter.Matches("a", "", ClassIDType.Sprite, 45));
        }

        [Fact]
        public void Filter_AnAssetMatchingAnyExcludePattern_IsLeftOut()
        {
            var filter = new AssetFilter
            {
                Names = Regexes("card"),
                ExcludeNames = Regexes("_mask$", "^temp"),
                ExcludeContainers = Regexes("/debug/"),
            };
            Assert.True(filter.Matches("Card_Aero", "assets/cards/aero.png", ClassIDType.Texture2D, 1));
            Assert.False(filter.Matches("Card_Aero_mask", "assets/cards/aero.png", ClassIDType.Texture2D, 1));
            Assert.False(filter.Matches("Temp card", "assets/cards/x.png", ClassIDType.Texture2D, 1));
            Assert.False(filter.Matches("Card_Aero", "Assets/Debug/aero.png", ClassIDType.Texture2D, 1));
            // Exclude patterns alone: everything else is exported
            var excludeOnly = new AssetFilter { ExcludeContainers = Regexes("/debug/") };
            Assert.True(excludeOnly.Matches("Anything", "assets/ui/x.png", ClassIDType.Sprite, 1));
            Assert.True(excludeOnly.Matches("No container", "", ClassIDType.Sprite, 1));
        }

        [Fact]
        public void Filter_EveryFilterGiven_MustPass()
        {
            var filter = new AssetFilter
            {
                Types = new[] { ClassIDType.Sprite },
                Names = Regexes("^Aero"),
                Containers = Regexes("cards"),
                PathIDs = new HashSet<long> { 7 },
            };
            Assert.True(filter.Matches("Aero", "assets/cards/aero.png", ClassIDType.Sprite, 7));
            Assert.False(filter.Matches("Aero", "assets/cards/aero.png", ClassIDType.Texture2D, 7));
            Assert.False(filter.Matches("Aero", "assets/ui/aero.png", ClassIDType.Sprite, 7));
            Assert.False(filter.Matches("Aero", "assets/cards/aero.png", ClassIDType.Sprite, 8));
            Assert.False(filter.Matches("Zero", "assets/cards/aero.png", ClassIDType.Sprite, 7));
        }

        [Fact]
        public void Extract_OfAFileThatIsNotABundle_ExtractsNothingAndExitsZero()
        {
            var input = Path.Combine(dir, "in.bin");
            File.WriteAllBytes(input, new byte[16]);
            var output = Path.Combine(dir, "out");

            Assert.Equal(0, CommandLine.Init(new[] { input, output, "--game", "Normal", "--extract", "--logger_flags", "Error" }));
            Assert.True(Directory.Exists(output));
            Assert.Empty(Directory.GetFileSystemEntries(output));
        }

        [Fact]
        public void Extract_OfAnEmptyFolder_ExitsOne()
        {
            var empty = Directory.CreateDirectory(Path.Combine(dir, "empty")).FullName;
            Assert.Equal(1, CommandLine.Init(new[] { empty, Path.Combine(dir, "out"), "--game", "Normal", "--extract", "--logger_flags", "Error" }));
        }

        [Fact]
        public void Extract_OfAFolderGivenWithATrailingSeparator_WritesNothingIntoTheInput()
        {
            var input = Directory.CreateDirectory(Path.Combine(dir, "in")).FullName;
            Directory.CreateDirectory(Path.Combine(input, "sub"));
            File.WriteAllBytes(Path.Combine(input, "a.bin"), new byte[16]);
            File.WriteAllBytes(Path.Combine(input, "sub", "b.bin"), new byte[16]);

            Assert.Equal(0, CommandLine.Init(new[] { input + Path.DirectorySeparatorChar, Path.Combine(dir, "out"), "--game", "Normal", "--extract", "--logger_flags", "Error" }));
            Assert.Equal(2, Directory.GetFiles(input, "*", SearchOption.AllDirectories).Length);
            Assert.Single(Directory.GetDirectories(input));
        }
    }
}
