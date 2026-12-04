using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Enumeration;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using static AssetStudio.ImportHelper;

namespace AssetStudio
{
    public class VersionPromptEventArgs : EventArgs
    {
        public string FileName { get; set; }
        public string UserProvidedVersion { get; set; }
        public bool Cancelled { get; set; }
    }

    public class AssetsManager
    {
        public Game Game;
        public event EventHandler<VersionPromptEventArgs> OnVersionPrompt;
        public bool Silent = false;
        public bool SkipProcess = false;
        public bool ResolveDependencies = false;
        public string SpecifyUnityVersion;
        public string DefaultVersion; // Fallback version for stripped files
        private string detectedFolderVersion; // Version detected from globalgamemanagers or bundles
        public CancellationTokenSource tokenSource = new CancellationTokenSource();
        public List<SerializedFile> assetsFileList = new List<SerializedFile>();

        // Thread-safe collections for parallel file loading
        private readonly object assetsFileListLock = new object();
        private readonly object importFilesLock = new object();
        private readonly object versionDetectionLock = new object();

        internal Dictionary<string, int> assetsFileIndexCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        internal ConcurrentDictionary<string, BinaryReader> resourceFileReaders = new ConcurrentDictionary<string, BinaryReader>(StringComparer.OrdinalIgnoreCase);
        // Unity 6000.7 and up: the shared type sub-trees every loaded file holds, by hash
        internal ConcurrentDictionary<string, SerializedFile.TypeTreeInfo> sharedSubTrees = new ConcurrentDictionary<string, SerializedFile.TypeTreeInfo>(StringComparer.OrdinalIgnoreCase);

        internal List<string> importFiles = new List<string>();
        internal ConcurrentDictionary<string, byte> importFilesHash = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        internal ConcurrentDictionary<string, byte> noexistFiles = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        internal ConcurrentDictionary<string, byte> assetsFileListHash = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        // Folders the current load started from: the Unity version search works from them
        private readonly List<string> loadRoots = new List<string>();
        // Unity version found by scanning a folder ("" = none). Kept across Clear() so the CLI,
        // which loads and clears one file at a time, scans each folder once.
        private readonly ConcurrentDictionary<string, string> folderVersionCache = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Position of each source file in load order; decides list order and which duplicate wins
        private readonly ConcurrentDictionary<string, int> importOrder = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int nextImportOrder;
        // fileName -> index in assetsFileList, guarded by assetsFileListLock
        private readonly Dictionary<string, int> assetsFileIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public void LoadFiles(params string[] files)
        {
            if (Silent)
            {
                Logger.Silent = true;
                Progress.Silent = true;
            }

            // Folders given with or instead of files (e.g. two folders dropped on the GUI)
            // load what is inside them; opening a folder as a file used to crash the load.
            var paths = new List<string>();
            loadRoots.Clear();
            foreach (var file in files)
            {
                if (Directory.Exists(file))
                {
                    var folder = Path.GetFullPath(file);
                    AddLoadRoot(folder);
                    MergeSplitAssets(folder, true);
                    paths.AddRange(ListFilesToLoad(folder));
                }
                else
                {
                    AddLoadRoot(Path.GetDirectoryName(Path.GetFullPath(file)));
                    paths.Add(file);
                }
            }

            if (paths.Count > 0)
            {
                var path = Path.GetDirectoryName(Path.GetFullPath(paths[0]));
                MergeSplitAssets(path);
                var toReadFile = ProcessingSplitFiles(paths);
                if (ResolveDependencies)
                    toReadFile = AssetsHelper.ProcessDependencies(toReadFile);
                Load(toReadFile);
            }

            if (Silent)
            {
                Logger.Silent = false;
                Progress.Silent = false;
            }
        }

        public void LoadFolder(string path)
        {
            if (Silent)
            {
                Logger.Silent = true;
                Progress.Silent = true;
            }

            loadRoots.Clear();
            AddLoadRoot(Path.GetFullPath(path));

            MergeSplitAssets(path, true);
            var files = ListFilesToLoad(path);
            var toReadFile = ProcessingSplitFiles(files);
            Load(toReadFile);

            if (Silent)
            {
                Logger.Silent = false;
                Progress.Silent = false;
            }
        }

        private void Load(string[] files)
        {
            lock (assetsFileListLock)
            {
                RebuildFileIndex();
            }
            foreach (var file in files)
            {
                Logger.Verbose($"caching {file} path and name to filter out duplicates");
                lock (importFilesLock)
                {
                    RecordImportOrder(file);
                    importFiles.Add(file);
                }
                importFilesHash.TryAdd(Path.GetFileName(file), 0);
            }

            Progress.Reset();

            // Parallel file loading with dynamic dependency handling
            // Files are processed in waves: load current batch in parallel, 
            // then process any new dependencies that were discovered
            int processedCount = 0;
            int totalProgress = 0;

            while (processedCount < importFiles.Count)
            {
                if (tokenSource.IsCancellationRequested)
                {
                    Logger.Info("Loading files has been aborted !!");
                    break;
                }

                // Get current batch of files to process
                int currentBatchEnd;
                lock (importFilesLock)
                {
                    currentBatchEnd = importFiles.Count;
                }

                // Process this batch in parallel
                var options = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Environment.ProcessorCount,
                    CancellationToken = tokenSource.Token
                };

                try
                {
                    Parallel.For(processedCount, currentBatchEnd, options, i =>
                    {
                        string fileToLoad;
                        lock (importFilesLock)
                        {
                            fileToLoad = importFiles[i];
                        }
                        try
                        {
                            LoadFile(fileToLoad);
                        }
                        catch (Exception e) when (e is not OperationCanceledException)
                        {
                            // One unreadable file (locked, access denied, a folder) must not abort the whole load
                            Logger.Error($"Error while loading {fileToLoad}", e);
                        }

                        int progress = Interlocked.Increment(ref totalProgress);
                        // Use approximate count since it may grow
                        Progress.Report(progress, Math.Max(progress, importFiles.Count));
                    });
                }
                catch (OperationCanceledException)
                {
                    Logger.Info("Loading files has been aborted !!");
                    break;
                }

                processedCount = currentBatchEnd;
            }

