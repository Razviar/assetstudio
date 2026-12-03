using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Text;

namespace AssetStudio
{
    public static class TypeTreeHelper
    {
        // [SerializeReference] data: the object's tree ends in a ManagedReferencesRegistry whose entries are
        // ReferencedObjects. An entry's data node (ReferencedObjectData) has no tree of its own: its fields are laid out
        // by the reference type that the entry names (class, ns, asm), one of the file's m_RefTypes. Read as UnityPy
        // does (helpers/TypeTreeHelper.py), and version 1 as AssetsTools.NET does.
        private const string RegistryType = "ManagedReferencesRegistry";
        private const string ReferencedObjectType = "ReferencedObject";
        private const string ReferencedObjectDataType = "ReferencedObjectData";

        // Version 1 ends its entries with one of this type, which has no data
        private const string TerminusClass = "Terminus";
        private const string TerminusNamespace = "UnityEngine.DMAT";
        private const string TerminusAssembly = "FAKE_ASM";

        // What a read needs besides the nodes and the stream: the file's reference types, and whether the object's
        // registry has been reached. An object has one registry. A reference type's own tree can hold a registry node
        // too, but the stream has nothing for it, so inside the registry such nodes are left out (UnityPy's has_registry).
        private readonly struct ReadContext
        {
            public readonly List<SerializedType> RefTypes;
            public readonly bool InRegistry;

            public ReadContext(List<SerializedType> refTypes, bool inRegistry)
            {
                RefTypes = refTypes;
                InRegistry = inRegistry;
            }

            public ReadContext EnterRegistry() => new ReadContext(RefTypes, true);
        }

        public static string ReadTypeString(TypeTree m_Type, ObjectReader reader)
        {
            reader.Reset();
            var str = ReadTypeString(m_Type.m_Nodes, reader, reader.assetsFile?.m_RefTypes);
            var readed = reader.Position - reader.byteStart;
            if (readed != reader.byteSize)
            {
                Logger.Info($"Error while read type, read {readed} bytes but expected {reader.byteSize} bytes");
            }
            return str;
        }

        internal static string ReadTypeString(List<TypeTreeNode> m_Nodes, EndianBinaryReader reader, List<SerializedType> refTypes)
        {
            var sb = new StringBuilder();
            var ctx = new ReadContext(refTypes, false);
            for (int i = 0; i < m_Nodes.Count; i++)
            {
                ReadStringValue(sb, m_Nodes, reader, ref i, ctx, 0);
            }
            return sb.ToString();
        }

