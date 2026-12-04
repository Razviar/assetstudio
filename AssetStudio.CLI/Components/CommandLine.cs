using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.CommandLine;
using System.CommandLine.Binding;
using System.CommandLine.Parsing;
using System.Text.RegularExpressions;
using System.Collections.Generic;

namespace AssetStudio.CLI
{
    public static class CommandLine
    {
        /// <returns>The process exit code: 0 on success, non-zero when the arguments do not parse or the run fails.</returns>
        public static int Init(string[] args)
        {
            var rootCommand = RegisterOptions();
            return rootCommand.Invoke(args);
        }
        public static RootCommand RegisterOptions()
        {
            var optionsBinder = new OptionsBinder();
            var rootCommand = new RootCommand()
            {
                optionsBinder.Silent,
                optionsBinder.LoggerFlags,
                optionsBinder.TypeFilter,
                optionsBinder.NameFilter,
                optionsBinder.ContainerFilter,
                optionsBinder.ExcludeNameFilter,
                optionsBinder.ExcludeContainerFilter,
                optionsBinder.PathIDFilter,
                optionsBinder.GameName,
                optionsBinder.KeyIndex,
                optionsBinder.MapOp,
                optionsBinder.MapType,
                optionsBinder.MapName,
                optionsBinder.UnityVersion,
                optionsBinder.GroupAssetsType,
                optionsBinder.StripPrefix,
                optionsBinder.AssetExportType,
                optionsBinder.ImageFormat,
                optionsBinder.FileNameFormat,
                optionsBinder.Key,
                optionsBinder.AIFile,
                optionsBinder.DummyDllFolder,
                optionsBinder.AllowDuplicates,
                optionsBinder.Overwrite,
                optionsBinder.DropAlpha,
                optionsBinder.RawResourceData,
                optionsBinder.RawByteArray,
                optionsBinder.NoAlphaMask,
                optionsBinder.KeepSpriteSize,
                optionsBinder.UnpackNormalMaps,
                optionsBinder.MaxExportTasks,
                optionsBinder.Extract,
                optionsBinder.Input,
                optionsBinder.Output
            };

            rootCommand.SetHandler(context => context.ExitCode = Program.Run(optionsBinder.Bind(context.BindingContext)));

            return rootCommand;
        }
    }
    public class Options
    {
        public bool Silent { get; set; }
        public LoggerEvent[] LoggerFlags { get; set; }
        public string[] TypeFilter { get; set; }
        public Regex[] NameFilter { get; set; }
        public Regex[] ContainerFilter { get; set; }
        public Regex[] ExcludeNameFilter { get; set; }
        public Regex[] ExcludeContainerFilter { get; set; }
        public long[] PathIDFilter { get; set; }
        public string GameName { get; set; }
        public int KeyIndex { get; set; }
        public MapOpType MapOp { get; set; }
        public ExportListType MapType { get; set; }
        public string MapName { get; set; }
        public string UnityVersion { get; set; }
        public AssetGroupOption GroupAssetsType { get; set; }
        public string StripPrefix { get; set; }
        public ExportType AssetExportType { get; set; }
        public ImageFormat ImageFormat { get; set; }
        public FileNameFormat FileNameFormat { get; set; }
        public byte Key { get; set; }
        public FileInfo AIFile { get; set; }
        public DirectoryInfo DummyDllFolder { get; set; }
        public bool AllowDuplicates { get; set; }
        public bool Overwrite { get; set; }
        public bool DropAlpha { get; set; }
        public bool RawResourceData { get; set; }
        public bool RawByteArray { get; set; }
        public bool NoAlphaMask { get; set; }
        public bool KeepSpriteSize { get; set; }
        public bool UnpackNormalMaps { get; set; }
        public int MaxExportTasks { get; set; }
        public bool Extract { get; set; }
        public FileInfo Input { get; set; }
        public DirectoryInfo Output { get; set; }
    }

