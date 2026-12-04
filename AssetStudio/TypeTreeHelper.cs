using System;
using System.Buffers.Binary;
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
                    value = ReadChar(reader, m_Node);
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
                case "string" when !IsClassNamedString(m_Nodes, i):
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
                            if (TryReadPrimitiveArray(vector, reader, size, out var values, out var elementType))
                            {
                                // The lines each element's own read would write
                                var element = vector[3];
                                var indexTabs = new string('\t', level + 2);
                                var elementTabs = new string('\t', element.m_Level + indent);
                                for (int j = 0; j < values.Length; j++)
                                {
                                    sb.AppendFormat("{0}[{1}]\r\n", indexTabs, j);
                                    sb.AppendFormat("{0}{1} {2} = {3}\r\n", elementTabs, elementType, element.m_Name, values[j]);
                                }
                                break;
                            }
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
                    value = ReadChar(reader, m_Node);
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
                case "string" when !IsClassNamedString(m_Nodes, i):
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
                            if (TryReadPrimitiveArray(vector, reader, size, out var values, out _))
                            {
                                value = new List<object>(values);
                                break;
                            }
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

        // Unity's char is one byte, and its node says so: reading two ran a Font's m_FontData (a vector of char) past
        // the end of the object, in Dump and JSON alike. A node without a size, as in the trees MonoBehaviourConverter
        // builds from a script's System.Char fields, is read as two bytes, as before.
        private static char ReadChar(EndianBinaryReader reader, TypeTreeNode node) =>
            node.m_ByteSize == 1 ? (char)reader.ReadByte() : BitConverter.ToChar(reader.ReadBytes(2), 0);

        // A node typed "string" is a string when its first child is the Array of its chars. One whose first child is
        // a field is a class of that name, read as one (ported from AssetStudioMod f002952, after AssetsTools.NET):
        // read as a string, its fields were taken for a length and chars. Except a class whose one field is a string:
        // Unity 6 writes PropertyName that way (ExposedReference's exposedName, PlayableDirector's keys: "string" over
        // "string id"). Its bytes are those of the string inside, so it still reads as that string, and the JSON and
        // Dump of such objects stay as they were.
        private static bool IsClassNamedString(List<TypeTreeNode> m_Nodes, int i)
        {
            if (i + 1 >= m_Nodes.Count || m_Nodes[i + 1].m_Level <= m_Nodes[i].m_Level || m_Nodes[i + 1].m_Type == "Array")
                return false;
            var @class = GetNodes(m_Nodes, i);
            var firstMember = GetNodes(@class, 1);
            var onlyMemberIsString = firstMember[0].m_Type == "string" && firstMember.Count == @class.Count - 1;
            return !onlyMemberIsString;
        }

        // A Font's file bytes: shown as numbers, not as characters (ported from AssetStudioMod 5719a6b)
        private static bool IsFontData(string name) => string.Equals(name, "m_FontData", StringComparison.OrdinalIgnoreCase);

        private static int PrimitiveSize(string type) => type switch
        {
            "SInt8" or "UInt8" or "bool" => 1,
            "short" or "SInt16" or "UInt16" or "unsigned short" => 2,
            "int" or "SInt32" or "UInt32" or "unsigned int" or "Type*" or "float" => 4,
            "long long" or "SInt64" or "UInt64" or "unsigned long long" or "FileSize" or "double" => 8,
            _ => 0,
        };

        // What is left of the object (or of the stream, for a plain reader)
        private static long BytesLeft(EndianBinaryReader reader) =>
            reader is ObjectReader objectReader
                ? objectReader.byteStart + objectReader.byteSize - objectReader.Position
                : reader.Remaining;

        // A vector of a primitive type (vector, Array, size, data) read in one go instead of element by element, which
        // is slow for large arrays (ported from AssetStudioMod 1a0217b). The values are those the element reads give,
        // boxed as the same types, so the JSON and Dump text are what they were. An array that does not fit in what is
        // left of the object is left to the element reads, which fail where they always did.
        private static bool TryReadPrimitiveArray(List<TypeTreeNode> vector, EndianBinaryReader reader, int size, out object[] values, out string elementType)
        {
            values = null;
            elementType = null;
            if (size <= 0 || vector.Count != 4)
                return false;
            var element = vector[3];
            if ((element.m_MetaFlag & 0x4000) != 0)
                return false;
            var type = element.m_Type;
            if (type == "char" && element.m_ByteSize == 1 && IsFontData(vector[0].m_Name))
                type = "UInt8";
            var typeSize = PrimitiveSize(type);
            if (typeSize == 0)
                return false;
            var byteCount = (long)size * typeSize;
            if (byteCount > int.MaxValue || byteCount > BytesLeft(reader))
                return false;

            var bytes = reader.ReadBytes((int)byteCount);
            if (bytes.Length != byteCount)
                throw new EndOfStreamException("Unable to read beyond the end of the stream.");
            var big = reader.Endian == EndianType.BigEndian;
            var span = new ReadOnlySpan<byte>(bytes);
            values = new object[size];
            // Each value is boxed as the type its element read returns (sbyte, byte, bool, short...)
            switch (type)
            {
                case "SInt8":
                    for (int j = 0; j < size; j++)
                        values[j] = (sbyte)span[j];
                    break;
                case "UInt8":
                    for (int j = 0; j < size; j++)
                        values[j] = span[j];
                    break;
                case "bool":
                    for (int j = 0; j < size; j++)
                        values[j] = span[j] != 0;
                    break;
                case "short":
                case "SInt16":
                    for (int j = 0; j < size; j++)
                        values[j] = big ? BinaryPrimitives.ReadInt16BigEndian(span.Slice(j * 2)) : BinaryPrimitives.ReadInt16LittleEndian(span.Slice(j * 2));
                    break;
                case "UInt16":
                case "unsigned short":
                    for (int j = 0; j < size; j++)
                        values[j] = big ? BinaryPrimitives.ReadUInt16BigEndian(span.Slice(j * 2)) : BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(j * 2));
                    break;
                case "int":
                case "SInt32":
                    for (int j = 0; j < size; j++)
                        values[j] = big ? BinaryPrimitives.ReadInt32BigEndian(span.Slice(j * 4)) : BinaryPrimitives.ReadInt32LittleEndian(span.Slice(j * 4));
                    break;
                case "UInt32":
                case "unsigned int":
                case "Type*":
                    for (int j = 0; j < size; j++)
                        values[j] = big ? BinaryPrimitives.ReadUInt32BigEndian(span.Slice(j * 4)) : BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(j * 4));
                    break;
                case "float":
                    for (int j = 0; j < size; j++)
                        values[j] = big ? BinaryPrimitives.ReadSingleBigEndian(span.Slice(j * 4)) : BinaryPrimitives.ReadSingleLittleEndian(span.Slice(j * 4));
                    break;
                case "long long":
                case "SInt64":
                    for (int j = 0; j < size; j++)
                        values[j] = big ? BinaryPrimitives.ReadInt64BigEndian(span.Slice(j * 8)) : BinaryPrimitives.ReadInt64LittleEndian(span.Slice(j * 8));
                    break;
                case "UInt64":
                case "unsigned long long":
                case "FileSize":
                    for (int j = 0; j < size; j++)
                        values[j] = big ? BinaryPrimitives.ReadUInt64BigEndian(span.Slice(j * 8)) : BinaryPrimitives.ReadUInt64LittleEndian(span.Slice(j * 8));
                    break;
                case "double":
                    for (int j = 0; j < size; j++)
                        values[j] = big ? BinaryPrimitives.ReadDoubleBigEndian(span.Slice(j * 8)) : BinaryPrimitives.ReadDoubleLittleEndian(span.Slice(j * 8));
                    break;
                default:
                    throw new InvalidOperationException($"{type} is not a primitive type");
            }
            elementType = type;
            return true;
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