        // indent: levels added to each node's own, for a reference type's tree (whose root is level 0) printed in place of
        // the data node that it lays out
        private static void ReadStringValue(StringBuilder sb, List<TypeTreeNode> m_Nodes, EndianBinaryReader reader, ref int i, ReadContext ctx, int indent)
        {
            var m_Node = m_Nodes[i];
            var level = m_Node.m_Level + indent;
            var varTypeStr = m_Node.m_Type;
            var varNameStr = m_Node.m_Name;
            object value = null;
            var append = true;
            var align = (m_Node.m_MetaFlag & 0x4000) != 0;
            switch (varTypeStr)
            {
                case "SInt8":
                    value = reader.ReadSByte();
                    break;
                case "UInt8":
                    value = reader.ReadByte();
                    break;
                case "char":
                    value = BitConverter.ToChar(reader.ReadBytes(2), 0);
                    break;
                case "short":
                case "SInt16":
                    value = reader.ReadInt16();
                    break;
                case "UInt16":
                case "unsigned short":
                    value = reader.ReadUInt16();
                    break;
                case "int":
                case "SInt32":
                    value = reader.ReadInt32();
                    break;
                case "UInt32":
                case "unsigned int":
                case "Type*":
                    value = reader.ReadUInt32();
                    break;
                case "long long":
                case "SInt64":
                    value = reader.ReadInt64();
                    break;
                case "UInt64":
                case "unsigned long long":
                case "FileSize":
                    value = reader.ReadUInt64();
                    break;
                case "float":
                    value = reader.ReadSingle();
                    break;
                case "double":
                    value = reader.ReadDouble();
                    break;
                case "bool":
                    value = reader.ReadBoolean();
                    break;
                case "string":
                    append = false;
                    var str = reader.ReadAlignedString();
                    sb.AppendFormat("{0}{1} {2} = \"{3}\"\r\n", (new string('\t', level)), varTypeStr, varNameStr, str);
                    var toSkip = GetNodes(m_Nodes, i);
                    i += toSkip.Count - 1;
                    break;
                case "map":
                    {
                        if ((m_Nodes[i + 1].m_MetaFlag & 0x4000) != 0)
                            align = true;
                        append = false;
                        sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', level)), varTypeStr, varNameStr);
                        sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', level + 1)), "Array", "Array");
                        var size = reader.ReadInt32();
                        sb.AppendFormat("{0}{1} {2} = {3}\r\n", (new string('\t', level + 1)), "int", "size", size);
                        var map = GetNodes(m_Nodes, i);
                        i += map.Count - 1;
                        var first = GetNodes(map, 4);
                        var next = 4 + first.Count;
                        var second = GetNodes(map, next);
                        for (int j = 0; j < size; j++)
                        {
                            sb.AppendFormat("{0}[{1}]\r\n", (new string('\t', level + 2)), j);
                            sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', level + 2)), "pair", "data");
                            int tmp1 = 0;
                            int tmp2 = 0;
                            ReadStringValue(sb, first, reader, ref tmp1, ctx, indent);
                            ReadStringValue(sb, second, reader, ref tmp2, ctx, indent);
                        }
                        break;
                    }
                case "TypelessData":
                    {
                        append = false;
                        var size = reader.ReadInt32();
                        reader.ReadBytes(size);
                        i += 2;
                        sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', level)), varTypeStr, varNameStr);
                        sb.AppendFormat("{0}{1} {2} = {3}\r\n", (new string('\t', level)), "int", "size", size);
                        break;
                    }
                case RegistryType:
                    append = false;
                    ReadRegistryString(sb, m_Nodes, reader, ref i, ctx, indent);
                    break;
                case ReferencedObjectType:
                    append = false;
                    ReadReferencedObjectString(sb, m_Nodes, reader, ref i, ctx, indent);
                    break;
                default:
                    {
                        if (i < m_Nodes.Count - 1 && m_Nodes[i + 1].m_Type == "Array") //Array
                        {
                            if ((m_Nodes[i + 1].m_MetaFlag & 0x4000) != 0)
                                align = true;
                            append = false;
                            sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', level)), varTypeStr, varNameStr);
                            sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', level + 1)), "Array", "Array");
                            var size = reader.ReadInt32();
                            sb.AppendFormat("{0}{1} {2} = {3}\r\n", (new string('\t', level + 1)), "int", "size", size);
                            var vector = GetNodes(m_Nodes, i);
                            i += vector.Count - 1;
                            for (int j = 0; j < size; j++)
                            {
                                sb.AppendFormat("{0}[{1}]\r\n", (new string('\t', level + 2)), j);
                                int tmp = 3;
                                ReadStringValue(sb, vector, reader, ref tmp, ctx, indent);
                            }
                            break;
                        }
                        else //Class
                        {
                            append = false;
                            sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', level)), varTypeStr, varNameStr);
                            var @class = GetNodes(m_Nodes, i);
                            i += @class.Count - 1;
                            var memberCtx = ctx;
                            for (int j = 1; j < @class.Count; j++)
                            {
                                if (SkipRegistry(@class, ref j, ref memberCtx))
                                    continue;
                                ReadStringValue(sb, @class, reader, ref j, memberCtx, indent);
                            }
                            break;
                        }
                    }
            }
            if (append)
                sb.AppendFormat("{0}{1} {2} = {3}\r\n", (new string('\t', level)), varTypeStr, varNameStr, value);
            if (align)
                reader.AlignStream();
        }

        private static void ReadRegistryString(StringBuilder sb, List<TypeTreeNode> m_Nodes, EndianBinaryReader reader, ref int i, ReadContext ctx, int indent)
        {
            var m_Node = m_Nodes[i];
            sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', m_Node.m_Level + indent)), m_Node.m_Type, m_Node.m_Name);
            var registry = GetNodes(m_Nodes, i);
            i += registry.Count - 1;
            ctx = ctx.EnterRegistry();
            int? version = null;
            for (int j = 1; j < registry.Count; j++)
            {
                var member = registry[j];
                if (version == 1 && member.m_Type == ReferencedObjectType)
                {
                    // The tree's one entry, repeated up to and including the Terminus
                    var entry = GetNodes(registry, j);
                    j += entry.Count - 1;
                    var tabs = new string('\t', member.m_Level + indent);
                    for (int n = 0; ; n++)
                    {
                        sb.AppendFormat("{0}[{1}]\r\n", tabs, n);
                        int k = 0;
                        var type = ReadReferencedObjectString(sb, entry, reader, ref k, ctx, indent);
                        if (IsTerminus(type))
                            break;
                    }
                    continue;
                }
                if (version == null && member.m_Name == "version" && member.m_Type == "int")
                {
                    // Read here rather than in ReadStringValue: the version decides how the entries are laid out
                    version = reader.ReadInt32();
                    sb.AppendFormat("{0}{1} {2} = {3}\r\n", (new string('\t', member.m_Level + indent)), member.m_Type, member.m_Name, version);
                    if ((member.m_MetaFlag & 0x4000) != 0)
                        reader.AlignStream();
                    continue;
                }
                ReadStringValue(sb, registry, reader, ref j, ctx, indent);
            }
        }