    public class OptionsBinder : BinderBase<Options>
    {
        public readonly Option<bool> Silent;
        public readonly Option<LoggerEvent[]> LoggerFlags;
        public readonly Option<string[]> TypeFilter;
        public readonly Option<Regex[]> NameFilter;
        public readonly Option<Regex[]> ContainerFilter;
        public readonly Option<Regex[]> ExcludeNameFilter;
        public readonly Option<Regex[]> ExcludeContainerFilter;
        public readonly Option<long[]> PathIDFilter;
        public readonly Option<string> GameName;
        public readonly Option<int> KeyIndex;
        public readonly Option<MapOpType> MapOp;
        public readonly Option<ExportListType> MapType;
        public readonly Option<string> MapName;
        public readonly Option<string> UnityVersion;
        public readonly Option<AssetGroupOption> GroupAssetsType;
        public readonly Option<string> StripPrefix;
        public readonly Option<ExportType> AssetExportType;
        public readonly Option<ImageFormat> ImageFormat;
        public readonly Option<FileNameFormat> FileNameFormat;
        public readonly Option<byte> Key;
        public readonly Option<FileInfo> AIFile;
        public readonly Option<DirectoryInfo> DummyDllFolder;
        public readonly Option<bool> AllowDuplicates;
        public readonly Option<bool> Overwrite;
        public readonly Option<bool> DropAlpha;
        public readonly Option<bool> RawResourceData;
        public readonly Option<bool> RawByteArray;
        public readonly Option<bool> NoAlphaMask;
        public readonly Option<bool> KeepSpriteSize;
        public readonly Option<bool> UnpackNormalMaps;
        public readonly Option<int> MaxExportTasks;
        public readonly Option<bool> Extract;
        public readonly Argument<FileInfo> Input;
        public readonly Argument<DirectoryInfo> Output;

