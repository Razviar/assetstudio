using System;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.IO;
using System.Linq;
using AssetStudio;
using AssetStudio.CLI;
using Xunit;
using static AssetStudio.Tests.SyntheticUnityFiles;

namespace AssetStudio.Tests
{
    // --raw_resource_data (GUI: Raw: add resource data): a raw export also writes the bytes a Texture2D, AudioClip or
    // VideoClip keeps in a .resS or .resource file. Off, the raw export is what it was. The CLI runs set static
    // state, so these run on their own.
    [Collection(nameof(CommandLineTests))]
    public class RawExportTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "assetstudio-raw-" + Guid.NewGuid().ToString("N"));
        private readonly byte[] resS = Bytes(300, 7);
        private readonly byte[] resource = Bytes(500, 8);
        private readonly byte[] inlineAudio = Bytes(40, 9);

        public RawExportTests() => Directory.CreateDirectory(root);

        public void Dispose()
        {
            ExportPaths.Reset();
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
        }

        // level0 with a streamed texture, two clips and a video in its .resS and .resource files, and a clip that
        // keeps its audio in the object
        private string WriteGame()
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
            var path = Path.Combine(dir, "level0");
            File.WriteAllBytes(path + ".resS", resS);
            File.WriteAllBytes(path + ".resource", resource);
            File.WriteAllBytes(path, AssetsFile(SyntheticObjects.Version, null,
                new SerializedObject { PathID = 1, ClassID = SyntheticObjects.Texture2DClass, Data = SyntheticObjects.Texture2D("card", "level0.resS", 100, 64) },
                new SerializedObject { PathID = 2, ClassID = SyntheticObjects.AudioClipClass, Data = SyntheticObjects.AudioClip("theme", "archive:/CAB-0/level0.resource", 10, 120) },
                new SerializedObject { PathID = 3, ClassID = SyntheticObjects.VideoClipClass, Data = SyntheticObjects.VideoClip("intro", "level0.resource", 200, 250) },
                new SerializedObject { PathID = 4, ClassID = SyntheticObjects.AudioClipClass, Data = SyntheticObjects.AudioClip("click", "", 0, inlineAudio.Length, AudioCompressionFormat.PCM, inlineAudio) }));
            return path;
        }

        private static AssetsManager Load(string path)
        {
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };
            manager.LoadFiles(path);
            return manager;
        }

        private static byte[] Slice(byte[] bytes, int offset, int size) => bytes.AsSpan(offset, size).ToArray();

        [Fact]
        public void ExternalData_IsWhatEachObjectKeepsInItsResourceFile()
        {
            var manager = Load(WriteGame());
            var objects = Assert.Single(manager.assetsFileList).Objects;
            var card = objects.OfType<Texture2D>().Single();
            var theme = objects.OfType<AudioClip>().Single(x => x.m_Name == "theme");
            var intro = objects.OfType<VideoClip>().Single();
            var click = objects.OfType<AudioClip>().Single(x => x.m_Name == "click");

            Assert.Equal(Slice(resS, 100, 64), RawExport.ExternalData(card, out var cardSource).GetData());
            Assert.Equal("level0.resS", cardSource);
            Assert.Equal(Slice(resource, 10, 120), RawExport.ExternalData(theme, out _).GetData());
            Assert.Equal(Slice(resource, 200, 250), RawExport.ExternalData(intro, out _).GetData());
            // Audio in the object is in its .dat already
            Assert.Null(RawExport.ExternalData(click, out var clickSource));
            Assert.Null(clickSource);
            manager.Clear();
        }

        [Theory]
        [InlineData("archive:/CAB-0123/CAB-0123.resS", ".resS")]
        [InlineData("sharedassets0.assets.ress", ".resS")]
        [InlineData("archive:/CAB-0123/CAB-0123.resource", ".resource")]
        [InlineData("data.bin", ".res")]
        [InlineData("noextension", ".res")]
        public void ResourceExtension_IsThatOfTheResourceFile(string source, string extension)
        {
            Assert.Equal(extension, RawExport.ResourceExtension(source));
        }

        // From Unity 6000.6 a source can be "cah:/" and a name without an extension: ResourceReader reads audio and
        // video from its .resource file and the rest from its .resS file
        [Theory]
        [InlineData("cah:/0123abcd", ClassIDType.AudioClip, ".resource")]
        [InlineData("cah:/0123abcd", ClassIDType.VideoClip, ".resource")]
        [InlineData("cah:/0123abcd", ClassIDType.Texture2D, ".resS")]
        [InlineData("cah:/0123abcd.resS", ClassIDType.AudioClip, ".resS")]
        [InlineData("archive:/CAB-0123/CAB-0123", ClassIDType.Texture2D, ".res")]
        public void ResourceExtension_OfACahSource_FollowsTheObjectsClass(string source, ClassIDType type, string extension)
        {
            Assert.Equal(extension, RawExport.ResourceExtension(source, type));
        }

        [Fact]
        public void CompanionPath_IsTheRawFilesNameWithAnotherExtension()
        {
            var dir = Path.Combine(root, "out");
            Assert.Equal(Path.Combine(dir, "card.resS"), RawExport.CompanionPath(Path.Combine(dir, "card.dat"), ".resS"));
            Assert.Equal(Path.Combine(dir, "card (1).resource"), RawExport.CompanionPath(Path.Combine(dir, "card (1).dat"), ".resource"));
            Assert.Equal(Path.Combine(dir, "v1.2.resS"), RawExport.CompanionPath(Path.Combine(dir, "v1.2.dat"), ".resS"));

            // A name that fit with .dat is cut to fit with the longer extension
            var longName = new string('a', ExportPaths.MaxNameLength - ".dat".Length);
            var companion = Path.GetFileName(RawExport.CompanionPath(Path.Combine(dir, longName + ".dat"), ".resource"));
            Assert.Equal(ExportPaths.MaxNameLength, companion.Length);
            Assert.EndsWith(".resource", companion);
        }

        private static string[] Files(string dir) =>
            Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)).OrderBy(f => f, StringComparer.Ordinal).ToArray();

        [Fact]
        public void RawExport_WithRawResourceData_WritesTheResourceBytesNextToEachDat()
        {
            var input = WriteGame();
            var plain = Path.Combine(root, "plain");
            var withData = Path.Combine(root, "with data");

            Assert.Equal(0, CommandLine.Init(new[] { input, plain, "--game", "Normal", "--export_type", "Raw", "--logger_flags", "Error" }));
            Assert.Equal(0, CommandLine.Init(new[] { input, withData, "--game", "Normal", "--export_type", "Raw", "--raw_resource_data", "--logger_flags", "Error" }));

            // Off: one .dat per object, as before
            var datFiles = new[] { @"AudioClip\click.dat", @"AudioClip\theme.dat", @"Texture2D\card.dat", @"VideoClip\intro.dat" };
            Assert.Equal(datFiles, Files(plain));

            Assert.Equal(new[] { @"AudioClip\click.dat", @"AudioClip\theme.dat", @"AudioClip\theme.resource", @"Texture2D\card.dat", @"Texture2D\card.resS", @"VideoClip\intro.dat", @"VideoClip\intro.resource" }, Files(withData));
            Assert.Equal(Slice(resS, 100, 64), File.ReadAllBytes(Path.Combine(withData, "Texture2D", "card.resS")));
            Assert.Equal(Slice(resource, 10, 120), File.ReadAllBytes(Path.Combine(withData, "AudioClip", "theme.resource")));
            Assert.Equal(Slice(resource, 200, 250), File.ReadAllBytes(Path.Combine(withData, "VideoClip", "intro.resource")));
            // The .dat files are the same with the option as without it
            foreach (var dat in datFiles)
            {
                Assert.Equal(File.ReadAllBytes(Path.Combine(plain, dat)), File.ReadAllBytes(Path.Combine(withData, dat)));
            }
        }

        [Fact]
        public void RawExport_WithRawResourceData_StillWritesTheDat_WhenTheResourceFileIsMissing()
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "missing")).FullName;
            var path = Path.Combine(dir, "level0");
            File.WriteAllBytes(path, AssetsFile(SyntheticObjects.Version, null,
                new SerializedObject { PathID = 1, ClassID = SyntheticObjects.AudioClipClass, Data = SyntheticObjects.AudioClip("lost", "level0.resource", 0, 64) }));
            var manager = Load(path);
            var clip = Assert.Single(Assert.Single(manager.assetsFileList).Objects.OfType<AudioClip>());
            var output = Path.Combine(root, "out") + Path.DirectorySeparatorChar;
            Studio.FileNameFormat = FileNameFormat.Name;
            Studio.AllowDuplicates = false;
            Studio.OverwriteExisting = false;
            Studio.RawResourceData = true;
            ExportPaths.Reset();
            try
            {
                using var log = new LogCapture();
                Assert.True(Exporter.ExportRawFile(new AssetItem(clip), output));
                Assert.Contains(log.Of(LoggerEvent.Warning), m => m.Contains("\"lost\"") && m.Contains("level0.resource"));
            }
            finally
            {
                Studio.RawResourceData = false;
                manager.Clear();
            }
            Assert.Equal(new[] { "lost.dat" }, Files(output));
        }

        [Fact]
        public void RawResourceData_IsOffUnlessGiven()
        {
            var binder = new OptionsBinder();
            var command = new RootCommand { binder.RawResourceData, binder.AssetExportType, binder.GameName, binder.Input, binder.Output };
            var off = command.Parse(new[] { "in", "out", "--game", "Normal", "--export_type", "Raw" });
            Assert.Empty(off.Errors);
            Assert.False(off.GetValueForOption(binder.RawResourceData));
            var on = command.Parse(new[] { "in", "out", "--game", "Normal", "--export_type", "Raw", "--raw_resource_data" });
            Assert.Empty(on.Errors);
            Assert.True(on.GetValueForOption(binder.RawResourceData));
        }
    }
}