            lock (assetsFileListLock)
            {
                // Threads finish in any order: put the files back in load order, so object lists,
                // export order and which duplicate gets a " (1)" suffix are the same on every run.
                var ordered = assetsFileList
                    .OrderBy(ImportOrderOf)
                    .ThenBy(f => f.fileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                assetsFileList.Clear();
                assetsFileList.AddRange(ordered);
                RebuildFileIndex();
                assetsFileIndexCache.Clear();
            }

            importFiles.Clear();
            importFilesHash.Clear();
            noexistFiles.Clear();
            assetsFileListHash.Clear();
            AssetsHelper.ClearOffsets();

            // Unity 6000.5 and up: type trees stored outside their file, and shared sub-trees, from any loaded file
            foreach (var assetsFile in assetsFileList.Where(x => x.HasPendingTypeTrees))
            {
                assetsFile.ResolveTypeTrees();
            }

            if (!SkipProcess)
            {
                ReadAssets();
                ProcessAssets();
            }
        }

        /// <summary>
        /// "0.0.0" is the placeholder Unity writes when a build strips its version
        /// (BuildAssetBundleOptions.AssetBundleStripUnityVersion), and "5.x.x" is a generic
        /// header value: neither is a version files can be parsed with.
        /// </summary>
        public static bool IsUsableUnityVersion(string version)
        {
            if (string.IsNullOrEmpty(version))
            {
                return false;
            }
            var match = Regex.Match(version, @"^(\d+)\.(\d+)\.(\d+)");
            return match.Success && int.Parse(match.Groups[1].Value) > 0;
        }

        /// <summary>
        /// Every file under root to load: skips folders it cannot read, and loose copies of
        /// bundles unpacked next to them (folders named like "x.bundle_unpacked") so their
        /// CAB files don't load twice. Open such a folder directly to load it.
        /// </summary>
        public static List<string> ListFilesToLoad(string root)
        {
            var skipped = 0;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
                MatchType = MatchType.Win32,
            };
            var files = new FileSystemEnumerable<string>(root, (ref FileSystemEntry entry) => entry.ToFullPath(), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
                ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                {
                    if (IsUnpackedBundleFolder(entry.FileName.ToString()))
                    {
                        skipped++;
                        return false;
                    }
                    return true;
                },
            }.ToList();
            if (skipped > 0)
            {
                Logger.Info($"Skipped {skipped} unpacked bundle folder(s) (*.bundle_unpacked etc.) under {root}; open one directly to load it");
            }
            return files;
        }

        private static readonly string[] unpackedBundleSuffixes = { ".bundle_unpacked", ".unity3d_unpacked", ".ab_unpacked", ".assetbundle_unpacked", ".assets_unpacked" };

        private static bool IsUnpackedBundleFolder(string folderName) =>
            unpackedBundleSuffixes.Any(suffix => folderName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        private static bool IsInsideUnpackedBundleFolder(string path)
        {
            var dir = Path.GetDirectoryName(path);
            return !string.IsNullOrEmpty(dir) && dir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(IsUnpackedBundleFolder);
        }

        private void AddLoadRoot(string folder)
        {
            if (!string.IsNullOrEmpty(folder) && !loadRoots.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                loadRoots.Add(folder);
            }
        }

        // Called under importFilesLock
        private void RecordImportOrder(string file)
        {
            importOrder.TryAdd(Path.GetFullPath(file), nextImportOrder++);
        }

        private int ImportOrderOf(SerializedFile file)
        {
            var source = file.originalPath ?? file.fullName;
            return source != null && importOrder.TryGetValue(Path.GetFullPath(source), out var order) ? order : int.MaxValue;
        }

        // Called under assetsFileListLock
        private void RebuildFileIndex()
        {
            assetsFileIndexByName.Clear();
            for (var i = 0; i < assetsFileList.Count; i++)
            {
                assetsFileIndexByName[assetsFileList[i].fileName] = i;
            }
        }

        // Called under assetsFileListLock. Adds the file, or decides between it and a file of the
        // same name: a copy from a bundle beats a loose copy, otherwise the one earlier in load
        // order wins whichever thread got here first. Returns false if the new file was dropped.
        private bool AddOrReplaceAssetsFile(SerializedFile assetsFile, string source)
        {
            if (!assetsFileIndexByName.TryGetValue(assetsFile.fileName, out var index))
            {
                assetsFileIndexByName[assetsFile.fileName] = assetsFileList.Count;
                assetsFileListHash.TryAdd(assetsFile.fileName, 0);
                assetsFileList.Add(assetsFile);
                return true;
            }

            var existing = assetsFileList[index];
            var replace = existing.IsFromBundle != assetsFile.IsFromBundle
                ? assetsFile.IsFromBundle
                : ImportOrderOf(assetsFile) < ImportOrderOf(existing);
            if (!replace)
            {
                Logger.Info($"Skipping {source} ({assetsFile.fileName}): already have the {(existing.IsFromBundle ? "bundle" : "standalone")} copy from {existing.originalPath ?? existing.fullName}");
                return false;
            }

            Logger.Info($"Using {source} for {assetsFile.fileName} instead of {existing.originalPath ?? existing.fullName}");
            assetsFileList[index] = assetsFile;
            existing.reader?.Dispose();
            return true;
        }

        /// <summary>
        /// Looks for the real Unity version near the loaded files, for files whose version is
        /// stripped: first inside each load folder (globalgamemanagers, data.unity3d, a few
        /// bundles), then up to four parent folders and their *_Data folders, where the player's
        /// own data files keep the version even when its bundles strip it
        /// (e.g. StreamingAssets/aa/... -> SNAP_Data/data.unity3d). Each folder is scanned once.
        /// </summary>
        private string FindUnityVersionNearLoad()
        {
            foreach (var root in loadRoots)
            {
                var version = folderVersionCache.GetOrAdd(root, ScanForUnityVersion);
                if (!string.IsNullOrEmpty(version))
                {
                    return version;
                }
            }
            return null;
        }

        internal string ScanForUnityVersion(string root)
        {
            try
            {
                string globalGameManagers = null, dataUnity3d = null;
                var bundles = new List<string>();
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0, MaxRecursionDepth = 8 };
                foreach (var file in Directory.EnumerateFiles(root, "*", options))
                {
                    var name = Path.GetFileName(file);
                    if (globalGameManagers == null && name.Equals("globalgamemanagers", StringComparison.OrdinalIgnoreCase))
                    {
                        globalGameManagers = file;
                        break;
                    }
                    if (dataUnity3d == null && name.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase))
                    {
                        dataUnity3d = file;
                    }
                    else if (bundles.Count < 5 && (name.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".unity3d", StringComparison.OrdinalIgnoreCase)))
                    {
                        bundles.Add(file);
                    }
                }

