using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using static AssetStudio.CLI.Exporter;
using System.Globalization;
using System.Xml;
using System.Threading;
using System.Threading.Tasks;

namespace AssetStudio.CLI
{
    [Flags]
    public enum MapOpType
    {
        None,
        Load,
        CABMap,
        AssetMap = 4,
        Both = 8,
        All = Both | Load,
    }

    internal static class Studio
    {
        public static Game Game;
        public static bool SkipContainer = false;
        // From --allow_duplicates (or the allowDuplicates setting) and --overwrite: see ExportPaths.TryReserve
        public static bool AllowDuplicates = false;
        public static bool OverwriteExisting = false;
        // From --drop_alpha: see ImageExtensions.WriteToStream
        public static bool DropAlpha = false;
        // From --raw_resource_data: see RawExport.WriteResourceData
        public static bool RawResourceData = false;
        // From --raw_byte_array: see RawExport.WriteLeadingByteArray
        public static bool RawByteArray = false;
        // Off with --no_alpha_mask: see SpriteHelper.GetImage
        public static bool SpriteAlphaMask = true;
        // From --keep_sprite_size: see SpriteHelper.GetImage
        public static bool KeepSpriteSize = false;
        // From --unpack_normal_maps: see Texture2DExtensions.ConvertToImage
        public static bool UnpackNormalMaps = false;
        // From --filename_format: see ExportPaths.FileName
        public static FileNameFormat FileNameFormat = FileNameFormat.Name;
        // From --strip_prefix: see ExportPaths.StripPrefix
        public static string StripPrefix = null;
        // From --max_export_tasks; 0 is one per CPU core
        public static int MaxExportTasks = 0;
        public static AssetsManager assetsManager = new AssetsManager() { ResolveDependencies = false };
        public static AssemblyLoader assemblyLoader = new AssemblyLoader();
        public static List<AssetItem> exportableAssets = new List<AssetItem>();

        // --extract: each file of the folder is unpacked into the same relative folder under savePath. A file that
        // fails is logged and the others are still unpacked.
        public static int ExtractFolder(string path, string savePath)
        {
            int extractedCount = 0;
            var files = Directory.GetFiles(path, "*.*", SearchOption.AllDirectories);
            for (int i = 0; i < files.Length; i++)
            {
                var file = files[i];
                // Not string.Replace(path, savePath): with a trailing separator on path, a file at the top of the
                // folder was unpacked next to itself, into the input folder
                var relativeFolder = Path.GetRelativePath(path, Path.GetDirectoryName(file));
                var fileSavePath = relativeFolder == "." ? savePath : Path.Combine(savePath, relativeFolder);
                try
                {
                    extractedCount += ExtractFile(file, fileSavePath);
                }
                catch (Exception e)
                {
                    Logger.Error($"Unable to unpack \"{file}\": {e.Message}");
                }
            }
            return extractedCount;
        }

        public static int ExtractFile(string[] fileNames, string savePath)
        {
            int extractedCount = 0;
            for (var i = 0; i < fileNames.Length; i++)
            {
                var fileName = fileNames[i];
                extractedCount += ExtractFile(fileName, savePath);
            }
            return extractedCount;
        }

        public static int ExtractFile(string fileName, string savePath)
        {
            int extractedCount = 0;
            var reader = new FileReader(fileName);
            reader = reader.PreProcessing(Game);
            if (reader.FileType == FileType.BundleFile)
                extractedCount += ExtractBundleFile(reader, savePath);
            else if (reader.FileType == FileType.WebFile)
                extractedCount += ExtractWebDataFile(reader, savePath);
            else if (reader.FileType == FileType.BlkFile)
                extractedCount += ExtractBlkFile(reader, savePath);
            else if (reader.FileType == FileType.BlockFile)
                extractedCount += ExtractBlockFile(reader, savePath);
            else
                reader.Dispose();
            return extractedCount;
        }

        private static int ExtractBundleFile(FileReader reader, string savePath)
        {
            Logger.Info($"Decompressing {reader.FileName} ...");
            try
            {
                var bundleFile = new BundleFile(reader, Game);
                reader.Dispose();
                if (bundleFile.fileList.Count > 0)
                {
                    var extractPath = Path.Combine(savePath, reader.FileName + "_unpacked");
                    return ExtractStreamFile(extractPath, bundleFile.fileList);
                }
            }
            catch (InvalidCastException)
            {
                Logger.Error($"Game type mismatch, Expected {nameof(Mr0k)} but got {Game.Name} ({Game.GetType().Name}) !!");
            }
            return 0;
        }