        public OptionsBinder()
        {
            Silent = new Option<bool>("--silent", "Hide log messages.");
            LoggerFlags = new Option<LoggerEvent[]>("--logger_flags", ParseLoggerFlags, false, "Log events to show. Give several as separate values or joined with ',' or '|'.") { AllowMultipleArgumentsPerToken = true, ArgumentHelpName = "Verbose,Debug,Info,Warning,Error,All" };
            TypeFilter = new Option<string[]>("--types", "Specify unity class type(s)") { AllowMultipleArgumentsPerToken = true, ArgumentHelpName = "Texture2D|Shader:Parse|Sprite:Both|etc.." };
            NameFilter = new Option<Regex[]>("--names", ParseRegexFilters, false, "Name regex filter(s), case-insensitive, matching anywhere in the name. Each value is a regex, or a file with one regex per line.")
            { AllowMultipleArgumentsPerToken = true };
            ContainerFilter = new Option<Regex[]>("--containers", ParseRegexFilters, false, "Container regex filter(s), case-insensitive, matching anywhere in the container. Each value is a regex, or a file with one regex per line.")
            { AllowMultipleArgumentsPerToken = true };
            ExcludeNameFilter = new Option<Regex[]>("--exclude_names", ParseRegexFilters, false, "Leave out assets whose name matches any of these regexes, taken as --names takes them.")
            { AllowMultipleArgumentsPerToken = true };
            ExcludeContainerFilter = new Option<Regex[]>("--exclude_containers", ParseRegexFilters, false, "Leave out assets whose container matches any of these regexes, taken as --containers takes them.")
            { AllowMultipleArgumentsPerToken = true };
            PathIDFilter = new Option<long[]>("--path_ids", ParsePathIDs, false, "Export only the assets with these PathIDs, matched exactly. Give several as separate values or joined with ','. A value can also be a file with one PathID per line.")
            { AllowMultipleArgumentsPerToken = true, ArgumentHelpName = "path_ids" };
            StripPrefix = new Option<string>("--strip_prefix", "With --group_assets ByContainer, leave this start off each container's folders: \"assets/art\" puts assets/art/cards/x.png in cards. '/' and '\\' are alike and case is ignored. A container that does not start with it keeps its whole path.")
            { ArgumentHelpName = "prefix" };
            FileNameFormat = new Option<FileNameFormat>("--filename_format", "Name exported files after the asset's name, its name and PathID (\"name @123\"), or its PathID alone.");
            MaxExportTasks = new Option<int>("--max_export_tasks", "How many assets are exported at once. 0 uses one per CPU core.")
            { ArgumentHelpName = "count" };
            Extract = new Option<bool>("--extract", "Only unpack the input's bundles (and web, blk and block files) into the output folder, each into a <file>_unpacked folder of its inner files. Nothing is exported, and the filters do not apply.");
            GameName = new Option<string>("--game", $"Specify Game.") { IsRequired = true };
            KeyIndex = new Option<int>("--key_index", "Specify key index.") { ArgumentHelpName = UnityCNManager.ToString() };
            MapOp = new Option<MapOpType>("--map_op", "Specify which map to build.");
            MapType = new Option<ExportListType>("--map_type", "AssetMap output type.");
            MapName = new Option<string>("--map_name", () => "assets_map", "Specify AssetMap file name.");
            UnityVersion = new Option<string>("--unity_version", "Specify Unity version.");
            GroupAssetsType = new Option<AssetGroupOption>("--group_assets", "Specify how exported assets should be grouped.");
            AssetExportType = new Option<ExportType>("--export_type", "Specify how assets should be exported.");
            ImageFormat = new Option<ImageFormat>("--image_format", "Specify texture export format for Texture2D and Sprite assets (Png, Jpeg, Bmp, Tga, Webp). Webp is lossless; models keep Png textures.");
            AIFile = new Option<FileInfo>("--ai_file", "Specify asset_index json file path (to recover GI containers).").LegalFilePathsOnly();
            DummyDllFolder = new Option<DirectoryInfo>("--dummy_dlls", "Specify DummyDll path.").LegalFilePathsOnly();
            AllowDuplicates = new Option<bool>("--allow_duplicates", "Export assets that share a name as \"name (n)\" instead of skipping them (also the allowDuplicates setting in the config).");
            Overwrite = new Option<bool>("--overwrite", "Replace files an earlier export left in the output folder instead of skipping those assets. Assets of this run never replace one another.");
            DropAlpha = new Option<bool>("--drop_alpha", "Write Texture2D and Sprite images without their alpha channel, every pixel opaque. For textures whose alpha is a mask for a shader rather than transparency: the image then shows the colour stored under it, as a Jpeg does.");
            RawResourceData = new Option<bool>("--raw_resource_data", "With --export_type Raw, also write the data a Texture2D, AudioClip or VideoClip keeps in a .resS or .resource file, next to its .dat as name.resS or name.resource.");
            RawByteArray = new Option<bool>("--raw_byte_array", "With --export_type Raw, also write a MonoBehaviour's first field, when it is a byte array, next to its .dat as name.bytes. A file without type trees does not say what that field is: the four bytes after the name are taken as the array's length.");
            NoAlphaMask = new Option<bool>("--no_alpha_mask", "Export sprites without their alpha texture. A sprite whose alpha Unity keeps in a second texture (ETC1 split alpha) otherwise takes its alpha from it; other sprites are the same either way.");
            KeepSpriteSize = new Option<bool>("--keep_sprite_size", "Export each sprite at the size of its own rect, with the transparent border Unity trimmed off when it packed the sprite put back, instead of the trimmed part only.");
            UnpackNormalMaps = new Option<bool>("--unpack_normal_maps", "Export Texture2D normal maps that Unity stores packed (DXT5nm or BC5, x and y only) as ordinary normal maps: x in red, y in green, z rebuilt in blue, alpha opaque. Other textures are the same either way.");
            Input = new Argument<FileInfo>("input_path", "Input file/folder.").LegalFilePathsOnly();
            Output = new Argument<DirectoryInfo>("output_path", "Output folder.").LegalFilePathsOnly();

            Key = new Option<byte>("--key", result =>
            {
                return ParseKey(result.Tokens.Single().Value);
            }, false, "XOR key to decrypt MiHoYoBinData.");

            TypeFilter.AddValidator(FilterValidator);
            MaxExportTasks.AddValidator(result =>
            {
                if (result.GetValueOrDefault<int>() < 0)
                {
                    result.ErrorMessage = "--max_export_tasks: give 0 (one per CPU core) or a positive count.";
                }
            });
            Key.AddValidator(result =>
            {
                var value = result.Tokens.Single().Value;
                try
                {
                    ParseKey(value);
                }
                catch (Exception e)
                {
                    result.ErrorMessage = "Invalid byte value.\n" + e.Message;
                }
            });

            GameName.FromAmong(GameManager.GetGameNames());

            LoggerFlags.SetDefaultValue(new LoggerEvent[] { LoggerEvent.Debug, LoggerEvent.Info, LoggerEvent.Warning, LoggerEvent.Error });
            GroupAssetsType.SetDefaultValue(AssetGroupOption.ByType);
            AssetExportType.SetDefaultValue(ExportType.Convert);
            ImageFormat.SetDefaultValue(AssetStudio.ImageFormat.Png);
            FileNameFormat.SetDefaultValue(AssetStudio.FileNameFormat.Name);
            MaxExportTasks.SetDefaultValue(0);
            MapOp.SetDefaultValue(MapOpType.None);
            MapType.SetDefaultValue(ExportListType.XML);
            KeyIndex.SetDefaultValue(0);
        }