                var version = TryVersionFrom(globalGameManagers, dataUnity3d);
                if (version == null)
                {
                    foreach (var bundle in bundles)
                    {
                        version = TryExtractVersionFromBundle(bundle);
                        if (version != null)
                        {
                            break;
                        }
                    }
                }

                // The player's data folder above the bundles (StreamingAssets lives inside it)
                var parent = Directory.GetParent(root);
                for (var level = 0; version == null && parent != null && level < 4; level++, parent = parent.Parent)
                {
                    var candidates = new List<string> { parent.FullName };
                    candidates.AddRange(Directory.EnumerateDirectories(parent.FullName, "*_Data", new EnumerationOptions { IgnoreInaccessible = true }));
                    foreach (var dir in candidates)
                    {
                        version = TryVersionFrom(Path.Combine(dir, "globalgamemanagers"), Path.Combine(dir, "data.unity3d"));
                        if (version != null)
                        {
                            break;
                        }
                    }
                }

                if (version != null)
                {
                    Logger.Info($"Found Unity version {version} for files under {root}");
                }
                return version ?? "";
            }
            catch (Exception e)
            {
                Logger.Verbose($"Error looking for the Unity version near {root}: {e.Message}");
                return "";
            }
        }

        private string TryVersionFrom(string globalGameManagers, string dataUnity3d)
        {
            string version = null;
            if (globalGameManagers != null && File.Exists(globalGameManagers))
            {
                version = TryExtractVersionFromFile(globalGameManagers);
            }
            if (version == null && dataUnity3d != null && File.Exists(dataUnity3d))
            {
                version = TryExtractVersionFromBundle(dataUnity3d);
            }
            return version;
        }

        private string TryExtractVersionFromFile(string filePath)
        {
            try
            {
                using (var reader = new FileReader(filePath))
                {
                    if (reader.FileType == FileType.AssetsFile)
                    {
                        var tempFile = new SerializedFile(reader, this);
                        if (!tempFile.IsVersionStripped && IsUsableUnityVersion(tempFile.unityVersion))
                        {
                            return tempFile.unityVersion;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Verbose($"Error reading {filePath}: {e.Message}");
            }
            return null;
        }

        private string TryExtractVersionFromBundle(string filePath)
        {
            try
            {
                using (var reader = new FileReader(filePath))
                {
                    if (reader.FileType == FileType.BundleFile)
                    {
                        string revision;
                        if (Game == null || !(Game.Type.IsBH3Group() || Game.Type.IsBH3PrePre()))
                        {
                            // Only the header is needed: a BundleFile would decompress every block,
                            // and data.unity3d can hold the whole game.
                            reader.Position = 0;
                            reader.ReadStringToNull(20); // signature
                            reader.ReadUInt32();         // format version
                            reader.ReadStringToNull(20); // "5.x.x"
                            revision = reader.ReadStringToNull(64);
                        }
                        else
                        {
                            // These games encrypt the header
                            revision = new BundleFile(reader, Game).m_Header.unityRevision;
                        }
                        if (IsUsableUnityVersion(revision))
                        {
                            return revision;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Verbose($"Error reading bundle {filePath}: {e.Message}");
            }
            return null;
        }

        private void LoadFile(string fullName)
        {
            var reader = new FileReader(fullName);
            reader = reader.PreProcessing(Game);
            LoadFile(reader);
        }

        // fromZip: the file is an entry of a zip, so it has no folder on disk to look for its externals in
        private void LoadFile(FileReader reader, bool fromZip = false)
        {
            switch (reader.FileType)
            {
                case FileType.AssetsFile:
                    LoadAssetsFile(reader, fromZip);
                    break;
                case FileType.BundleFile:
                    LoadBundleFile(reader);
                    break;
                case FileType.WebFile:
                    LoadWebFile(reader);
                    break;
                case FileType.GZipFile:
                    LoadFile(DecompressGZip(reader), fromZip);
                    break;
                case FileType.BrotliFile:
                    LoadFile(DecompressBrotli(reader), fromZip);
                    break;
                case FileType.ZipFile:
                    LoadZipFile(reader);
                    break;
                case FileType.BlockFile:
                    LoadBlockFile(reader);
                    break;
                case FileType.BlkFile:
                    LoadBlkFile(reader);
                    break;
                case FileType.MhyFile:
                    LoadMhyFile(reader);
                    break;
                default:
                    // Not a file we load (.resS and other resources are opened by name later):
                    // close it now instead of holding the handle until the GC finds it
                    reader.Dispose();
                    break;
            }
        }

        private void LoadAssetsFile(FileReader reader, bool fromZip = false)
        {
            Logger.Info($"Loading {reader.FullPath}");
            try
            {
                var assetsFile = new SerializedFile(reader, this);
                CheckStrippedVersion(assetsFile);

                lock (assetsFileListLock)
                {
                    if (!AddOrReplaceAssetsFile(assetsFile, reader.FullPath))
                    {
                        reader.Dispose();
                        return; // Don't process externals for a skipped duplicate
                    }
                }

                // An entry's path is inside the zip, a folder that does not exist: searching it threw, and the catch
                // below closed the reader of a file already in the list. Other entries load with the zip itself.
                if (fromZip)
                {
                    return;
                }

                foreach (var sharedFile in assetsFile.m_Externals)
                {
                    Logger.Verbose($"{assetsFile.fileName} needs external file {sharedFile.fileName}, attempting to look it up...");
                    var sharedFileName = sharedFile.fileName;

                    // Thread-safe check - TryAdd returns false if key already exists
                    if (importFilesHash.TryAdd(sharedFileName, 0))
                    {
                        var sharedFilePath = Path.Combine(Path.GetDirectoryName(reader.FullPath), sharedFileName);
                        if (!noexistFiles.ContainsKey(sharedFilePath))
                        {
                            if (!File.Exists(sharedFilePath))
                            {
                                var searchOptions = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0, MatchType = MatchType.Win32 };
                                // Prefer a real file over a loose copy inside an unpacked bundle folder
                                var findFiles = Directory.GetFiles(Path.GetDirectoryName(reader.FullPath), sharedFileName, searchOptions)
                                    .OrderBy(f => IsInsideUnpackedBundleFolder(f) ? 1 : 0)
                                    .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                                    .ToArray();
                                if (findFiles.Length > 0)
                                {
                                    Logger.Verbose($"Found {findFiles.Length} matching files, picking first file {findFiles[0]} !!");
                                    sharedFilePath = findFiles[0];
                                }
                            }
                            if (File.Exists(sharedFilePath))
                            {
                                lock (importFilesLock)
                                {
                                    RecordImportOrder(sharedFilePath);
                                    importFiles.Add(sharedFilePath);
                                }
                            }
                            else
                            {
                                Logger.Verbose("Nothing was found, caching into non existant files to avoid repeated searching !!");
                                noexistFiles.TryAdd(sharedFilePath, 0);
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading assets file {reader.FullPath}", e);
                reader.Dispose();
            }
        }

        private void LoadAssetsFromMemory(FileReader reader, string originalPath, string unityVersion = null, long originalOffset = 0)
        {
            Logger.Verbose($"Loading asset file {reader.FileName} with version {unityVersion} from {originalPath} at offset 0x{originalOffset:X8}");

            try
            {
                var assetsFile = new SerializedFile(reader, this);
                assetsFile.originalPath = originalPath;
                assetsFile.offset = originalOffset;
                assetsFile.IsFromBundle = true; // Mark as loaded from bundle/archive
                if (!string.IsNullOrEmpty(unityVersion) && assetsFile.header.m_Version < SerializedFileFormatVersion.Unknown_7)
                {
                    assetsFile.SetVersion(unityVersion);
                }
                CheckStrippedVersion(assetsFile);

                lock (assetsFileListLock)
                {
                    AddOrReplaceAssetsFile(assetsFile, originalPath);
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading assets file {reader.FullPath} from {Path.GetFileName(originalPath)}", e);
                resourceFileReaders.TryAdd(reader.FileName, reader);
            }
        }

        private void LoadBundleFile(FileReader reader, string originalPath = null, long originalOffset = 0, bool log = true)
        {
            if (log)
            {
                Logger.Info("Loading " + reader.FullPath);
            }
            try
            {
                var bundleFile = new BundleFile(reader, Game);

                // Priority 2: Extract Unity version from bundle header if available (thread-safe).
                // Stripped builds write "0.0.0" here: that is not a version.
                if (IsUsableUnityVersion(bundleFile.m_Header.unityRevision))
                {
                    lock (versionDetectionLock)
                    {
                        if (string.IsNullOrEmpty(detectedFolderVersion))
                        {
                            detectedFolderVersion = bundleFile.m_Header.unityRevision;
                            Logger.Info($"Detected Unity version from bundle: {detectedFolderVersion}");
                        }
                    }
                }

                foreach (var file in bundleFile.fileList)
                {
                    var dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), file.fileName);
                    var subReader = new FileReader(dummyPath, file.stream);
                    if (subReader.FileType == FileType.AssetsFile)
                    {
                        LoadAssetsFromMemory(subReader, originalPath ?? reader.FullPath, bundleFile.m_Header.unityRevision, originalOffset);
                    }
                    else
                    {
                        Logger.Verbose("Caching resource stream");
                        resourceFileReaders.TryAdd(file.fileName, subReader); //TODO
                    }
                }
            }
            catch (InvalidCastException)
            {
                Logger.Error($"Game type mismatch, Expected {nameof(Mr0k)} but got {Game.Name} ({Game.GetType().Name}) !!");
            }
            catch (Exception e)
            {
                var str = $"Error while reading bundle file {reader.FullPath}";
                if (originalPath != null)
                {
                    str += $" from {Path.GetFileName(originalPath)}";
                }
                Logger.Error(str, e);
            }
            finally
            {
                reader.Dispose();
            }
        }

        private void LoadWebFile(FileReader reader)
        {
            Logger.Info("Loading " + reader.FullPath);
            try
            {
                var webFile = new WebFile(reader);
                foreach (var file in webFile.fileList)
                {
                    var dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), file.fileName);
                    var subReader = new FileReader(dummyPath, file.stream);
                    switch (subReader.FileType)
                    {
                        case FileType.AssetsFile:
                            LoadAssetsFromMemory(subReader, reader.FullPath);
                            break;
                        case FileType.BundleFile:
                            LoadBundleFile(subReader, reader.FullPath);
                            break;
                        case FileType.WebFile:
                            LoadWebFile(subReader);
                            break;
                        case FileType.ResourceFile:
                            Logger.Verbose("Caching resource stream");
                            resourceFileReaders.TryAdd(file.fileName, subReader); //TODO
                            break;
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading web file {reader.FullPath}", e);
            }
            finally
            {
                reader.Dispose();
            }
        }

        private void LoadZipFile(FileReader reader)
        {
            Logger.Info("Loading " + reader.FileName);
            try
            {
                using (ZipArchive archive = new ZipArchive(reader.BaseStream, ZipArchiveMode.Read))
                {
                    // Base paths stay in the zip's own form, with '/': built with Path.Combine they got '\' and
                    // GetEntry found no part of a split file in a folder (ported from AssetStudioMod 3481960)
                    var splitFiles = new List<string>();
                    Logger.Verbose("Register all files before parsing the assets so that the external references can be found and find split files");
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (IsZipFolder(entry))
                        {
                            continue;
                        }
                        if (TryGetSplitBase(entry.FullName, out var basePath))
                        {
                            if (!splitFiles.Contains(basePath))
                            {
                                splitFiles.Add(basePath);
                                importFilesHash.TryAdd(Path.GetFileName(basePath), 0);
                            }
                        }
                        else
                        {
                            importFilesHash.TryAdd(entry.Name, 0);
                        }
                    }

                    Logger.Verbose("Merge split files and load the result");
                    foreach (var basePath in splitFiles)
                    {
                        try
                        {
                            var splitStream = new MemoryStream();
                            for (var i = 0; ; i++)
                            {
                                var entry = archive.GetEntry($"{basePath}.split{i}");
                                if (entry == null)
                                    break;
                                using (Stream entryStream = entry.Open())
                                {
                                    entryStream.CopyTo(splitStream);
                                }
                            }
                            splitStream.Position = 0;
                            var entryReader = new FileReader(ZipEntryPath(reader, basePath), splitStream);
                            entryReader = entryReader.PreProcessing(Game);
                            LoadZipEntry(entryReader, Path.GetFileName(basePath));
                        }
                        catch (Exception e)
                        {
                            Logger.Error($"Error while reading zip split file {basePath}", e);
                        }
                    }

                    Logger.Verbose("Load all entries");
                    Logger.Verbose($"Found {archive.Entries.Count} entries");
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        // The parts of a split file were loaded joined, above
                        if (IsZipFolder(entry) || TryGetSplitBase(entry.FullName, out _))
                        {
                            continue;
                        }
                        try
                        {
                            Logger.Verbose("Create a new stream to store the deflated stream in and keep the data for later extraction");
                            var streamReader = new MemoryStream();
                            using (Stream entryStream = entry.Open())
                            {
                                entryStream.CopyTo(streamReader);
                            }
                            streamReader.Position = 0;

                            var entryReader = new FileReader(ZipEntryPath(reader, entry.FullName), streamReader);
                            entryReader = entryReader.PreProcessing(Game);
                            LoadZipEntry(entryReader, entry.Name);
                        }
                        catch (Exception e)
                        {
                            Logger.Error($"Error while reading zip entry {entry.FullName}", e);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading zip file {reader.FileName}", e);
            }
            finally
            {
                reader.Dispose();
            }
        }

        // A resource file (.resS, .resource) in a zip has no file on disk to open later: its reader stays open for
        // the textures, sounds and videos that read from it. LoadFile closes resource files, and that happened before
        // they were cached, so every resource in a zip was lost (ported from AssetStudioMod 3481960).
        private void LoadZipEntry(FileReader entryReader, string name)
        {
            if (entryReader.FileType == FileType.ResourceFile)
            {
                Logger.Verbose("Caching resource file");
                entryReader.Position = 0;
                if (!resourceFileReaders.TryAdd(name, entryReader))
                {
                    entryReader.Dispose();
                }
                return;
            }
            LoadFile(entryReader, fromZip: true);
        }

        // Where a zip entry seems to be: inside a folder named like the zip, next to it
        private static string ZipEntryPath(FileReader zipReader, string entryPath) =>
            Path.Combine(Path.GetDirectoryName(zipReader.FullPath), zipReader.FileName, entryPath);

        private static bool IsZipFolder(ZipArchiveEntry entry) => string.IsNullOrEmpty(entry.Name);

        // "path/name.split0" -> "path/name"
        internal static bool TryGetSplitBase(string entryPath, out string basePath)
        {
            var match = splitPartRegex.Match(entryPath);
            basePath = match.Success ? match.Groups[1].Value : null;
            return match.Success;
        }

        private static readonly Regex splitPartRegex = new Regex(@"^(.+)\.split\d+$", RegexOptions.CultureInvariant);
        private void LoadBlockFile(FileReader reader)
        {
            Logger.Info("Loading " + reader.FullPath);
            try
            {
                using var stream = new OffsetStream(reader.BaseStream, 0);
                foreach (var offset in stream.GetOffsets(reader.FullPath))
                {
                    var name = offset.ToString("X8");
                    Logger.Info($"Loading Block {name}");

                    var dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), name);
                    var subReader = new FileReader(dummyPath, stream, true);
                    switch (subReader.FileType)
                    {
                        case FileType.ENCRFile:
                        case FileType.BundleFile:
                            LoadBundleFile(subReader, reader.FullPath, offset, false);
                            break;
                        case FileType.BlbFile:
                            LoadBlbFile(subReader, reader.FullPath, offset, false);
                            break;
                        case FileType.MhyFile:
                            LoadMhyFile(subReader, reader.FullPath, offset, false);
                            break;
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading block file {reader.FileName}", e);
            }
            finally
            {
                reader.Dispose();
            }
        }
        private void LoadBlkFile(FileReader reader)
        {
            Logger.Info("Loading " + reader.FullPath);
            try
            {
                using var stream = BlkUtils.Decrypt(reader, (Blk)Game);
                foreach (var offset in stream.GetOffsets(reader.FullPath))
                {
                    var name = offset.ToString("X8");
                    Logger.Info($"Loading Block {name}");

                    var dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), name);
                    var subReader = new FileReader(dummyPath, stream, true);
                    switch (subReader.FileType)
                    {
                        case FileType.BundleFile:
                            LoadBundleFile(subReader, reader.FullPath, offset, false);
                            break;
                        case FileType.MhyFile:
                            LoadMhyFile(subReader, reader.FullPath, offset, false);
                            break;
                    }
                }
            }
            catch (InvalidCastException)
            {
                Logger.Error($"Game type mismatch, Expected {nameof(Blk)} but got {Game.Name} ({Game.GetType().Name}) !!");
            }
            catch (Exception e)
            {
                Logger.Error($"Error while reading blk file {reader.FileName}", e);
            }
            finally
            {
                reader.Dispose();
            }
        }
        private void LoadMhyFile(FileReader reader, string originalPath = null, long originalOffset = 0, bool log = true)
        {
            if (log)
            {
                Logger.Info("Loading " + reader.FullPath);
            }
            try
            {
                var mhyFile = new MhyFile(reader, (Mhy)Game);
                Logger.Verbose($"mhy total size: {mhyFile.m_Header.size:X8}");
                foreach (var file in mhyFile.fileList)
                {
                    var dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), file.fileName);
                    var cabReader = new FileReader(dummyPath, file.stream);
                    if (cabReader.FileType == FileType.AssetsFile)
                    {
                        LoadAssetsFromMemory(cabReader, originalPath ?? reader.FullPath, mhyFile.m_Header.unityRevision, originalOffset);
                    }
                    else
                    {
                        Logger.Verbose("Caching resource stream");
                        resourceFileReaders.TryAdd(file.fileName, cabReader); //TODO
                    }
                }
            }
            catch (InvalidCastException)
            {
                Logger.Error($"Game type mismatch, Expected {nameof(Mhy)} but got {Game.Name} ({Game.GetType().Name}) !!");
            }
            catch (Exception e)
            {
                var str = $"Error while reading mhy file {reader.FullPath}";
                if (originalPath != null)
                {
                    str += $" from {Path.GetFileName(originalPath)}";
                }
                Logger.Error(str, e);
            }
            finally
            {
                reader.Dispose();
            }
        }

        private void LoadBlbFile(FileReader reader, string originalPath = null, long originalOffset = 0, bool log = true)
        {
            if (log)
            {
                Logger.Info("Loading " + reader.FullPath);
            }
            try
            {
                var blbFile = new BlbFile(reader, reader.FullPath);
                foreach (var file in blbFile.fileList)
                {
                    var dummyPath = Path.Combine(Path.GetDirectoryName(reader.FullPath), file.fileName);
                    var cabReader = new FileReader(dummyPath, file.stream);
                    if (cabReader.FileType == FileType.AssetsFile)
                    {
                        LoadAssetsFromMemory(cabReader, originalPath ?? reader.FullPath, blbFile.m_Header.unityRevision, originalOffset);
                    }
                    else
                    {
                        Logger.Verbose("Caching resource stream");
                        resourceFileReaders.TryAdd(file.fileName, cabReader); //TODO
                    }
                }
            }
            catch (Exception e)
            {
                var str = $"Error while reading Blb file {reader.FullPath}";
                if (originalPath != null)
                {
                    str += $" from {Path.GetFileName(originalPath)}";
                }
                Logger.Error(str, e);
            }
            finally
            {
                reader.Dispose();
            }
        }

        // Lock for version prompting - ensures only one thread prompts user
        private readonly object versionPromptLock = new object();
        private bool versionPrompted = false;

        public void CheckStrippedVersion(SerializedFile assetsFile)
        {
            if (assetsFile.IsVersionStripped && string.IsNullOrEmpty(SpecifyUnityVersion))
            {
                // Priority 1 & 3: Use detected folder version or DefaultVersion as fallback
                string version;
                lock (versionDetectionLock)
                {
                    // Nothing seen while loading so far: look near the loaded files once
                    if (string.IsNullOrEmpty(detectedFolderVersion))
                    {
                        detectedFolderVersion = FindUnityVersionNearLoad();
                    }
                    version = detectedFolderVersion;
                }

                if (!string.IsNullOrEmpty(version))
                {
                    Logger.Info($"Using detected Unity version for {assetsFile.fileName}: {version}");
                    assetsFile.SetVersion(version);
                    return;
                }
                else if (!string.IsNullOrEmpty(DefaultVersion))
                {
                    Logger.Info($"Using default Unity version for {assetsFile.fileName}: {DefaultVersion}");
                    assetsFile.SetVersion(DefaultVersion);
                    return;
                }

                // Try to prompt user for version if event is subscribed (thread-safe)
                if (OnVersionPrompt != null)
                {
                    lock (versionPromptLock)
                    {
                        // Check again if another thread already got the version
                        if (!string.IsNullOrEmpty(SpecifyUnityVersion))
                        {
                            assetsFile.SetVersion(SpecifyUnityVersion);
                            return;
                        }

                        // Only prompt once
                        if (!versionPrompted)
                        {
                            versionPrompted = true;
                            var eventArgs = new VersionPromptEventArgs
                            {
                                FileName = assetsFile.fileName
                            };
                            OnVersionPrompt(this, eventArgs);

                            if (!eventArgs.Cancelled && !string.IsNullOrEmpty(eventArgs.UserProvidedVersion))
                            {
                                SpecifyUnityVersion = eventArgs.UserProvidedVersion;
                                assetsFile.SetVersion(eventArgs.UserProvidedVersion);
                                return;
                            }
                        }
                        else if (!string.IsNullOrEmpty(SpecifyUnityVersion))
                        {
                            assetsFile.SetVersion(SpecifyUnityVersion);
                            return;
                        }
                    }
                }

                throw new Exception("The Unity version has been stripped from this file and none was found near it (globalgamemanagers, data.unity3d). " +
                    "Set it with --unity_version (CLI) or Options > Specify Unity version (GUI); the game's UnityPlayer.dll / libunity.so file version is the one to use.");
            }
            if (!string.IsNullOrEmpty(SpecifyUnityVersion))
            {
                assetsFile.SetVersion(SpecifyUnityVersion);
            }
        }

        public void Clear()
        {
            Logger.Verbose("Cleaning up...");

            foreach (var assetsFile in assetsFileList)
            {
                assetsFile.Objects.Clear();
                assetsFile.reader.Close();
            }
            assetsFileList.Clear();

            foreach (var resourceFileReader in resourceFileReaders)
            {
                resourceFileReader.Value.Close();
            }
            resourceFileReaders.Clear();
            sharedSubTrees.Clear();

            assetsFileIndexCache.Clear();

            // Reset parallel loading state
            versionPrompted = false;
            detectedFolderVersion = null;
            // folderVersionCache stays: the same folders keep the same version
            importOrder.Clear();
            nextImportOrder = 0;
            lock (assetsFileListLock)
            {
                assetsFileIndexByName.Clear();
            }

            tokenSource.Dispose();
            tokenSource = new CancellationTokenSource();

            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        private void ReadAssets()
        {
            Logger.Info("Read assets...");

            var progressCount = assetsFileList.Sum(x => x.m_Objects.Count);
            int i = 0;
            Progress.Reset();
            foreach (var assetsFile in assetsFileList)
            {
                foreach (var objectInfo in assetsFile.m_Objects)
                {
                    if (tokenSource.IsCancellationRequested)
                    {
                        Logger.Info("Reading assets has been cancelled !!");
                        return;
                    }
                    var objectReader = new ObjectReader(assetsFile.reader, assetsFile, objectInfo, Game);

                    try
                    {
                        Object obj = objectReader.type switch
                        {
                            ClassIDType.Animation when ClassIDType.Animation.CanParse() => new Animation(objectReader),
                            ClassIDType.AnimationClip when ClassIDType.AnimationClip.CanParse() => new AnimationClip(objectReader),
                            ClassIDType.Animator when ClassIDType.Animator.CanParse() => new Animator(objectReader),
                            ClassIDType.AnimatorController when ClassIDType.AnimatorController.CanParse() => new AnimatorController(objectReader),
                            ClassIDType.AnimatorOverrideController when ClassIDType.AnimatorOverrideController.CanParse() => new AnimatorOverrideController(objectReader),
                            ClassIDType.AssetBundle when ClassIDType.AssetBundle.CanParse() => new AssetBundle(objectReader),
                            ClassIDType.AudioClip when ClassIDType.AudioClip.CanParse() => new AudioClip(objectReader),
                            ClassIDType.Avatar when ClassIDType.Avatar.CanParse() => new Avatar(objectReader),
                            ClassIDType.Font when ClassIDType.Font.CanParse() => new Font(objectReader),
                            ClassIDType.GameObject when ClassIDType.GameObject.CanParse() => new GameObject(objectReader),
                            ClassIDType.IndexObject when ClassIDType.IndexObject.CanParse() => new IndexObject(objectReader),
                            ClassIDType.Material when ClassIDType.Material.CanParse() => new Material(objectReader),
                            ClassIDType.Mesh when ClassIDType.Mesh.CanParse() => new Mesh(objectReader),
                            ClassIDType.MeshFilter when ClassIDType.MeshFilter.CanParse() => new MeshFilter(objectReader),
                            ClassIDType.MeshRenderer when ClassIDType.MeshRenderer.CanParse() => MeshRenderer.Read(objectReader),
                            ClassIDType.MiHoYoBinData when ClassIDType.MiHoYoBinData.CanParse() => new MiHoYoBinData(objectReader),
                            ClassIDType.MonoBehaviour when ClassIDType.MonoBehaviour.CanParse() => new MonoBehaviour(objectReader),
                            ClassIDType.MonoScript when ClassIDType.MonoScript.CanParse() => new MonoScript(objectReader),
                            ClassIDType.MovieTexture when ClassIDType.MovieTexture.CanParse() => new MovieTexture(objectReader),
                            ClassIDType.PlayerSettings when ClassIDType.PlayerSettings.CanParse() => new PlayerSettings(objectReader),
                            ClassIDType.RectTransform when ClassIDType.RectTransform.CanParse() => new RectTransform(objectReader),
                            ClassIDType.Shader when ClassIDType.Shader.CanParse() => new Shader(objectReader),
                            ClassIDType.SkinnedMeshRenderer when ClassIDType.SkinnedMeshRenderer.CanParse() => SkinnedMeshRenderer.Read(objectReader),
                            ClassIDType.Sprite when ClassIDType.Sprite.CanParse() => new Sprite(objectReader),
                            ClassIDType.SpriteAtlas when ClassIDType.SpriteAtlas.CanParse() => new SpriteAtlas(objectReader),
                            ClassIDType.TextAsset when ClassIDType.TextAsset.CanParse() => new TextAsset(objectReader),
                            ClassIDType.Texture2D when ClassIDType.Texture2D.CanParse() => new Texture2D(objectReader),
                            ClassIDType.Texture2DArray when ClassIDType.Texture2DArray.CanParse() => new Texture2DArray(objectReader),
                            ClassIDType.Transform when ClassIDType.Transform.CanParse() => new Transform(objectReader),
                            ClassIDType.VideoClip when ClassIDType.VideoClip.CanParse() => new VideoClip(objectReader),
                            ClassIDType.ResourceManager when ClassIDType.ResourceManager.CanParse() => new ResourceManager(objectReader),
                            _ => new Object(objectReader),
                        };
                        assetsFile.AddObject(obj);
                    }
                    catch (Exception e)
                    {
                        var sb = new StringBuilder();
                        sb.AppendLine("Unable to load object")
                            .AppendLine($"Assets {assetsFile.fileName}")
                            .AppendLine($"Path {assetsFile.originalPath}")
                            .AppendLine($"Type {objectReader.type}")
                            .AppendLine($"PathID {objectInfo.m_PathID}")
                            .Append(e);
                        Logger.Error(sb.ToString());
                    }

                    Progress.Report(++i, progressCount);
                }
            }
        }

        private void ProcessAssets()
        {
            Logger.Info("Process Assets...");

            foreach (var assetsFile in assetsFileList)
            {
                foreach (var obj in assetsFile.Objects)
                {
                    if (tokenSource.IsCancellationRequested)
                    {
                        Logger.Info("Processing assets has been cancelled !!");
                        return;
                    }
                    if (obj is GameObject m_GameObject)
                    {
                        Logger.Verbose($"GameObject with {m_GameObject.m_PathID} in file {m_GameObject.assetsFile.fileName} has {m_GameObject.m_Components.Count} components, Attempting to fetch them...");
                        foreach (var pptr in m_GameObject.m_Components)
                        {
                            if (pptr.TryGet(out var m_Component))
                            {
                                switch (m_Component)
                                {
                                    case Transform m_Transform:
                                        Logger.Verbose($"Fetched Transform component with {m_Transform.m_PathID} in file {m_Transform.assetsFile.fileName}, assigning to GameObject components...");
                                        m_GameObject.m_Transform = m_Transform;
                                        break;
                                    case MeshRenderer m_MeshRenderer:
                                        Logger.Verbose($"Fetched MeshRenderer component with {m_MeshRenderer.m_PathID} in file {m_MeshRenderer.assetsFile.fileName}, assigning to GameObject components...");
                                        m_GameObject.m_MeshRenderer = m_MeshRenderer;
                                        break;
                                    case MeshFilter m_MeshFilter:
                                        Logger.Verbose($"Fetched MeshFilter component with {m_MeshFilter.m_PathID} in file {m_MeshFilter.assetsFile.fileName}, assigning to GameObject components...");
                                        m_GameObject.m_MeshFilter = m_MeshFilter;
                                        break;
                                    case SkinnedMeshRenderer m_SkinnedMeshRenderer:
                                        Logger.Verbose($"Fetched SkinnedMeshRenderer component with {m_SkinnedMeshRenderer.m_PathID} in file {m_SkinnedMeshRenderer.assetsFile.fileName}, assigning to GameObject components...");
                                        m_GameObject.m_SkinnedMeshRenderer = m_SkinnedMeshRenderer;
                                        break;
                                    case Animator m_Animator:
                                        Logger.Verbose($"Fetched Animator component with {m_Animator.m_PathID} in file {m_Animator.assetsFile.fileName}, assigning to GameObject components...");
                                        m_GameObject.m_Animator = m_Animator;
                                        break;
                                    case Animation m_Animation:
                                        Logger.Verbose($"Fetched Animation component with {m_Animation.m_PathID} in file {m_Animation.assetsFile.fileName}, assigning to GameObject components...");
                                        m_GameObject.m_Animation = m_Animation;
                                        break;
                                }
                            }
                        }
                    }
                    else if (obj is SpriteAtlas m_SpriteAtlas)
                    {
                        LinkPackedSprites(m_SpriteAtlas);
                    }
                }
            }
        }

        // Points each sprite the atlas packs at the atlas, when the sprite names none, a variant, or an atlas that is
        // not loaded. A missing atlas used to throw here and end the whole load (ported from AssetStudioMod 45bf925 and
        // d52f192): the atlas that packs the sprite holds its render data, so it is the one to use.
        internal static void LinkPackedSprites(SpriteAtlas m_SpriteAtlas)
        {
            if (m_SpriteAtlas.m_RenderDataMap.Count == 0)
            {
                return;
            }
            Logger.Verbose($"SpriteAtlas with {m_SpriteAtlas.m_PathID} in file {m_SpriteAtlas.assetsFile.fileName} has {m_SpriteAtlas.m_PackedSprites.Count} packed sprites, Attempting to fetch them...");
            foreach (var m_PackedSprite in m_SpriteAtlas.m_PackedSprites)
            {
                if (!m_PackedSprite.TryGet(out var m_Sprite))
                {
                    continue;
                }
                if (m_Sprite.m_SpriteAtlas.IsNull)
                {
                    Logger.Verbose($"Fetched Sprite with {m_Sprite.m_PathID} in file {m_Sprite.assetsFile.fileName}, assigning to parent SpriteAtlas...");
                    m_Sprite.m_SpriteAtlas.Set(m_SpriteAtlas);
                }
                else if (m_Sprite.m_SpriteAtlas.TryGet(out var m_SpriteAtlasOld))
                {
                    if (m_SpriteAtlasOld.m_IsVariant)
                    {
                        Logger.Verbose($"Fetched Sprite with {m_Sprite.m_PathID} in file {m_Sprite.assetsFile.fileName} has a variant of the original SpriteAtlas, assigning it to the parent SpriteAtlas instead...");
                        m_Sprite.m_SpriteAtlas.Set(m_SpriteAtlas);
                    }
                }
                else
                {
                    Logger.Debug($"Sprite \"{m_Sprite.m_Name}\": its SpriteAtlas (PathID {m_Sprite.m_SpriteAtlas.m_PathID}) is not loaded, using the atlas that packs it (PathID {m_SpriteAtlas.m_PathID})");
                    m_Sprite.m_SpriteAtlas.Set(m_SpriteAtlas);
                }
            }
        }
    }
}