        private static int ExtractWebDataFile(FileReader reader, string savePath)
        {
            Logger.Info($"Decompressing {reader.FileName} ...");
            var webFile = new WebFile(reader);
            reader.Dispose();
            if (webFile.fileList.Count > 0)
            {
                var extractPath = Path.Combine(savePath, reader.FileName + "_unpacked");
                return ExtractStreamFile(extractPath, webFile.fileList);
            }
            return 0;
        }

        private static int ExtractBlkFile(FileReader reader, string savePath)
        {
            int total = 0;
            Logger.Info($"Decompressing {reader.FileName} ...");
            try
            {
                using var stream = BlkUtils.Decrypt(reader, (Blk)Game);
                do
                {
                    stream.Offset = stream.AbsolutePosition;
                    var dummyPath = Path.Combine(reader.FullPath, stream.AbsolutePosition.ToString("X8"));
                    var subReader = new FileReader(dummyPath, stream, true);
                    var subSavePath = Path.Combine(savePath, reader.FileName + "_unpacked");
                    switch (subReader.FileType)
                    {
                        case FileType.BundleFile:
                            total += ExtractBundleFile(subReader, subSavePath);
                            break;
                        case FileType.MhyFile:
                            total += ExtractMhyFile(subReader, subSavePath);
                            break;
                    }
                } while (stream.Remaining > 0);
            }
            catch (InvalidCastException)
            {
                Logger.Error($"Game type mismatch, Expected {nameof(Blk)} but got {Game.Name} ({Game.GetType().Name}) !!");
            }
            return total;
        }

        private static int ExtractBlockFile(FileReader reader, string savePath)
        {
            int total = 0;
            Logger.Info($"Decompressing {reader.FileName} ...");
            using var stream = new OffsetStream(reader.BaseStream, 0);
            do
            {
                stream.Offset = stream.AbsolutePosition;
                var subSavePath = Path.Combine(savePath, reader.FileName + "_unpacked");
                var dummyPath = Path.Combine(reader.FullPath, stream.AbsolutePosition.ToString("X8"));
                var subReader = new FileReader(dummyPath, stream, true);
                total += ExtractBundleFile(subReader, subSavePath);
            } while (stream.Remaining > 0);
            return total;
        }

        private static int ExtractMhyFile(FileReader reader, string savePath)
        {
            Logger.Info($"Decompressing {reader.FileName} ...");
            try
            {
                var mhy0File = new MhyFile(reader, (Mhy)Game);
                reader.Dispose();
                if (mhy0File.fileList.Count > 0)
                {
                    var extractPath = Path.Combine(savePath, reader.FileName + "_unpacked");
                    return ExtractStreamFile(extractPath, mhy0File.fileList);
                }
            }
            catch (InvalidCastException)
            {
                Logger.Error($"Game type mismatch, Expected {nameof(Mhy)} but got {Game.Name} ({Game.GetType().Name}) !!");
            }
            return 0;
        }

        private static int ExtractStreamFile(string extractPath, List<StreamFile> fileList)
        {
            int extractedCount = 0;
            foreach (var file in fileList)
            {
                // The inner path comes from the file: keep it inside extractPath, as container folders are kept
                var filePath = Path.Combine(extractPath, ExportPaths.SafeRelativePath(file.path));
                var fileDirectory = Path.GetDirectoryName(filePath);
                if (!Directory.Exists(fileDirectory))
                {
                    Directory.CreateDirectory(fileDirectory);
                }
                if (OverwriteExisting || !File.Exists(filePath))
                {
                    using (var fileStream = File.Create(filePath))
                    {
                        file.stream.CopyTo(fileStream);
                    }
                    extractedCount += 1;
                }
                file.stream.Dispose();
            }
            return extractedCount;
        }

        public static void UpdateContainers()
        {
            if (exportableAssets.Count > 0)
            {
                Logger.Info("Updating Containers...");
                foreach (var asset in exportableAssets)
                {
                    if (int.TryParse(asset.Container, out var value))
                    {
                        var last = unchecked((uint)value);
                        var name = Path.GetFileNameWithoutExtension(asset.SourceFile.originalPath);
                        if (uint.TryParse(name, out var id))
                        {
                            var path = ResourceIndex.GetContainer(id, last);
                            if (!string.IsNullOrEmpty(path))
                            {
                                asset.Container = path;
                                if (asset.Type == ClassIDType.MiHoYoBinData)
                                {
                                    asset.Text = Path.GetFileNameWithoutExtension(path);
                                }
                            }
                        }
                    }
                }
                Logger.Info("Updated !!");
            }
        }