        // Returns the entry's type (class, ns, asm)
        private static OrderedDictionary ReadReferencedObjectString(StringBuilder sb, List<TypeTreeNode> m_Nodes, EndianBinaryReader reader, ref int i, ReadContext ctx, int indent)
        {
            var m_Node = m_Nodes[i];
            sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', m_Node.m_Level + indent)), m_Node.m_Type, m_Node.m_Name);
            var @object = GetNodes(m_Nodes, i);
            i += @object.Count - 1;
            OrderedDictionary type = null;
            for (int j = 1; j < @object.Count; j++)
            {
                var member = @object[j];
                if (member.m_Type == ReferencedObjectDataType)
                {
                    j += GetNodes(@object, j).Count - 1;
                    var dataNodes = FindReferencedType(type, ctx.RefTypes);
                    if (dataNodes == null)
                        continue;
                    // The reference type's root, under the data node's name, then its fields
                    sb.AppendFormat("{0}{1} {2}\r\n", (new string('\t', member.m_Level + indent)), dataNodes[0].m_Type, member.m_Name);
                    var dataCtx = ctx;
                    for (int k = 1; k < dataNodes.Count; k++)
                    {
                        if (SkipRegistry(dataNodes, ref k, ref dataCtx))
                            continue;
                        ReadStringValue(sb, dataNodes, reader, ref k, dataCtx, member.m_Level + indent);
                    }
                    if ((dataNodes[0].m_MetaFlag & 0x4000) != 0)
                        reader.AlignStream();
                    continue;
                }
                if (member.m_Type == "ReferencedManagedType")
                {
                    // Read as a value too: its class, ns and asm name the type that lays out the data
                    var start = reader.Position;
                    int k = j;
                    type = ReadValue(@object, reader, ref k, ctx) as OrderedDictionary;
                    reader.Position = start;
                }
                ReadStringValue(sb, @object, reader, ref j, ctx, indent);
            }
            return type;
        }

        public static OrderedDictionary ReadType(TypeTree m_Types, ObjectReader reader)
        {
            reader.Reset();
            var obj = ReadType(m_Types.m_Nodes, reader, reader.assetsFile?.m_RefTypes);
            var readed = reader.Position - reader.byteStart;
            if (readed != reader.byteSize)
            {
                Logger.Info($"Error while read type, read {readed} bytes but expected {reader.byteSize} bytes");
            }
            return obj;
        }

        internal static OrderedDictionary ReadType(List<TypeTreeNode> m_Nodes, EndianBinaryReader reader, List<SerializedType> refTypes)
        {
            var obj = new OrderedDictionary();
            var ctx = new ReadContext(refTypes, false);
            for (int i = 1; i < m_Nodes.Count; i++)
            {
                var m_Node = m_Nodes[i];
                var varNameStr = m_Node.m_Name;
                if (SkipRegistry(m_Nodes, ref i, ref ctx))
                    continue;
                try
                {
                    obj[varNameStr] = ReadValue(m_Nodes, reader, ref i, ctx);
                }
                catch (Exception ex)
                {
                    var objectReader = reader as ObjectReader;
                    Logger.Warning($"{objectReader?.assetsFile?.fileName} PathID {objectReader?.m_PathID}: error reading field '{varNameStr}' ({ex.Message}), the fields after it are left out");
                    // Store null for failed fields and continue
                    obj[varNameStr] = null;
                    break; // Stop processing further fields as we're out of sync
                }
            }
            return obj;
        }

