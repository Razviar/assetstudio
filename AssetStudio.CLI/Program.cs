using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetStudio.CLI.Properties;
using Newtonsoft.Json;
using static AssetStudio.CLI.Studio;

namespace AssetStudio.CLI
{
    public class Program
    {
        public static int Main(string[] args)
        {
            // Exports run on thread-pool threads: write numbers the same way on every machine
            // and every thread (the GUI does the same)
            CultureInfo.DefaultThreadCurrentCulture = new CultureInfo("en-US");
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            return CommandLine.Init(args);
        }

        /// <returns>0 when the run completed (single assets that fail to export are logged as errors and do not
        /// change it), 1 when it could not start or stopped on an exception.</returns>
        public static int Run(Options o)
        {
            try
            {
                var game = GameManager.GetGame(o.GameName);

                if (game == null)
                {
                    Console.WriteLine("Invalid Game !!");
                    Console.WriteLine(GameManager.SupportedGames());
                    return 1;
                }

                if (game.Type.IsUnityCN())
                {
                    if (!UnityCNManager.TryGetEntry(o.KeyIndex, out var unityCN))
                    {
                        Console.WriteLine("Invalid key index !!");
                        Console.WriteLine($"Available Options: \n{UnityCNManager.ToString()}");
                        return 1;
                    }

                    UnityCN.SetKey(unityCN);
                    Logger.Info($"[UnityCN] Selected Key is {unityCN}");
                }

                Studio.Game = game;
                Studio.AllowDuplicates = o.AllowDuplicates || Settings.Default.allowDuplicates;
                Studio.OverwriteExisting = o.Overwrite;
                Studio.DropAlpha = o.DropAlpha;
                Studio.RawResourceData = o.RawResourceData;
                Studio.RawByteArray = o.RawByteArray;
                Studio.SpriteAlphaMask = !o.NoAlphaMask;
                Studio.KeepSpriteSize = o.KeepSpriteSize;
                Studio.UnpackNormalMaps = o.UnpackNormalMaps;
                Studio.FileNameFormat = o.FileNameFormat;
                Studio.StripPrefix = o.StripPrefix;
                Studio.MaxExportTasks = o.MaxExportTasks;
                ExportPaths.Reset();
                Logger.Default = new ConsoleLogger();
                Logger.Flags = o.LoggerFlags.Aggregate(LoggerEvent.None, (e, x) => e | x);
                Logger.FileLogging = Settings.Default.enableFileLogging;
                AssetsHelper.Minimal = Settings.Default.minimalAssetMap;
                AssetsHelper.SetUnityVersion(o.UnityVersion);

                TypeFlags.SetTypes(JsonConvert.DeserializeObject<Dictionary<ClassIDType, (bool, bool)>>(Settings.Default.types));

                var classTypeFilter = Array.Empty<ClassIDType>();
                if (!o.TypeFilter.IsNullOrEmpty())
                {
                    var exportTexture2D = false;
                    var exportMaterial = false;
                    var classTypeFilterList = new List<ClassIDType>();
                    for (int i = 0; i < o.TypeFilter.Length; i++)
                    {
                        var typeStr = o.TypeFilter[i];
                        var type = ClassIDType.UnknownType;
                        var flag = TypeFlag.Both;

                        try
                        {
                            if (typeStr.Contains(':'))
                            {
                                var param = typeStr.Split(':');

                                flag = (TypeFlag)Enum.Parse(typeof(TypeFlag), param[1], true);

                                typeStr = param[0];
                            }

                            type = (ClassIDType)Enum.Parse(typeof(ClassIDType), typeStr, true);

                            if (type == ClassIDType.Texture2D)
                            {
                                exportTexture2D = flag.HasFlag(TypeFlag.Export);
                            }
                            else if (type == ClassIDType.Material)
                            {
                                exportMaterial = flag.HasFlag(TypeFlag.Export);
                            }

                            TypeFlags.SetType(type, flag.HasFlag(TypeFlag.Parse), flag.HasFlag(TypeFlag.Export));

                            classTypeFilterList.Add(type);
                        }
                        catch (Exception)
                        {
                            // Skipping it used to export every type when no other --types value was valid
                            Logger.Error($"--types: \"{o.TypeFilter[i]}\" is not a class type (optionally followed by :Parse, :Export or :Both), nothing exported");
                            return 1;
                        }
                    }

                    classTypeFilter = classTypeFilterList.ToArray();

                    if (ClassIDType.GameObject.CanExport() || ClassIDType.Animator.CanExport())
                    {
                        TypeFlags.SetType(ClassIDType.Texture2D, true, exportTexture2D);
                        if (Settings.Default.exportMaterials)
                        {
                            TypeFlags.SetType(ClassIDType.Material, true, exportMaterial);
                        }
                        if (ClassIDType.GameObject.CanExport())
                        {
                            TypeFlags.SetType(ClassIDType.Animator, true, false);
                        }
                        else if (ClassIDType.Animator.CanExport())
                        {
                            TypeFlags.SetType(ClassIDType.GameObject, true, false);
                        }
                    }
                }

                if (o.GroupAssetsType == AssetGroupOption.ByContainer)
                {
                    TypeFlags.SetType(ClassIDType.AssetBundle, true, false);
                }
                else if (!string.IsNullOrEmpty(o.StripPrefix))
                {
                    Logger.Warning("--strip_prefix only changes the folders of --group_assets ByContainer: ignored");
                }
                if (o.RawResourceData && o.AssetExportType != ExportType.Raw)
                {
                    Logger.Warning("--raw_resource_data only changes --export_type Raw: ignored");
                }
                if (o.RawByteArray && o.AssetExportType != ExportType.Raw)
                {
                    Logger.Warning("--raw_byte_array only changes --export_type Raw: ignored");
                }

                var inputIsFolder = Directory.Exists(o.Input.FullName);
                if (!inputIsFolder && !o.Input.Exists)
                {
                    Logger.Error($"Input path \"{o.Input.FullName}\" does not exist");
                    return 1;
                }

                assetsManager.Silent = o.Silent;
                assetsManager.Game = game;
                assetsManager.SpecifyUnityVersion = o.UnityVersion;
                o.Output.Create();

                if (o.Extract)
                {
                    return Extract(o, inputIsFolder);
                }

                if (o.Key != default)
                {
                    MiHoYoBinData.Encrypted = true;
                    MiHoYoBinData.Key = o.Key;
                }

                if (o.AIFile != null && game.Type.IsGISubGroup())
                {
                    ResourceIndex.FromFile(o.AIFile.FullName);
                }

                if (o.DummyDllFolder != null)
                {
                    assemblyLoader.Load(o.DummyDllFolder.FullName);
                }

                Logger.Info("Scanning for files...");
                var files = inputIsFolder ? AssetsManager.ListFilesToLoad(o.Input.FullName).OrderBy(x => x.Length).ToArray() : new string[] { o.Input.FullName };
                Logger.Info($"Found {files.Length} files");
                if (files.Length == 0)
                {
                    Logger.Error($"No files to load in \"{o.Input.FullName}\"");
                    return 1;
                }

                if (o.MapOp.HasFlag(MapOpType.CABMap))
                {
                    if (o.MapOp.HasFlag(MapOpType.Load))
                    {
                        AssetsHelper.BuildCABMap(files, o.MapName, o.Input.FullName, game);
                    }
                    else
                    {
                        AssetsHelper.LoadCABMapInternal(o.MapName);
                        assetsManager.ResolveDependencies = true;
                    }
                }
                if (o.MapOp.HasFlag(MapOpType.AssetMap))
                {
                    if (o.MapOp.HasFlag(MapOpType.Load))
                    {
                        files = AssetsHelper.ParseAssetMap(o.MapName, o.MapType, classTypeFilter, o.NameFilter, o.ContainerFilter);
                    }
                    else
                    {
                        Task.Run(() => AssetsHelper.BuildAssetMap(files, o.MapName, game, o.Output.FullName, o.MapType, classTypeFilter, o.NameFilter, o.ContainerFilter)).Wait();
                    }
                }
                if (o.MapOp.HasFlag(MapOpType.Both))
                {
                    Task.Run(() => AssetsHelper.BuildBoth(files, o.MapName, o.Input.FullName, game, o.Output.FullName, o.MapType, classTypeFilter, o.NameFilter, o.ContainerFilter)).Wait();
                }
                if (o.MapOp.Equals(MapOpType.None) || o.MapOp.HasFlag(MapOpType.Load))
                {
                    var i = 0;

                    var path = Path.GetDirectoryName(Path.GetFullPath(files[0]));
                    ImportHelper.MergeSplitAssets(path);
                    var toReadFile = ImportHelper.ProcessingSplitFiles(files.ToList());

                    var filter = new AssetFilter
                    {
                        Types = classTypeFilter,
                        Names = o.NameFilter ?? Array.Empty<System.Text.RegularExpressions.Regex>(),
                        Containers = o.ContainerFilter ?? Array.Empty<System.Text.RegularExpressions.Regex>(),
                        ExcludeNames = o.ExcludeNameFilter ?? Array.Empty<System.Text.RegularExpressions.Regex>(),
                        ExcludeContainers = o.ExcludeContainerFilter ?? Array.Empty<System.Text.RegularExpressions.Regex>(),
                        PathIDs = new HashSet<long>(o.PathIDFilter ?? Array.Empty<long>()),
                    };

                    var fileList = new List<string>(toReadFile);
                    foreach (var file in fileList)
                    {
                        assetsManager.LoadFiles(file);
                        if (assetsManager.assetsFileList.Count > 0)
                        {
                            BuildAssetData(filter, ref i);
                            ExportAssets(o.Output.FullName, exportableAssets, o.GroupAssetsType, o.AssetExportType, o.ImageFormat);
                        }
                        exportableAssets.Clear();
                        assetsManager.Clear();
                    }
                }
            }
            catch (Exception e)
            {
                Console.WriteLine(e);
                return 1;
            }
            return 0;
        }

        // --extract: unpack bundles (and web, blk and block files) to the output folder, as the GUI's
        // "Extract file" and "Extract folder" do; nothing is loaded as assets
        private static int Extract(Options o, bool inputIsFolder)
        {
            int extractedCount;
            if (inputIsFolder)
            {
                if (Directory.GetFiles(o.Input.FullName, "*.*", SearchOption.AllDirectories).Length == 0)
                {
                    Logger.Error($"No files to load in \"{o.Input.FullName}\"");
                    return 1;
                }
                extractedCount = ExtractFolder(o.Input.FullName, o.Output.FullName);
            }
            else
            {
                extractedCount = ExtractFile(o.Input.FullName, o.Output.FullName);
            }
            Logger.Info(extractedCount == 0 ? "Nothing extracted." : $"Extracted {extractedCount} file{(extractedCount == 1 ? "" : "s")} to \"{o.Output.FullName}\".");
            return 0;
        }
    }
}