        public static void BuildAssetData(AssetFilter filter, ref int i)
        {
            var objectAssetItemDic = new Dictionary<Object, AssetItem>();
            var mihoyoBinDataNames = new List<(PPtr<Object>, string)>();
            var containers = new List<(PPtr<Object>, string)>();
            foreach (var assetsFile in assetsManager.assetsFileList)
            {
                foreach (var asset in assetsFile.Objects)
                {
                    ProcessAssetData(asset, objectAssetItemDic, mihoyoBinDataNames, containers, ref i);
                }
            }
            foreach ((var pptr, var name) in mihoyoBinDataNames)
            {
                if (pptr.TryGet<MiHoYoBinData>(out var obj))
                {
                    var assetItem = objectAssetItemDic[obj];
                    if (int.TryParse(name, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hash))
                    {
                        assetItem.Text = name;
                        assetItem.Container = hash.ToString();
                    }
                    else assetItem.Text = $"BinFile #{assetItem.m_PathID}";
                }
            }
            if (!SkipContainer)
            {
                foreach ((var pptr, var container) in containers)
                {
                    if (pptr.TryGet(out var obj))
                    {
                        objectAssetItemDic[obj].Container = container;
                    }
                }
                containers.Clear();
                if (Game.Type.IsGISubGroup())
                {
                    UpdateContainers();
                }
            }

            var matches = exportableAssets.Where(x => filter.Matches(x.Text, x.Container, x.Type, x.m_PathID)).ToArray();
            exportableAssets.Clear();
            exportableAssets.AddRange(matches);
        }

        public static void ProcessAssetData(Object asset, Dictionary<Object, AssetItem> objectAssetItemDic, List<(PPtr<Object>, string)> mihoyoBinDataNames, List<(PPtr<Object>, string)> containers, ref int i)
        {
            var assetItem = new AssetItem(asset);
            objectAssetItemDic.Add(asset, assetItem);
            assetItem.UniqueID = "#" + i++;
            var exportable = false;
            switch (asset)
            {
                case GameObject m_GameObject:
                    exportable = ClassIDType.GameObject.CanExport() && m_GameObject.HasModel();
                    break;
                case Texture2D m_Texture2D:
                    if (!string.IsNullOrEmpty(m_Texture2D.m_StreamData?.path))
                        assetItem.FullSize = asset.byteSize + m_Texture2D.m_StreamData.size;
                    exportable = ClassIDType.Texture2D.CanExport();
                    break;
                case Texture2DArray m_Texture2DArray:
                    if (!string.IsNullOrEmpty(m_Texture2DArray.m_StreamData?.path))
                        assetItem.FullSize = asset.byteSize + m_Texture2DArray.m_StreamData.size;
                    exportable = ClassIDType.Texture2DArray.CanExport();
                    break;
                case AudioClip m_AudioClip:
                    if (!string.IsNullOrEmpty(m_AudioClip.m_Source))
                        assetItem.FullSize = asset.byteSize + m_AudioClip.m_Size;
                    exportable = ClassIDType.AudioClip.CanExport();
                    break;
                case VideoClip m_VideoClip:
                    if (!string.IsNullOrEmpty(m_VideoClip.m_OriginalPath))
                        assetItem.FullSize = asset.byteSize + m_VideoClip.m_ExternalResources.m_Size;
                    exportable = ClassIDType.VideoClip.CanExport();
                    break;
                case MonoBehaviour m_MonoBehaviour:
                    exportable = ClassIDType.MonoBehaviour.CanExport();
                    break;
                case AssetBundle m_AssetBundle:
                    foreach (var m_Container in m_AssetBundle.m_Container)
                    {
                        var preloadIndex = m_Container.Value.preloadIndex;
                        var preloadSize = m_Container.Value.preloadSize;
                        var preloadEnd = preloadIndex + preloadSize;
                        for (int k = preloadIndex; k < preloadEnd; k++)
                        {
                            containers.Add((m_AssetBundle.m_PreloadTable[k], m_Container.Key));
                        }
                    }

                    exportable = ClassIDType.AssetBundle.CanExport();
                    break;
                case IndexObject m_IndexObject:
                    foreach (var index in m_IndexObject.AssetMap)
                    {
                        mihoyoBinDataNames.Add((index.Value.Object, index.Key));
                    }

                    exportable = ClassIDType.IndexObject.CanExport();
                    break;
                case ResourceManager m_ResourceManager:
                    foreach (var m_Container in m_ResourceManager.m_Container)
                    {
                        containers.Add((m_Container.Value, m_Container.Key));
                    }

                    // Each type by its own export setting, as the GUI does: AnimationClip followed Font's,
                    // Font GameObject's (off by default, so "--types Font" exported no fonts), and
                    // ResourceManager GameObject's
                    exportable = ClassIDType.ResourceManager.CanExport();
                    break;
                case Mesh _ when ClassIDType.Mesh.CanExport():
                case TextAsset _ when ClassIDType.TextAsset.CanExport():
                case AnimationClip _ when ClassIDType.AnimationClip.CanExport():
                case Font _ when ClassIDType.Font.CanExport():
                case MovieTexture _ when ClassIDType.MovieTexture.CanExport():
                case Sprite _ when ClassIDType.Sprite.CanExport():
                case Material _ when ClassIDType.Material.CanExport():
                case MiHoYoBinData _ when ClassIDType.MiHoYoBinData.CanExport():
                case Shader _ when ClassIDType.Shader.CanExport():
                case Animator _ when ClassIDType.Animator.CanExport():
                    exportable = true;
                    break;
            }
            if (assetItem.Text == "")
            {
                assetItem.Text = assetItem.TypeString + assetItem.UniqueID;
            }

            if (exportable)
            {
                exportableAssets.Add(assetItem);
            }
        }

