using System;
using System.IO;
using System.Linq;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // File names, --filename_format, container folders and --strip_prefix: the pure functions of ExportPaths
    public class ExportNamingTests
    {
        private static readonly string Root = Path.Combine(Path.GetTempPath(), "assetstudio-naming-root");

        private static string Folder(params string[] parts) => string.Join(Path.DirectorySeparatorChar, parts);

        [Theory]
        [InlineData("Card", ".png")]
        [InlineData("Card ", ".png")]
        [InlineData(" lead", ".png")]
        [InlineData("dots...", ".png")]
        [InlineData("..", ".png")]
        [InlineData("CON", ".png")]
        [InlineData("Activation Track(Clone)", ".json")]
        [InlineData("Hero", "")]
        [InlineData("Hero.", "")]
        [InlineData("Hero ", "")]
        public void FixFileName_KeepsNamesThatExportedBefore(string name, string extension)
        {
            Assert.Equal(name, ExportPaths.FixFileName(name, extension));
        }

        [Fact]
        public void FixFileName_ReplacesCharactersWindowsRejects()
        {
            Assert.Equal("a_b_c_d_e_f", ExportPaths.FixFileName("a:b*c?d/e\\f", ".png"));
            Assert.Equal("tab_x", ExportPaths.FixFileName("tab\tx"));
        }

        [Theory]
        [InlineData("", "_")]
        [InlineData(" ", "_")]
        [InlineData(".", "_")]
        [InlineData("..", "__")]
        [InlineData("...", "___")]
        [InlineData(". .", "___")]
        public void FixFileName_AFolderNameOfOnlyDotsAndSpaces_BecomesUnderscores(string name, string expected)
        {
            // As a folder it would be the folder itself or its parent
            Assert.Equal(expected, ExportPaths.FixFileName(name));
            Assert.True(ExportPaths.IsInside(Root, Path.Combine(Root, ExportPaths.FixFileName(name))));
            Assert.NotEqual(Path.GetFullPath(Root), Path.GetFullPath(Path.Combine(Root, ExportPaths.FixFileName(name))));
        }

        [Fact]
        public void FixFileName_CountsTheExtensionIn255()
        {
            var fits = new string('a', 251);
            Assert.Equal(fits, ExportPaths.FixFileName(fits, ".png"));

            var tooLong = new string('a', 252);
            var cut = ExportPaths.FixFileName(tooLong, ".png");
            Assert.Equal(ExportPaths.MaxNameLength, cut.Length + ".png".Length);
            Assert.Matches("^a+~[0-9a-f]{8}$", cut);

            Assert.Equal(new string('b', 255), ExportPaths.FixFileName(new string('b', 255)));
            Assert.Equal(255, ExportPaths.FixFileName(new string('b', 256)).Length);
        }

        [Fact]
        public void FixFileName_ALongName_IsTheSameOnEveryRun_AndLongNamesThatStartAlikeStayApart()
        {
            var start = new string('x', 300);
            var first = ExportPaths.FixFileName(start + "one", ".png");
            Assert.Equal(first, ExportPaths.FixFileName(start + "one", ".png"));
            Assert.NotEqual(first, ExportPaths.FixFileName(start + "two", ".png"));
        }

        [Fact]
        public void FixFileName_DoesNotCutASurrogatePairInTwo()
        {
            var name = new string('a', 241) + string.Concat(Enumerable.Repeat("\U0001F600", 20));
            var cut = ExportPaths.FixFileName(name, ".png");
            Assert.True(cut.Length + 4 <= ExportPaths.MaxNameLength);
            var beforeHash = cut.Substring(0, cut.LastIndexOf('~'));
            Assert.False(char.IsHighSurrogate(beforeHash[^1]));
        }

        [Fact]
        public void FileName_FollowsTheFormat()
        {
            Assert.Equal("Card", ExportPaths.FileName("Card", -123, FileNameFormat.Name));
            Assert.Equal("Card @-123", ExportPaths.FileName("Card", -123, FileNameFormat.Name_PathID));
            Assert.Equal("-123", ExportPaths.FileName("Card", -123, FileNameFormat.PathID));
            Assert.Equal("a_b @7", ExportPaths.FileName("a:b", 7, FileNameFormat.Name_PathID, ".png"));
        }

        [Fact]
        public void FileName_ByDefault_IsWhatFixFileNameGave()
        {
            foreach (var name in new[] { "Card", "a:b", "..", new string('q', 300) })
            {
                Assert.Equal(ExportPaths.FixFileName(name, ".png"), ExportPaths.FileName(name, 1, FileNameFormat.Name, ".png"));
            }
        }

        [Fact]
        public void FileName_WithPathID_KeepsThePathIDWhenTheNameIsCut()
        {
            var name = ExportPaths.FileName(new string('n', 400), 1234567890123, FileNameFormat.Name_PathID, ".png");
            Assert.EndsWith(" @1234567890123", name);
            Assert.Equal(ExportPaths.MaxNameLength, name.Length + ".png".Length);
        }

        [Theory]
        [InlineData("assets/art/cards/x.png", "assets|art|cards")]
        [InlineData("Assets/Art/Cards", "Assets|Art|Cards")]
        [InlineData("x.png", "")]
        [InlineData("a/b.c/d", "a|b.c|d")]
        [InlineData("a//./b/x.png", "a|b")]
        [InlineData("a/b/../c/x.png", "a|c")]
        [InlineData("a\\b\\x.png", "a|b")]
        public void ContainerFolder_GivesTheContainersFolders(string container, string expected)
        {
            Assert.Equal(Folder(expected.Split('|', StringSplitOptions.RemoveEmptyEntries)), ExportPaths.ContainerFolder(container));
        }

        [Theory]
        [InlineData("../../../escape/x.png", "escape")]
        [InlineData("a/../../escape/x.png", "escape")]
        [InlineData("..", "")]
        [InlineData("/abs/x.png", "abs")]
        [InlineData("\\abs\\x.png", "abs")]
        [InlineData("C:/Windows/x.png", "C_|Windows")]
        [InlineData("C:\\Windows\\x.png", "C_|Windows")]
        [InlineData("\\\\server\\share\\x.png", "server|share")]
        [InlineData("a:b/c?/x.png", "a_b|c_")]
        public void ContainerFolder_StaysInsideTheOutputFolder(string container, string expected)
        {
            var folder = ExportPaths.ContainerFolder(container);
            Assert.Equal(Folder(expected.Split('|', StringSplitOptions.RemoveEmptyEntries)), folder);
            Assert.False(Path.IsPathRooted(folder));
            Assert.True(ExportPaths.IsInside(Root, Path.Combine(Root, folder)));
        }

        [Theory]
        [InlineData("assets/art/animation/ui/clans/clans_intro.anim")]
        [InlineData("Assets/Baked/Cards/Aero/Aero.png")]
        [InlineData("assets/data/localization/locales/english(en).asset")]
        [InlineData("assets/art/fonts/content")]
        [InlineData("assets/odd folder /x.png")]
        [InlineData("assets/dotted./x.png")]
        [InlineData("assets/.../x.png")]
        [InlineData("a/b/../c/x.png")]
        [InlineData("1234567")]
        public void ContainerFolder_IsTheFolderOfBefore_ForContainersThatExported(string container)
        {
            var before = Path.HasExtension(container) ? Path.GetDirectoryName(container) : container;
            Assert.Equal(
                Path.GetFullPath(Path.Combine(Root, before) + Path.DirectorySeparatorChar + "name.png"),
                Path.GetFullPath(Path.Combine(Root, ExportPaths.ContainerFolder(container)) + Path.DirectorySeparatorChar + "name.png"));
        }

        [Fact]
        public void ContainerFolder_CutsAFolderNameTooLongForWindows()
        {
            var folder = ExportPaths.ContainerFolder("a/" + new string('f', 300) + "/x.png");
            var parts = folder.Split(Path.DirectorySeparatorChar);
            Assert.Equal(2, parts.Length);
            Assert.Equal(ExportPaths.MaxNameLength, parts[1].Length);
        }

        [Theory]
        [InlineData("assets/art/cards/x.png", "assets/art", "cards/x.png")]
        [InlineData("assets/art/cards/x.png", "assets/art/", "cards/x.png")]
        [InlineData("Assets/Art/cards/x.png", "assets\\art\\", "cards/x.png")]
        [InlineData("assets\\art\\cards\\x.png", "ASSETS/ART", "cards\\x.png")]
        [InlineData("assets/artwork/x.png", "assets/art", "assets/artwork/x.png")]
        [InlineData("other/x.png", "assets/art", "other/x.png")]
        [InlineData("assets/art", "assets/art/", "")]
        [InlineData("assets/x.png", "", "assets/x.png")]
        [InlineData("assets/x.png", null, "assets/x.png")]
        [InlineData("assets/x.png", "/", "assets/x.png")]
        public void StripPrefix_TakesOffWholeFoldersOnly(string container, string prefix, string expected)
        {
            Assert.Equal(expected, ExportPaths.StripPrefix(container, prefix));
        }

        [Fact]
        public void ContainerFolder_WithAPrefix_KeepsTheRest_AndOtherContainersWhole()
        {
            Assert.Equal(Folder("Cards", "Aero"), ExportPaths.ContainerFolder("Assets/Baked/Cards/Aero/Aero.png", "assets/baked/"));
            Assert.Equal(Folder("Assets", "Art", "Fonts"), ExportPaths.ContainerFolder("Assets/Art/Fonts/x.asset", "assets/baked/"));
            Assert.Equal("", ExportPaths.ContainerFolder("Assets/Baked/x.png", "assets\\baked"));
        }

        [Theory]
        [InlineData("BillingMode", "resources/billingmode", true, ".txt")]
        [InlineData("config.json", "resources/config", true, "")]
        [InlineData("v1.2 notes", "resources/notes", true, "")]
        [InlineData("data", "assets/x/data.bytes", true, ".bytes")]
        [InlineData("data.json", "assets/x/data.json", true, ".json")]
        [InlineData("data", "", true, ".txt")]
        [InlineData("data", null, true, ".txt")]
        [InlineData("data", "assets/x/data.bytes", false, ".txt")]
        public void TextAssetExtension_FallsBackToTheNameThenTxt(string name, string container, bool restore, string expected)
        {
            Assert.Equal(expected, ExportPaths.TextAssetExtension(name, container, restore));
        }

        [Fact]
        public void IsInside_TellsAPathInsideFromOneBesideIt()
        {
            Assert.True(ExportPaths.IsInside(Root, Root));
            Assert.True(ExportPaths.IsInside(Root + Path.DirectorySeparatorChar, Path.Combine(Root, "a", "b.png")));
            Assert.False(ExportPaths.IsInside(Root, Root + "-other"));
            Assert.False(ExportPaths.IsInside(Root, Path.Combine(Root, "..", "x")));
            Assert.True(ExportPaths.IsInside("C:\\", "C:\\x"));
        }
    }
}
