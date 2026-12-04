using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AssetStudio
{
    public class SerializedFile
    {
        public AssetsManager assetsManager;
        public FileReader reader;
        public Game game;
        public long offset = 0;
        public string fullName;
        public string originalPath;
        public string fileName;
        public int[] version = { 0, 0, 0, 0 };
        public BuildType buildType;
        public List<Object> Objects;
        public Dictionary<long, Object> ObjectsDic;

        public SerializedFileHeader header;
        private byte m_FileEndianess;
        public string unityVersion = "2.5.0f5";
        public BuildTarget m_TargetPlatform = BuildTarget.UnknownPlatform;
        private bool m_EnableTypeTree = true;
        public List<SerializedType> m_Types;
        public int bigIDEnabled = 0;
        public List<ObjectInfo> m_Objects;
        private List<LocalSerializedObjectIdentifier> m_ScriptTypes;
        public List<FileIdentifier> m_Externals;
        public List<SerializedType> m_RefTypes;
        public string userInformation;

        // Format 23 and up: types whose tree is stored outside the file (size 0), by the tree's hash
        private readonly Dictionary<string, List<SerializedType>> externalTypeTrees = new Dictionary<string, List<SerializedType>>(StringComparer.OrdinalIgnoreCase);
        // Format 26 and up: the sub-trees that type trees share, by hash. Null for one stored outside the file.
        private readonly Dictionary<string, TypeTreeInfo> sharedSubTrees = new Dictionary<string, TypeTreeInfo>(StringComparer.OrdinalIgnoreCase);
        private bool typeTreesPending;

        // A type tree's nodes and, from format 26, the hashes of the shared sub-trees its nodes stand for
        internal sealed class TypeTreeInfo
        {
            public List<TypeTreeNode> Nodes;
            public List<string> SubTreeHashes;
        }

        // Sub-trees with their own shared nodes spliced in, by hash
        private readonly Dictionary<string, List<TypeTreeNode>> resolvedSubTrees = new Dictionary<string, List<TypeTreeNode>>(StringComparer.OrdinalIgnoreCase);

        // A node with this type flag stands for a shared sub-tree: m_RefTypeHash is an index into the tree's sub-tree hashes
        internal const int SharedSubTreeFlag = 0x20;

        /// <summary>
        /// Some type trees are not in this file yet: they are stored outside it, or use a shared sub-tree that is.
        /// <see cref="ResolveTypeTrees"/> looks for them once every file is loaded.
        /// </summary>
        public bool HasPendingTypeTrees => typeTreesPending;

        /// <summary>
        /// Indicates if this file was originally loaded without version info (stripped).
        /// This is set once during initial load and won't change even if SetVersion is called later.
        /// Used to determine if the file's object info may be incorrect (from a stripped standalone CAB).
        /// </summary>
        public bool WasOriginallyStripped { get; private set; } = false;

        /// <summary>
        /// Indicates if this file was loaded from a bundle/archive (MemoryStream) rather than directly from disk (FileStream).
        /// Files from bundles typically have correct object data, while standalone CAB files may be stripped/incomplete.
        /// </summary>
        public bool IsFromBundle { get; set; } = false;

        public SerializedFile(FileReader reader, AssetsManager assetsManager)
        {
            this.assetsManager = assetsManager;
            this.reader = reader;
            game = assetsManager.Game;
            fullName = reader.FullPath;
            fileName = reader.FileName;

            // ReadHeader
            header = new SerializedFileHeader();
            header.m_MetadataSize = reader.ReadUInt32();
            header.m_FileSize = reader.ReadUInt32();
            header.m_Version = (SerializedFileFormatVersion)reader.ReadUInt32();
            header.m_DataOffset = reader.ReadUInt32();

            if (header.m_Version >= SerializedFileFormatVersion.Unknown_9)
            {
                header.m_Endianess = reader.ReadByte();
                header.m_Reserved = reader.ReadBytes(3);
                m_FileEndianess = header.m_Endianess;
            }
            else
            {
                reader.Position = header.m_FileSize - header.m_MetadataSize;
                m_FileEndianess = reader.ReadByte();
            }

            if (header.m_Version >= SerializedFileFormatVersion.LargeFilesSupport)
            {
                header.m_MetadataSize = reader.ReadUInt32();
                header.m_FileSize = reader.ReadInt64();
                header.m_DataOffset = reader.ReadInt64();
                reader.ReadInt64(); // unknown

            }

            Logger.Verbose($"File {fileName} Info: {header}");

            if (header.m_Version > SerializedFileFormatVersion.Latest)
            {
                Logger.Warning($"{fileName}: serialized file format {(int)header.m_Version} is newer than the newest this reader knows ({(int)SerializedFileFormatVersion.Latest}). Reading it as {(int)SerializedFileFormatVersion.Latest}.");
            }

            // ReadMetadata
            if (m_FileEndianess == 0)
            {
                reader.Endian = EndianType.LittleEndian;
                Logger.Verbose($"Endianness {reader.Endian}");
            }
            if (header.m_Version >= SerializedFileFormatVersion.Unknown_7)
            {
                unityVersion = reader.ReadStringToNull();
                Logger.Verbose($"Unity version {unityVersion}");
                if (unityVersion != strippedVersion && !TryParseVersion(unityVersion, out _, out _))
                {
                    // An obfuscated version: read the file as a stripped one, so the version is
                    // detected from the folder, taken from --unity_version or asked for
                    Logger.Warning($"Unity version \"{unityVersion}\" of {reader.FileName} does not parse: reading it as a stripped version");
                    unityVersion = strippedVersion;
                }
                // Track if the file was originally stripped
                WasOriginallyStripped = (unityVersion == strippedVersion);
                SetVersion(unityVersion);
            }
            if (header.m_Version >= SerializedFileFormatVersion.Unknown_8)
            {
                m_TargetPlatform = (BuildTarget)reader.ReadInt32();
                if (!Enum.IsDefined(typeof(BuildTarget), m_TargetPlatform))
                {
                    Logger.Verbose($"Parsed target format {m_TargetPlatform} doesn't match any of supported formats, defaulting to {BuildTarget.UnknownPlatform}");
                    m_TargetPlatform = BuildTarget.UnknownPlatform;
                }
                else if (m_TargetPlatform == BuildTarget.NoTarget && game.Type.IsMhyGroup())
                {
                    Logger.Verbose($"Selected game {game.Name} is a mhy game, forcing target format {BuildTarget.StandaloneWindows64}");
                    m_TargetPlatform = BuildTarget.StandaloneWindows64;
                }
                Logger.Verbose($"Target format {m_TargetPlatform}");
            }
            if (header.m_Version >= SerializedFileFormatVersion.HasTypeTreeHashes)
            {
                m_EnableTypeTree = reader.ReadBoolean();
            }

            // Read Types
            int typeCount = reader.ReadInt32();
            m_Types = new List<SerializedType>();
            Logger.Verbose($"Found {typeCount} serialized types");
            for (int i = 0; i < typeCount; i++)
            {
                m_Types.Add(ReadSerializedType(false));
            }

            if (header.m_Version >= SerializedFileFormatVersion.Unknown_7 && header.m_Version < SerializedFileFormatVersion.Unknown_14)
            {
                bigIDEnabled = reader.ReadInt32();
            }

            // Read Objects
            int objectCount = reader.ReadInt32();
            m_Objects = new List<ObjectInfo>();
            Objects = new List<Object>();
            ObjectsDic = new Dictionary<long, Object>();
            Logger.Verbose($"Found {objectCount} objects");
            for (int i = 0; i < objectCount; i++)
            {
                var objectInfo = new ObjectInfo();
                if (bigIDEnabled != 0)
                {
                    objectInfo.m_PathID = reader.ReadInt64();
                }
                else if (header.m_Version < SerializedFileFormatVersion.Unknown_14)
                {
                    objectInfo.m_PathID = reader.ReadInt32();
                }
                else
                {
                    reader.AlignStream();
                    objectInfo.m_PathID = reader.ReadInt64();
                }

                if (header.m_Version >= SerializedFileFormatVersion.LargeFilesSupport)
                    objectInfo.byteStart = reader.ReadInt64();
                else
                    objectInfo.byteStart = reader.ReadUInt32();

                objectInfo.byteStart += header.m_DataOffset;
                objectInfo.byteSize = reader.ReadUInt32();
                objectInfo.typeID = reader.ReadInt32();
                if (header.m_Version < SerializedFileFormatVersion.RefactoredClassId)
                {
                    objectInfo.classID = reader.ReadUInt16();
                    objectInfo.serializedType = m_Types.Find(x => x.classID == objectInfo.typeID);
                }
                else
                {
                    var type = m_Types[objectInfo.typeID];
                    objectInfo.serializedType = type;
                    objectInfo.classID = type.classID;
                }
                if (header.m_Version < SerializedFileFormatVersion.HasScriptTypeIndex)
                {
                    objectInfo.isDestroyed = reader.ReadUInt16();
                }
                if (header.m_Version >= SerializedFileFormatVersion.HasScriptTypeIndex && header.m_Version < SerializedFileFormatVersion.RefactorTypeData)
                {
                    var m_ScriptTypeIndex = reader.ReadInt16();
                    if (objectInfo.serializedType != null)
                        objectInfo.serializedType.m_ScriptTypeIndex = m_ScriptTypeIndex;
                }
                if (header.m_Version == SerializedFileFormatVersion.SupportsStrippedObject || header.m_Version == SerializedFileFormatVersion.RefactoredClassId)
                {
                    objectInfo.stripped = reader.ReadByte();
                }
                Logger.Verbose($"Object Info: {objectInfo}");
                m_Objects.Add(objectInfo);
            }

            if (header.m_Version >= SerializedFileFormatVersion.HasScriptTypeIndex)
            {
                int scriptCount = reader.ReadInt32();
                Logger.Verbose($"Found {scriptCount} scripts");
                m_ScriptTypes = new List<LocalSerializedObjectIdentifier>();
                for (int i = 0; i < scriptCount; i++)
                {
                    var m_ScriptType = new LocalSerializedObjectIdentifier();
                    m_ScriptType.localSerializedFileIndex = reader.ReadInt32();
                    if (header.m_Version < SerializedFileFormatVersion.Unknown_14)
                    {
                        m_ScriptType.localIdentifierInFile = reader.ReadInt32();
                    }
                    else
                    {
                        reader.AlignStream();
                        m_ScriptType.localIdentifierInFile = reader.ReadInt64();
                    }
                    Logger.Verbose($"Script Info: {m_ScriptType}");
                    m_ScriptTypes.Add(m_ScriptType);
                }
            }

            int externalsCount = reader.ReadInt32();
            m_Externals = new List<FileIdentifier>();
            Logger.Verbose($"Found {externalsCount} externals");
            for (int i = 0; i < externalsCount; i++)
            {
                var m_External = new FileIdentifier();
                if (header.m_Version >= SerializedFileFormatVersion.Unknown_6)
                {
                    var tempEmpty = reader.ReadStringToNull();
                }
                if (header.m_Version >= SerializedFileFormatVersion.Unknown_5)
                {
                    m_External.guid = new Guid(reader.ReadBytes(16));
                    m_External.type = reader.ReadInt32();
                }
                m_External.pathName = reader.ReadStringToNull();
                m_External.fileName = Path.GetFileName(m_External.pathName);
                Logger.Verbose($"External Info: {m_External}");
                m_Externals.Add(m_External);
            }

            if (header.m_Version >= SerializedFileFormatVersion.SupportsRefObject)
            {
                int refTypesCount = reader.ReadInt32();
                m_RefTypes = new List<SerializedType>();
                Logger.Verbose($"Found {refTypesCount} reference types");
                for (int i = 0; i < refTypesCount; i++)
                {
                    m_RefTypes.Add(ReadSerializedType(true));
                }
            }

            if (header.m_Version >= SerializedFileFormatVersion.SharedSubTreeSupport)
            {
                var subTreeCount = reader.ReadUInt32();
                Logger.Verbose($"Found {subTreeCount} shared sub-trees");
                for (uint i = 0; i < subTreeCount; i++)
                {
                    var hash = Convert.ToHexString(reader.ReadBytes(16));
                    var size = reader.ReadUInt32();
                    TypeTreeInfo info = null;
                    if (size != 0)
                    {
                        var tree = new TypeTree { m_Nodes = new List<TypeTreeNode>() };
                        var subTreeHashes = ReadTypeTreeInfo(reader, size, tree);
                        info = new TypeTreeInfo { Nodes = tree.m_Nodes, SubTreeHashes = subTreeHashes };
                        assetsManager?.sharedSubTrees.TryAdd(hash, info);
                    }
                    sharedSubTrees[hash] = info;
                }
            }
            if (m_EnableTypeTree && header.m_Version >= SerializedFileFormatVersion.ExtractedTypeTreeSupport)
            {
                typeTreesPending = !ResolveSubTrees() || externalTypeTrees.Count > 0;
            }

            if (header.m_Version >= SerializedFileFormatVersion.Unknown_5)
            {
                userInformation = reader.ReadStringToNull();
            }

            //reader.AlignStream(16);
        }

        public void SetVersion(string stringVersion)
        {
            if (stringVersion != strippedVersion)
            {
                if (!TryParseVersion(stringVersion, out var parsedVersion, out var parsedBuildType))
                {
                    throw new FormatException($"Unity version \"{stringVersion}\" does not parse");
                }
                unityVersion = stringVersion;
                buildType = parsedBuildType;
                version = parsedVersion;
            }
        }

        /// <summary>
        /// Parses a Unity version such as "2020.1.0f1" or "6000.0.58f2": three numbers, then a build type letter.
        /// </summary>
        public static bool TryParseVersion(string stringVersion, out int[] version, out BuildType buildType)
        {
            version = null;
            buildType = null;
            if (string.IsNullOrEmpty(stringVersion) || !Regex.IsMatch(stringVersion, @"^\d+\.\d+\.\d+"))
            {
                return false;
            }
            // Extract build type (e.g., 'f' from "2020.1.0f1" or "6000.0.58f2")
            var buildSplit = Regex.Replace(stringVersion, @"\d", "").Split(new[] { "." }, StringSplitOptions.RemoveEmptyEntries);
            if (buildSplit.Length == 0)
            {
                return false;
            }
            // Parse version components (e.g., [2020, 1, 0, 1] or [6000, 0, 58, 2])
            // Supports Unity 2.x through Unity 6 (6000.x) and beyond
            var versionSplit = Regex.Replace(stringVersion, @"\D", ".").Split(new[] { "." }, StringSplitOptions.RemoveEmptyEntries);
            var parsed = new int[versionSplit.Length];
            for (int i = 0; i < versionSplit.Length; i++)
            {
                if (!int.TryParse(versionSplit[i], out parsed[i]))
                {
                    return false;
                }
            }
            version = parsed;
            buildType = new BuildType(buildSplit[0]);
            return true;
        }

        private SerializedType ReadSerializedType(bool isRefType)
        {
            Logger.Verbose($"Attempting to parse serialized" + (isRefType ? " reference" : " ") + "type");
            var type = new SerializedType();

            type.classID = reader.ReadInt32();

            if (game.Type.IsGIGroup() && BitConverter.ToBoolean(header.m_Reserved))
            {
                Logger.Verbose($"Encoded class ID {type.classID}, decoding...");
                type.classID = DecodeClassID(type.classID);
            }

            if (header.m_Version >= SerializedFileFormatVersion.RefactoredClassId)
            {
                type.m_IsStrippedType = reader.ReadBoolean();
            }

            if (header.m_Version >= SerializedFileFormatVersion.RefactorTypeData)
            {
                type.m_ScriptTypeIndex = reader.ReadInt16();
            }

            if (header.m_Version >= SerializedFileFormatVersion.HasTypeTreeHashes)
            {
                if (isRefType && type.m_ScriptTypeIndex >= 0)
                {
                    type.m_ScriptID = reader.ReadBytes(16);
                }
                else if ((header.m_Version < SerializedFileFormatVersion.RefactoredClassId && type.classID < 0) || (header.m_Version >= SerializedFileFormatVersion.RefactoredClassId && type.classID == 114))
                {
                    type.m_ScriptID = reader.ReadBytes(16);
                }
                type.m_OldTypeHash = reader.ReadBytes(16);
            }

            if (m_EnableTypeTree)
            {
                Logger.Verbose($"File has type tree enabled !!");
                type.m_Type = new TypeTree();
                type.m_Type.m_Nodes = new List<TypeTreeNode>();
                if (header.m_Version >= SerializedFileFormatVersion.ExtractedTypeTreeSupport)
                {
                    // The tree's hash (XXH3) and size, then the tree itself; size 0 when it is stored outside the file
                    var hash = Convert.ToHexString(reader.ReadBytes(16));
                    var size = reader.ReadUInt32();
                    if (size == 0)
                    {
                        Logger.Verbose($"Type tree {hash} is stored outside the file");
                        type.m_Type = null;
                        if (!externalTypeTrees.TryGetValue(hash, out var waiting))
                        {
                            externalTypeTrees[hash] = waiting = new List<SerializedType>();
                        }
                        waiting.Add(type);
                    }
                    else
                    {
                        type.m_SubTreeHashes = ReadTypeTreeInfo(reader, size, type.m_Type);
                    }
                }
                else if (header.m_Version >= SerializedFileFormatVersion.Unknown_12 || header.m_Version == SerializedFileFormatVersion.Unknown_10)
                {
                    TypeTreeBlobRead(type.m_Type);
                }
                else
                {
                    ReadTypeTree(type.m_Type);
                }
                if (header.m_Version >= SerializedFileFormatVersion.StoresTypeDependencies)
                {
                    if (isRefType)
                    {
                        type.m_KlassName = reader.ReadStringToNull();
                        type.m_NameSpace = reader.ReadStringToNull();
                        type.m_AsmName = reader.ReadStringToNull();
                    }
                    else
                    {
                        type.m_TypeDependencies = reader.ReadInt32Array();
                    }
                }
            }

            Logger.Verbose($"Serialized type info: {type}");
            return type;
        }

        private void ReadTypeTree(TypeTree m_Type, int level = 0)
        {
            Logger.Verbose($"Attempting to parse type tree...");
            var typeTreeNode = new TypeTreeNode();
            m_Type.m_Nodes.Add(typeTreeNode);
            typeTreeNode.m_Level = level;
            typeTreeNode.m_Type = reader.ReadStringToNull();
            typeTreeNode.m_Name = reader.ReadStringToNull();
            typeTreeNode.m_ByteSize = reader.ReadInt32();
            if (header.m_Version == SerializedFileFormatVersion.Unknown_2)
            {
                var variableCount = reader.ReadInt32();
            }
            if (header.m_Version != SerializedFileFormatVersion.Unknown_3)
            {
                typeTreeNode.m_Index = reader.ReadInt32();
            }
            typeTreeNode.m_TypeFlags = reader.ReadInt32();
            typeTreeNode.m_Version = reader.ReadInt32();
            if (header.m_Version != SerializedFileFormatVersion.Unknown_3)
            {
                typeTreeNode.m_MetaFlag = reader.ReadInt32();
            }

            int childrenCount = reader.ReadInt32();
            for (int i = 0; i < childrenCount; i++)
            {
                ReadTypeTree(m_Type, level + 1);
            }

            Logger.Verbose($"Type Tree Info: {m_Type}");
        }

        // Format 23 and up: a type tree is "mhtt", the tree's own format version, the node blob, and the hashes of the
        // shared sub-trees its nodes stand for. Format 26 always has that list (AssetStudioMod, UnityPy). For 23 to 25
        // the two disagree (UnityPy reads it, AssetStudioMod does not), so it is read only when the size leaves room for
        // exactly one. The size, when known, is the whole record: a reader that ends anywhere else stops at the size.
        private List<string> ReadTypeTreeInfo(EndianBinaryReader r, long size, TypeTree tree)
        {
            var start = r.Position;
            var end = start + size;
            var magic = Encoding.ASCII.GetString(r.ReadBytes(4));
            if (magic != "mhtt" && magic != "tthm")
            {
                Logger.Warning($"{fileName}: a type tree starts with \"{magic}\", not \"mhtt\"");
            }
            var treeVersion = r.ReadInt32();
            if (header.m_Version < SerializedFileFormatVersion.IndependentTypeTreeVersion && treeVersion != (int)header.m_Version)
            {
                Logger.Verbose($"{fileName}: type tree version {treeVersion} differs from the file's format {(int)header.m_Version}");
            }
            TypeTreeBlobRead(tree, r);

            List<string> subTreeHashes = null;
            var left = end - r.Position;
            var readList = header.m_Version >= SerializedFileFormatVersion.SharedSubTreeSupport;
            if (!readList && left >= 4)
            {
                var pos = r.Position;
                var count = r.ReadUInt32();
                r.Position = pos;
                readList = left == 4 + 16L * count;
            }
            if (readList)
            {
                var count = r.ReadUInt32();
                subTreeHashes = new List<string>();
                for (uint i = 0; i < count; i++)
                {
                    subTreeHashes.Add(Convert.ToHexString(r.ReadBytes(16)));
                }
            }
            if (r.Position != end)
            {
                Logger.Warning($"{fileName}: a type tree took {r.Position - start} bytes but its size is {size}");
                r.Position = end;
            }
            return subTreeHashes;
        }

        // Splices each shared sub-tree into the trees that use it. With final set, a tree whose sub-tree cannot be
        // found is dropped (its objects then read as if the file had no type trees); otherwise it waits.
        // Returns false while a sub-tree is still missing.
        private bool ResolveSubTrees(bool final = false)
        {
            var complete = true;
            foreach (var type in m_RefTypes == null ? m_Types : m_Types.Concat(m_RefTypes))
            {
                if (type.m_Type == null || !type.m_Type.m_Nodes.Any(x => (x.m_TypeFlags & SharedSubTreeFlag) != 0))
                {
                    type.m_SubTreeHashes = null;
                    continue;
                }
                string missing = null;
                try
                {
                    var nodes = SpliceSubTrees(type.m_Type.m_Nodes, type.m_SubTreeHashes, 0, ref missing);
                    if (nodes != null)
                    {
                        type.m_Type.m_Nodes = nodes;
                        type.m_SubTreeHashes = null;
                        continue;
                    }
                    if (!final)
                    {
                        complete = false;
                        continue;
                    }
                    Logger.Warning($"{fileName}: shared type tree {missing} for {(ClassIDType)type.classID} was not found");
                }
                catch (InvalidDataException e)
                {
                    Logger.Warning($"{fileName}: the type tree of {(ClassIDType)type.classID} is broken: {e.Message}");
                }
                type.m_Type = null;
                type.m_SubTreeHashes = null;
            }
            return complete;
        }

        // A copy of the nodes with every shared node's sub-tree in place of the node's own children, or null if a
        // sub-tree is missing (its hash in missing). Nodes that do not change are shared with the input.
        private List<TypeTreeNode> SpliceSubTrees(List<TypeTreeNode> nodes, List<string> hashes, int depth, ref string missing)
        {
            if (depth > 64)
            {
                throw new InvalidDataException("shared sub-trees nest too deep");
            }
            var result = new List<TypeTreeNode>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                result.Add(node);
                if ((node.m_TypeFlags & SharedSubTreeFlag) == 0)
                {
                    continue;
                }
                if (hashes == null || node.m_RefTypeHash >= (ulong)hashes.Count)
                {
                    throw new InvalidDataException($"node {node.m_Name} names shared sub-tree {node.m_RefTypeHash}, but the tree lists {hashes?.Count ?? 0}");
                }
                var subTree = GetSubTree(hashes[(int)node.m_RefTypeHash], depth, ref missing);
                if (subTree == null)
                {
                    return null;
                }
                // The sub-tree's root stands where the node is, under the node's own name
                var head = node.Clone();
                head.m_TypeFlags = subTree[0].m_TypeFlags & ~SharedSubTreeFlag;
                result[result.Count - 1] = head;
                while (i + 1 < nodes.Count && nodes[i + 1].m_Level > node.m_Level)
                {
                    i++;
                }
                for (int k = 1; k < subTree.Count; k++)
                {
                    var child = subTree[k].Clone();
                    child.m_Level += node.m_Level;
                    result.Add(child);
                }
            }
            return result;
        }

        private List<TypeTreeNode> GetSubTree(string hash, int depth, ref string missing)
        {
            if (resolvedSubTrees.TryGetValue(hash, out var resolved))
            {
                return resolved;
            }
            if (!sharedSubTrees.TryGetValue(hash, out var info) || info == null)
            {
                if (assetsManager == null || !assetsManager.sharedSubTrees.TryGetValue(hash, out info))
                {
                    missing = hash;
                    return null;
                }
            }
            if (info.Nodes.Count == 0)
            {
                throw new InvalidDataException($"shared sub-tree {hash} has no nodes");
            }
            resolved = SpliceSubTrees(info.Nodes, info.SubTreeHashes, depth + 1, ref missing);
            if (resolved != null)
            {
                resolvedSubTrees[hash] = resolved;
            }
            return resolved;
        }

        /// <summary>
        /// Reads the type trees that are stored outside this file (format 23 and up) and splices in the shared
        /// sub-trees (format 26 and up) that other files or outside files hold. Call once every file is loaded.
        /// A tree is looked for among the loaded files by its hash, then as a file named by the hash next to this one.
        /// A type whose tree is not found reads as if the file had no type trees.
        /// </summary>
        public void ResolveTypeTrees()
        {
            if (!typeTreesPending)
            {
                return;
            }
            typeTreesPending = false;

            foreach (var (hash, types) in externalTypeTrees)
            {
                var data = ReadExternalTypeTree(hash);
                if (data == null)
                {
                    Logger.Warning($"{fileName}: type tree {hash} for {string.Join(", ", types.Select(x => (ClassIDType)x.classID).Distinct())} is stored outside the file and was not found");
                    continue;
                }
                using var r = new EndianBinaryReader(new MemoryStream(data), reader.Endian);
                var tree = new TypeTree { m_Nodes = new List<TypeTreeNode>() };
                var subTreeHashes = ReadTypeTreeInfo(r, data.Length, tree);
                foreach (var type in types)
                {
                    type.m_Type = new TypeTree { m_Nodes = tree.m_Nodes, m_StringBuffer = tree.m_StringBuffer };
                    type.m_SubTreeHashes = subTreeHashes;
                }
            }
            externalTypeTrees.Clear();

            foreach (var hash in sharedSubTrees.Where(x => x.Value == null).Select(x => x.Key).ToList())
            {
                if (assetsManager != null && assetsManager.sharedSubTrees.ContainsKey(hash))
                {
                    continue;
                }
                var data = ReadExternalTypeTree(hash);
                if (data == null)
                {
                    continue; // named by ResolveSubTrees if a tree uses it
                }
                using var r = new EndianBinaryReader(new MemoryStream(data), reader.Endian);
                var tree = new TypeTree { m_Nodes = new List<TypeTreeNode>() };
                var info = new TypeTreeInfo { Nodes = tree.m_Nodes, SubTreeHashes = ReadTypeTreeInfo(r, data.Length, tree) };
                sharedSubTrees[hash] = info;
                assetsManager?.sharedSubTrees.TryAdd(hash, info);
            }

            ResolveSubTrees(final: true);
        }

        private byte[] ReadExternalTypeTree(string hash)
        {
            if (assetsManager != null && assetsManager.resourceFileReaders.TryGetValue(hash, out var loaded))
            {
                lock (loaded.BaseStream)
                {
                    loaded.BaseStream.Position = 0;
                    using var ms = new MemoryStream();
                    loaded.BaseStream.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            var directory = Path.GetDirectoryName(fullName);
            if (!string.IsNullOrEmpty(directory))
            {
                var path = Path.Combine(directory, hash);
                if (File.Exists(path))
                {
                    return File.ReadAllBytes(path);
                }
            }
            return null;
        }

        private void TypeTreeBlobRead(TypeTree m_Type) => TypeTreeBlobRead(m_Type, reader);

        private void TypeTreeBlobRead(TypeTree m_Type, EndianBinaryReader reader)
        {
            Logger.Verbose($"Attempting to parse blob type tree...");
            int numberOfNodes = reader.ReadInt32();
            int stringBufferSize = reader.ReadInt32();
            Logger.Verbose($"Found {numberOfNodes} nodes and {stringBufferSize} strings");
            for (int i = 0; i < numberOfNodes; i++)
            {
                var typeTreeNode = new TypeTreeNode();
                m_Type.m_Nodes.Add(typeTreeNode);
                typeTreeNode.m_Version = reader.ReadUInt16();
                typeTreeNode.m_Level = reader.ReadByte();
                typeTreeNode.m_TypeFlags = reader.ReadByte();
                typeTreeNode.m_TypeStrOffset = reader.ReadUInt32();
                typeTreeNode.m_NameStrOffset = reader.ReadUInt32();
                typeTreeNode.m_ByteSize = reader.ReadInt32();
                typeTreeNode.m_Index = reader.ReadInt32();
                typeTreeNode.m_MetaFlag = reader.ReadInt32();
                if (header.m_Version >= SerializedFileFormatVersion.TypeTreeNodeWithTypeFlags)
                {
                    typeTreeNode.m_RefTypeHash = reader.ReadUInt64();
                }
            }
            m_Type.m_StringBuffer = reader.ReadBytes(stringBufferSize);

            using (var stringBufferReader = new EndianBinaryReader(new MemoryStream(m_Type.m_StringBuffer), EndianType.LittleEndian))
            {
                for (int i = 0; i < numberOfNodes; i++)
                {
                    var m_Node = m_Type.m_Nodes[i];
                    m_Node.m_Type = ReadString(stringBufferReader, m_Node.m_TypeStrOffset);
                    m_Node.m_Name = ReadString(stringBufferReader, m_Node.m_NameStrOffset);
                }
            }

            Logger.Verbose($"Type Tree Info: {m_Type}");

            string ReadString(EndianBinaryReader stringBufferReader, uint value)
            {
                var isOffset = (value & 0x80000000) == 0;
                if (isOffset)
                {
                    stringBufferReader.BaseStream.Position = value;
                    return stringBufferReader.ReadStringToNull();
                }
                var offset = value & 0x7FFFFFFF;
                if (CommonString.StringBuffer.TryGetValue(offset, out var str))
                {
                    return str;
                }
                return offset.ToString();
            }
        }

        public void AddObject(Object obj)
        {
            Logger.Verbose($"Caching object with {obj.m_PathID} in file {fileName}...");
            Objects.Add(obj);
            ObjectsDic.Add(obj.m_PathID, obj);
        }

        private static int DecodeClassID(int value)
        {
            var bytes = BitConverter.GetBytes(value);
            Array.Reverse(bytes);
            value = BitConverter.ToInt32(bytes, 0);
            return (value ^ 0x23746FBE) - 3;
        }

        public bool IsVersionStripped => unityVersion == strippedVersion;

        private const string strippedVersion = "0.0.0";
    }
}