        public static void ExportAssets(string savePath, List<AssetItem> toExportAssets, AssetGroupOption assetGroupOption, ExportType exportType, ImageFormat imageFormat = ImageFormat.Png)
        {
            int toExportCount = toExportAssets.Count;
            int exportedCount = 0;
            int currentIndex = 0;

            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxExportTasks > 0 ? MaxExportTasks : Environment.ProcessorCount
            };

            string ExportPathOf(AssetItem asset)
            {
                string exportPath;
                switch (assetGroupOption)
                {
                    case AssetGroupOption.ByType: //type name
                        exportPath = Path.Combine(savePath, asset.TypeString);
                        break;
                    case AssetGroupOption.ByContainer: //container path
                        if (!string.IsNullOrEmpty(asset.Container))
                        {
                            // Each folder name made safe, and never outside savePath (see ExportPaths.ContainerFolder)
                            exportPath = Path.Combine(savePath, ExportPaths.ContainerFolder(asset.Container, StripPrefix));
                            if (!ExportPaths.IsInside(savePath, exportPath))
                            {
                                Logger.Warning($"{asset.TypeString} {asset.Text}: its container \"{asset.Container}\" would leave the output folder, exported by type instead");
                                exportPath = Path.Combine(savePath, asset.TypeString);
                            }
                        }
                        else
                        {
                            exportPath = Path.Combine(savePath, asset.TypeString);
                        }
                        break;
                    case AssetGroupOption.BySource: //source file
                        if (string.IsNullOrEmpty(asset.SourceFile.originalPath))
                        {
                            exportPath = Path.Combine(savePath, asset.SourceFile.fileName + "_export");
                        }
                        else
                        {
                            exportPath = Path.Combine(savePath, Path.GetFileName(asset.SourceFile.originalPath) + "_export", asset.SourceFile.fileName);
                        }
                        break;
                    default:
                        exportPath = savePath;
                        break;
                }
                return exportPath + Path.DirectorySeparatorChar;
            }

            // Not ExportPaths.Reset(): Program.Run resets once per run, because each input file is exported
            // on its own and an asset of a later file must not replace a file of an earlier one (--overwrite).
            var skipsBefore = ExportPaths.SkipCounts;
            // Assets that would get the same file name export one after another, in list order,
            // so the same asset gets the plain name (or " (1)") on every run; assets with
            // different names still export in parallel.
            var sameNameGroups = toExportAssets
                .Select(asset => (asset, exportPath: ExportPathOf(asset)))
                .GroupBy(x => x.exportPath + "|" + ExportPaths.FileName(x.asset.Text, x.asset.m_PathID, FileNameFormat), StringComparer.OrdinalIgnoreCase)
                .ToList();