        private static object ReadValue(List<TypeTreeNode> m_Nodes, EndianBinaryReader reader, ref int i, ReadContext ctx)
        {
            var m_Node = m_Nodes[i];
            var varTypeStr = m_Node.m_Type;
            Logger.Verbose($"Reading {m_Node.m_Name} of type {varTypeStr}");
            object value;
            var align = (m_Node.m_MetaFlag & 0x4000) != 0;
            switch (varTypeStr)
            {
                case "SInt8":
                    value = reader.ReadSByte();
                    break;
                case "UInt8":
                    value = reader.ReadByte();
                    break;
                case "char":
                    value = BitConverter.ToChar(reader.ReadBytes(2), 0);
                    break;
                case "short":
                case "SInt16":
                    value = reader.ReadInt16();
                    break;
                case "UInt16":
                case "unsigned short":
                    value = reader.ReadUInt16();
                    break;
                case "int":
                case "SInt32":
                    value = reader.ReadInt32();
                    break;
                case "UInt32":
                case "unsigned int":
                case "Type*":
                    value = reader.ReadUInt32();
                    break;
                case "long long":
                case "SInt64":
                    value = reader.ReadInt64();
                    break;
                case "UInt64":
                case "unsigned long long":
                case "FileSize":
                    value = reader.ReadUInt64();
                    break;
                case "float":
                    value = reader.ReadSingle();
                    break;
                case "double":
                    value = reader.ReadDouble();
                    break;
                case "bool":
                    value = reader.ReadBoolean();
                    break;
                case "string":
                    value = reader.ReadAlignedString();
                    var toSkip = GetNodes(m_Nodes, i);
                    i += toSkip.Count - 1;
                    break;
                case "map":
                    {
                        if ((m_Nodes[i + 1].m_MetaFlag & 0x4000) != 0)
                            align = true;
                        var map = GetNodes(m_Nodes, i);
                        i += map.Count - 1;
                        var first = GetNodes(map, 4);
                        var next = 4 + first.Count;
                        var second = GetNodes(map, next);
                        var size = reader.ReadInt32();
                        var dic = new List<KeyValuePair<object, object>>();
                        for (int j = 0; j < size; j++)
                        {
                            int tmp1 = 0;
                            int tmp2 = 0;
                            dic.Add(new KeyValuePair<object, object>(ReadValue(first, reader, ref tmp1, ctx), ReadValue(second, reader, ref tmp2, ctx)));
                        }
                        value = dic;
                        break;
                    }
                case "TypelessData":
                    {
                        var size = reader.ReadInt32();
                        value = reader.ReadBytes(size);
                        i += 2;
                        break;
                    }
                case RegistryType:
                    value = ReadRegistry(m_Nodes, reader, ref i, ctx);
                    break;
                case ReferencedObjectType:
                    value = ReadReferencedObject(m_Nodes, reader, ref i, ctx);
                    break;
                default:
                    {
                        if (i < m_Nodes.Count - 1 && m_Nodes[i + 1].m_Type == "Array") //Array
                        {
                            if ((m_Nodes[i + 1].m_MetaFlag & 0x4000) != 0)
                                align = true;
                            var vector = GetNodes(m_Nodes, i);
                            i += vector.Count - 1;
                            var size = reader.ReadInt32();
                            var list = new List<object>();
                            for (int j = 0; j < size; j++)
                            {
                                int tmp = 3;
                                list.Add(ReadValue(vector, reader, ref tmp, ctx));
                            }
                            value = list;
                            break;
                        }
                        else //Class
                        {
                            var @class = GetNodes(m_Nodes, i);
                            i += @class.Count - 1;
                            var obj = new OrderedDictionary();
                            var memberCtx = ctx;
                            for (int j = 1; j < @class.Count; j++)
                            {
                                if (SkipRegistry(@class, ref j, ref memberCtx))
                                    continue;
                                var classmember = @class[j];
                                var name = classmember.m_Name;
                                obj[name] = ReadValue(@class, reader, ref j, memberCtx);
                            }
                            value = obj;
                            break;
                        }
                    }
            }
            if (align)
                reader.AlignStream();
            return value;
        }