        public byte ParseKey(string value)
        {
            if (value.StartsWith("0x"))
            {
                value = value[2..];
                return Convert.ToByte(value, 0x10);
            }
            else
            {
                return byte.Parse(value);
            }
        }

        public Options Bind(BindingContext bindingContext) => GetBoundValue(bindingContext);

        // "Warning,Error", "Warning|Error" and "Warning Error" all give Warning and Error. An unknown name is a parse
        // error: before, "Warning|Error" failed to parse, printed the help and still exited 0, so nothing was exported.
        public static LoggerEvent[] ParseLoggerFlags(ArgumentResult result)
        {
            var flags = new List<LoggerEvent>();
            foreach (var token in result.Tokens)
            {
                foreach (var name in token.Value.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!Enum.TryParse<LoggerEvent>(name, true, out var flag) || !Enum.IsDefined(flag) || int.TryParse(name, out _))
                    {
                        result.ErrorMessage = $"Unknown log event \"{name}\" in --logger_flags. Use {string.Join(", ", Enum.GetNames<LoggerEvent>())}.";
                        return Array.Empty<LoggerEvent>();
                    }
                    flags.Add(flag);
                }
            }
            return flags.ToArray();
        }

        // Each value is a file of regexes (one per line) when such a file exists, and a regex otherwise. Every value
        // given is used: before, a second value threw, and a file path with a backslash was rejected as a bad regex.
        public static Regex[] ParseRegexFilters(ArgumentResult result)
        {
            var optionName = (result.Parent as OptionResult)?.Option.Name ?? "filter";
            var items = new List<Regex>();
            foreach (var token in result.Tokens)
            {
                var value = token.Value;
                if (File.Exists(value))
                {
                    var lineNumber = 0;
                    foreach (var line in File.ReadLines(value))
                    {
                        lineNumber++;
                        if (string.IsNullOrWhiteSpace(line))
                        {
                            continue;
                        }
                        if (!TryCreateRegex(line, out var regex, out var error))
                        {
                            result.ErrorMessage = $"--{optionName}: line {lineNumber} of \"{value}\" is not a valid regex: {error}";
                            return Array.Empty<Regex>();
                        }
                        items.Add(regex);
                    }
                }
                else if (string.IsNullOrWhiteSpace(value))
                {
                    result.ErrorMessage = $"--{optionName}: empty value.";
                    return Array.Empty<Regex>();
                }
                else if (TryCreateRegex(value, out var regex, out var error))
                {
                    items.Add(regex);
                }
                else
                {
                    result.ErrorMessage = $"--{optionName}: \"{value}\" is neither a file nor a valid regex: {error}";
                    return Array.Empty<Regex>();
                }
            }
            return items.ToArray();
        }

        // Each value is a PathID, or several joined with ',', or a file with one PathID per line when such a file
        // exists. PathIDs are often negative: "--path_ids -123" works, as does "--path_ids=-123,456".
        public static long[] ParsePathIDs(ArgumentResult result)
        {
            var ids = new List<long>();
            foreach (var token in result.Tokens)
            {
                var value = token.Value;
                if (File.Exists(value))
                {
                    var lineNumber = 0;
                    foreach (var line in File.ReadLines(value))
                    {
                        lineNumber++;
                        if (string.IsNullOrWhiteSpace(line))
                        {
                            continue;
                        }
                        if (!TryParsePathID(line, out var id))
                        {
                            result.ErrorMessage = $"--path_ids: line {lineNumber} of \"{value}\" is not a PathID: \"{line.Trim()}\"";
                            return Array.Empty<long>();
                        }
                        ids.Add(id);
                    }
                    continue;
                }
                foreach (var item in value.Split(','))
                {
                    if (!TryParsePathID(item, out var id))
                    {
                        result.ErrorMessage = $"--path_ids: \"{value}\" is neither a file nor PathIDs joined with ','.";
                        return Array.Empty<long>();
                    }
                    ids.Add(id);
                }
            }
            return ids.ToArray();
        }