            Parallel.ForEach(sameNameGroups, parallelOptions, group =>
            {
                foreach (var (asset, exportPath) in group)
                {
                    var current = Interlocked.Increment(ref currentIndex);
                    Logger.Info($"[{current}/{toExportCount}] Exporting {asset.TypeString}: {asset.Text}");

                    try
                    {
                        bool exported = false;
                        switch (exportType)
                        {
                            case ExportType.Raw:
                                exported = ExportRawFile(asset, exportPath);
                                break;
                            case ExportType.Dump:
                                exported = ExportDumpFile(asset, exportPath);
                                break;
                            case ExportType.Convert:
                                exported = ExportConvertFile(asset, exportPath, imageFormat);
                                break;
                            case ExportType.JSON:
                                exported = ExportJSONFile(asset, exportPath);
                                break;
                            case ExportType.DumpJSON:
                                exported = ExportDumpJSONFile(asset, exportPath);
                                break;
                        }

                        if (exported)
                        {
                            Interlocked.Increment(ref exportedCount);
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Export {asset.Type}:{asset.Text} error\r\n{ex.Message}\r\n{ex.StackTrace}");
                    }
                }
            });

            var skipsAfter = ExportPaths.SkipCounts;
            var statusText = ExportPaths.Summary(toExportCount, exportedCount,
                skipsAfter.SameName - skipsBefore.SameName, skipsAfter.Existing - skipsBefore.Existing,
                "--allow_duplicates exports them as \"name (n)\"", "--overwrite replaces those files");

            Logger.Info(statusText);
        }

        public static void ExportAssetsMap(string savePath, List<AssetEntry> toExportAssets, string exportListName, ExportListType exportListType)
        {
            string filename;
            switch (exportListType)
            {
                case ExportListType.XML:
                    filename = Path.Combine(savePath, $"{exportListName}.xml");
                    var settings = new XmlWriterSettings() { Indent = true };
                    using (XmlWriter writer = XmlWriter.Create(filename, settings))
                    {
                        writer.WriteStartDocument();
                        writer.WriteStartElement("Assets");
                        writer.WriteAttributeString("filename", filename);
                        writer.WriteAttributeString("createdAt", DateTime.UtcNow.ToString("s"));
                        foreach (var asset in toExportAssets)
                        {
                            writer.WriteStartElement("Asset");
                            writer.WriteElementString("Name", asset.Name);
                            writer.WriteElementString("Container", asset.Container);
                            writer.WriteStartElement("Type");
                            writer.WriteAttributeString("id", ((int)asset.Type).ToString());
                            writer.WriteValue(asset.Type.ToString());
                            writer.WriteEndElement();
                            writer.WriteElementString("PathID", asset.PathID.ToString());
                            writer.WriteElementString("Source", asset.Source);
                            writer.WriteEndElement();
                        }
                        writer.WriteEndElement();
                        writer.WriteEndDocument();
                    }
                    break;
                case ExportListType.JSON:
                    filename = Path.Combine(savePath, $"{exportListName}.json");
                    using (StreamWriter file = File.CreateText(filename))
                    {
                        JsonSerializer serializer = new JsonSerializer() { Formatting = Newtonsoft.Json.Formatting.Indented };
                        serializer.Converters.Add(new StringEnumConverter());
                        serializer.Serialize(file, toExportAssets);
                    }
                    break;
            }

            var statusText = $"Finished exporting asset list with {toExportAssets.Count()} items.";

            Logger.Info(statusText);

            Logger.Info($"AssetMap build successfully !!");
        }

        public static TypeTree MonoBehaviourToTypeTree(MonoBehaviour m_MonoBehaviour)
        {
            return m_MonoBehaviour.ConvertToTypeTree(assemblyLoader);
        }
    }

    /// <summary>
    /// Which loaded assets a run exports. An asset is exported when it passes every filter given: its type is
    /// one of --types, its name matches one of --names, its container one of --containers, its PathID is one
    /// of --path_ids, and its name matches none of --exclude_names nor its container any of --exclude_containers.
    /// A filter not given lets every asset through.
    /// </summary>
    internal sealed class AssetFilter
    {
        public ClassIDType[] Types = Array.Empty<ClassIDType>();
        public Regex[] Names = Array.Empty<Regex>();
        public Regex[] Containers = Array.Empty<Regex>();
        public Regex[] ExcludeNames = Array.Empty<Regex>();
        public Regex[] ExcludeContainers = Array.Empty<Regex>();
        public HashSet<long> PathIDs = new HashSet<long>();

        public bool Matches(string name, string container, ClassIDType type, long pathID)
        {
            name ??= string.Empty;
            container ??= string.Empty;
            return (Types.IsNullOrEmpty() || Types.Contains(type))
                && (Names.IsNullOrEmpty() || Names.Any(x => x.IsMatch(name)))
                && (Containers.IsNullOrEmpty() || Containers.Any(x => x.IsMatch(container)))
                && (PathIDs == null || PathIDs.Count == 0 || PathIDs.Contains(pathID))
                && (ExcludeNames.IsNullOrEmpty() || !ExcludeNames.Any(x => x.IsMatch(name)))
                && (ExcludeContainers.IsNullOrEmpty() || !ExcludeContainers.Any(x => x.IsMatch(container)));
        }
    }
}