        // Version 2 (Unity 2021.2 on): int version, then vector RefIds of ReferencedObject { SInt64 rid;
        // ReferencedManagedType type; ReferencedObjectData data }. Its tree describes it, so it reads like a class.
        // Version 1: the tree has int version and one ReferencedObject without rid, which the stream repeats until a
        // Terminus. It comes out as version 2 does, RefIds with rid = index and the Terminus left out, so a reader of
        // the JSON finds the entries in the same place for both.
        private static OrderedDictionary ReadRegistry(List<TypeTreeNode> m_Nodes, EndianBinaryReader reader, ref int i, ReadContext ctx)
        {
            var registry = GetNodes(m_Nodes, i);
            i += registry.Count - 1;
            ctx = ctx.EnterRegistry();
            var obj = new OrderedDictionary();
            object version = null;
            for (int j = 1; j < registry.Count; j++)
            {
                var member = registry[j];
                if (version is 1 && member.m_Type == ReferencedObjectType)
                {
                    var entry = GetNodes(registry, j);
                    j += entry.Count - 1;
                    var list = new List<object>();
                    for (long rid = 0; ; rid++)
                    {
                        int k = 0;
                        var item = (OrderedDictionary)ReadValue(entry, reader, ref k, ctx);
                        if (IsTerminus(item["type"] as OrderedDictionary))
                            break;
                        var withRid = new OrderedDictionary { ["rid"] = rid };
                        foreach (DictionaryEntry field in item)
                            withRid[field.Key] = field.Value;
                        list.Add(withRid);
                    }
                    obj["RefIds"] = list;
                    continue;
                }
                var value = ReadValue(registry, reader, ref j, ctx);
                obj[member.m_Name] = value;
                if (version == null && member.m_Name == "version")
                    version = value;
            }
            return obj;
        }

        private static OrderedDictionary ReadReferencedObject(List<TypeTreeNode> m_Nodes, EndianBinaryReader reader, ref int i, ReadContext ctx)
        {
            var @object = GetNodes(m_Nodes, i);
            i += @object.Count - 1;
            var obj = new OrderedDictionary();
            for (int j = 1; j < @object.Count; j++)
            {
                var member = @object[j];
                if (member.m_Type == ReferencedObjectDataType)
                {
                    j += GetNodes(@object, j).Count - 1;
                    var dataNodes = FindReferencedType(obj["type"] as OrderedDictionary, ctx.RefTypes);
                    // A null reference (no class) and the Terminus have no data, and no "data" key, as in UnityPy
                    if (dataNodes == null)
                        continue;
                    int k = 0;
                    obj[member.m_Name] = ReadValue(dataNodes, reader, ref k, ctx);
                    continue;
                }
                obj[member.m_Name] = ReadValue(@object, reader, ref j, ctx);
            }
            return obj;
        }

        // The nodes of the reference type that lays out an entry's data, or null when it has no data
        private static List<TypeTreeNode> FindReferencedType(OrderedDictionary type, List<SerializedType> refTypes)
        {
            if (type == null)
                throw new InvalidDataException("ReferencedObject has no type before its data");
            var cls = type["class"] as string;
            var ns = type["ns"] as string;
            var asm = type["asm"] as string;
            if (string.IsNullOrEmpty(cls) || IsTerminus(type))
                return null;
            if (refTypes != null)
            {
                foreach (var refType in refTypes)
                {
                    if (refType.m_KlassName == cls && refType.m_NameSpace == ns && refType.m_AsmName == asm)
                    {
                        if (refType.m_Type?.m_Nodes == null || refType.m_Type.m_Nodes.Count == 0)
                            throw new InvalidDataException($"reference type {ns}.{cls} ({asm}) has no type tree");
                        return refType.m_Type.m_Nodes;
                    }
                }
            }
            throw new InvalidDataException($"reference type {ns}.{cls} ({asm}) is not among the file's {refTypes?.Count ?? 0} reference types");
        }

        private static bool IsTerminus(OrderedDictionary type) =>
            type != null
            && type["class"] as string == TerminusClass
            && type["ns"] as string == TerminusNamespace
            && type["asm"] as string == TerminusAssembly;

        // A class member that is a registry: the first one is read, and the context marks it for what follows;
        // one met inside the registry has nothing in the stream and is skipped
        private static bool SkipRegistry(List<TypeTreeNode> m_Nodes, ref int i, ref ReadContext ctx)
        {
            if (m_Nodes[i].m_Type != RegistryType)
                return false;
            if (ctx.InRegistry)
            {
                i += GetNodes(m_Nodes, i).Count - 1;
                return true;
            }
            ctx = ctx.EnterRegistry();
            return false;
        }

        private static List<TypeTreeNode> GetNodes(List<TypeTreeNode> m_Nodes, int index)
        {
            var nodes = new List<TypeTreeNode>();
            nodes.Add(m_Nodes[index]);
            var level = m_Nodes[index].m_Level;
            for (int i = index + 1; i < m_Nodes.Count; i++)
            {
                var member = m_Nodes[i];
                var level2 = member.m_Level;
                if (level2 <= level)
                {
                    return nodes;
                }
                nodes.Add(member);
            }
            return nodes;
        }
    }
}
