using System;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.IO;
using System.Linq;
using AssetStudio.CLI;
using Xunit;

namespace AssetStudio.Tests
{
    [CollectionDefinition(nameof(CommandLineTests), DisableParallelization = true)]
    public class CommandLineCollection
    {
    }

    // Program.Run sets static state (logger, assets manager): run these on their own
    [Collection(nameof(CommandLineTests))]
    public class CommandLineTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), "assetstudio-cli-" + Guid.NewGuid().ToString("N"));

        public CommandLineTests()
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

        private static (OptionsBinder binder, ParseResult result) Parse(params string[] args)
        {
            var binder = new OptionsBinder();
            var command = new RootCommand
            {
                binder.LoggerFlags, binder.TypeFilter, binder.NameFilter, binder.ContainerFilter, binder.GameName,
                binder.Input, binder.Output
            };
            return (binder, command.Parse(args));
        }

        private static string[] Args(params string[] options) => new[] { "in", "out", "--game", "Normal" }.Concat(options).ToArray();

        [Theory]
        [InlineData("Warning,Error")]
        [InlineData("Warning|Error")]
        [InlineData("warning | error")]
        public void LoggerFlags_JoinedWithCommaOrPipe_GiveBothEvents(string value)
        {
            var (binder, result) = Parse(Args("--logger_flags", value));
            Assert.Empty(result.Errors);
            Assert.Equal(new[] { LoggerEvent.Warning, LoggerEvent.Error }, result.GetValueForOption(binder.LoggerFlags));
        }

        [Fact]
        public void LoggerFlags_AsSeparateValues_GiveBothEvents()
        {
            var (binder, result) = Parse(Args("--logger_flags", "Warning", "Error"));
            Assert.Empty(result.Errors);
            Assert.Equal(new[] { LoggerEvent.Warning, LoggerEvent.Error }, result.GetValueForOption(binder.LoggerFlags));
        }

        [Fact]
        public void LoggerFlags_WhenNotGiven_KeepTheDefault()
        {
            var (binder, result) = Parse(Args());
            Assert.Empty(result.Errors);
            Assert.Equal(new[] { LoggerEvent.Debug, LoggerEvent.Info, LoggerEvent.Warning, LoggerEvent.Error }, result.GetValueForOption(binder.LoggerFlags));
        }

        [Theory]
        [InlineData("Warnin,Error")]
        [InlineData("3")]
        public void LoggerFlags_Unknown_IsAParseError(string value)
        {
            var (_, result) = Parse(Args("--logger_flags", value));
            Assert.Contains(result.Errors, e => e.Message.Contains("Unknown log event"));
        }

        [Fact]
        public void Names_KeepSpacesInsideOneValue()
        {
            var (binder, result) = Parse(Args("--names", "Title Shared Data"));
            Assert.Empty(result.Errors);
            var regex = Assert.Single(result.GetValueForOption(binder.NameFilter));
            Assert.Matches(regex, "Title Shared Data");
            Assert.DoesNotMatch(regex, "UI Shared Data");
        }

        [Fact]
        public void Names_UseEveryValue()
        {
            var (binder, result) = Parse(Args("--names", "Title Shared Data", "UI Shared Data", "--containers", "a/b", "c/d"));
            Assert.Empty(result.Errors);
            Assert.Equal(new[] { "Title Shared Data", "UI Shared Data" }, result.GetValueForOption(binder.NameFilter).Select(r => r.ToString()));
            Assert.Equal(new[] { "a/b", "c/d" }, result.GetValueForOption(binder.ContainerFilter).Select(r => r.ToString()));
        }

        [Fact]
        public void Names_FromAFileWithABackslashPath_AreRead()
        {
            var list = Path.Combine(dir, "names list.txt");
            File.WriteAllText(list, "Title Shared Data\r\n\r\nCard Shared Data\r\n");
            Assert.Contains('\\', list);

            var (binder, result) = Parse(Args("--names", list, "UI Shared Data"));
            Assert.Empty(result.Errors);
            Assert.Equal(new[] { "Title Shared Data", "Card Shared Data", "UI Shared Data" }, result.GetValueForOption(binder.NameFilter).Select(r => r.ToString()));
        }

        [Fact]
        public void Names_ABadRegexInAFile_IsAParseErrorNamingTheLine()
        {
            var list = Path.Combine(dir, "bad.txt");
            File.WriteAllText(list, "Title Shared Data\n(unclosed\n");

            var (_, result) = Parse(Args("--names", list));
            Assert.Contains(result.Errors, e => e.Message.Contains("line 2"));
        }

        [Fact]
        public void Names_ABadRegex_IsAParseError()
        {
            var (_, result) = Parse(Args("--names", "("));
            Assert.Contains(result.Errors, e => e.Message.Contains("neither a file nor a valid regex"));
        }

        [Fact]
        public void ExitCode_IsNonZero_WhenArgumentsDoNotParse()
        {
            var input = Path.Combine(dir, "in.bundle");
            File.WriteAllBytes(input, new byte[16]);
            Assert.NotEqual(0, CommandLine.Init(new[] { input, Path.Combine(dir, "out"), "--game", "Normal", "--logger_flags", "Warnin" }));
            Assert.NotEqual(0, CommandLine.Init(new[] { input, Path.Combine(dir, "out"), "--game", "NoSuchGame" }));
            Assert.NotEqual(0, CommandLine.Init(new[] { input }));
        }

        [Fact]
        public void ExitCode_IsOne_WhenTheInputDoesNotExist()
        {
            Assert.Equal(1, CommandLine.Init(new[] { Path.Combine(dir, "missing"), Path.Combine(dir, "out"), "--game", "Normal" }));
            Assert.False(Directory.Exists(Path.Combine(dir, "out")));
        }

        [Fact]
        public void ExitCode_IsOne_WhenTheInputFolderHasNoFiles()
        {
            var empty = Directory.CreateDirectory(Path.Combine(dir, "empty")).FullName;
            Assert.Equal(1, CommandLine.Init(new[] { empty, Path.Combine(dir, "out"), "--game", "Normal" }));
        }

        [Fact]
        public void ExitCode_IsOne_WhenATypeIsMisspelled()
        {
            var input = Path.Combine(dir, "in.bundle");
            File.WriteAllBytes(input, new byte[16]);
            Assert.Equal(1, CommandLine.Init(new[] { input, Path.Combine(dir, "out"), "--game", "Normal", "--types", "Texture2D", "MonoBehavior" }));
        }

        [Fact]
        public void ExitCode_IsZero_ForAFileWithNothingToExport()
        {
            // Not a Unity file: nothing loads and nothing is exported, but the run itself completes
            var input = Path.Combine(dir, "in.bundle");
            File.WriteAllBytes(input, new byte[16]);
            Assert.Equal(0, CommandLine.Init(new[] { input, Path.Combine(dir, "out"), "--game", "Normal", "--logger_flags", "Error" }));
        }
    }
}