        private static bool TryParsePathID(string text, out long id)
        {
            return long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out id);
        }

        private static bool TryCreateRegex(string pattern, out Regex regex, out string error)
        {
            try
            {
                regex = new Regex(pattern, RegexOptions.IgnoreCase);
                error = null;
                return true;
            }
            catch (ArgumentException e)
            {
                regex = null;
                error = e.Message;
                return false;
            }
        }

        public void FilterValidator(OptionResult result)
        {
            var values = result.Tokens.Select(x => x.Value).ToArray();
            foreach (var val in values)
            {
                if (string.IsNullOrWhiteSpace(val))
                {
                    result.ErrorMessage = "Empty string.";
                    return;
                }

                try
                {
                    Regex.Match("", val, RegexOptions.IgnoreCase);
                }
                catch (ArgumentException e)
                {
                    result.ErrorMessage = "Invalid Regex.\n" + e.Message;
                    return;
                }
            }
        }

        protected override Options GetBoundValue(BindingContext bindingContext) =>
        new()
        {
            Silent = bindingContext.ParseResult.GetValueForOption(Silent),
            LoggerFlags = bindingContext.ParseResult.GetValueForOption(LoggerFlags),
            TypeFilter = bindingContext.ParseResult.GetValueForOption(TypeFilter),
            NameFilter = bindingContext.ParseResult.GetValueForOption(NameFilter),
            ContainerFilter = bindingContext.ParseResult.GetValueForOption(ContainerFilter),
            ExcludeNameFilter = bindingContext.ParseResult.GetValueForOption(ExcludeNameFilter),
            ExcludeContainerFilter = bindingContext.ParseResult.GetValueForOption(ExcludeContainerFilter),
            PathIDFilter = bindingContext.ParseResult.GetValueForOption(PathIDFilter),
            GameName = bindingContext.ParseResult.GetValueForOption(GameName),
            KeyIndex = bindingContext.ParseResult.GetValueForOption(KeyIndex),
            MapOp = bindingContext.ParseResult.GetValueForOption(MapOp),
            MapType = bindingContext.ParseResult.GetValueForOption(MapType),
            MapName = bindingContext.ParseResult.GetValueForOption(MapName),
            UnityVersion = bindingContext.ParseResult.GetValueForOption(UnityVersion),
            GroupAssetsType = bindingContext.ParseResult.GetValueForOption(GroupAssetsType),
            StripPrefix = bindingContext.ParseResult.GetValueForOption(StripPrefix),
            AssetExportType = bindingContext.ParseResult.GetValueForOption(AssetExportType),
            ImageFormat = bindingContext.ParseResult.GetValueForOption(ImageFormat),
            FileNameFormat = bindingContext.ParseResult.GetValueForOption(FileNameFormat),
            Key = bindingContext.ParseResult.GetValueForOption(Key),
            AIFile = bindingContext.ParseResult.GetValueForOption(AIFile),
            DummyDllFolder = bindingContext.ParseResult.GetValueForOption(DummyDllFolder),
            AllowDuplicates = bindingContext.ParseResult.GetValueForOption(AllowDuplicates),
            Overwrite = bindingContext.ParseResult.GetValueForOption(Overwrite),
            DropAlpha = bindingContext.ParseResult.GetValueForOption(DropAlpha),
            RawResourceData = bindingContext.ParseResult.GetValueForOption(RawResourceData),
            RawByteArray = bindingContext.ParseResult.GetValueForOption(RawByteArray),
            NoAlphaMask = bindingContext.ParseResult.GetValueForOption(NoAlphaMask),
            KeepSpriteSize = bindingContext.ParseResult.GetValueForOption(KeepSpriteSize),
            UnpackNormalMaps = bindingContext.ParseResult.GetValueForOption(UnpackNormalMaps),
            MaxExportTasks = bindingContext.ParseResult.GetValueForOption(MaxExportTasks),
            Extract = bindingContext.ParseResult.GetValueForOption(Extract),
            Input = bindingContext.ParseResult.GetValueForArgument(Input),
            Output = bindingContext.ParseResult.GetValueForArgument(Output)
        };
    }
}
