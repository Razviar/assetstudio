using System;
using System.Collections.Generic;
using System.IO;

namespace AssetStudio
{
    /// <summary>
    /// What a raw export (--export_type Raw, Export → Raw) can write next to an object's .dat, each behind an
    /// option that is off by default: the data an object keeps in a resource file, and a MonoBehaviour's leading
    /// byte array. Those files are named after the .dat with another extension: every raw file ends in .dat, so
    /// they never take another asset's name.
    /// </summary>
    public static class RawExport
    {
        /// <summary>
        /// The data obj keeps outside its serialized file, in a .resS or .resource file: a Texture2D's streamed
        /// image, an AudioClip's audio, a VideoClip's video. Null when it keeps none there (its .dat then holds
        /// it). source is the resource file as the object names it.
        /// </summary>
        public static ResourceReader ExternalData(Object obj, out string source)
        {
            switch (obj)
            {
                case Texture2D m_Texture2D when !string.IsNullOrEmpty(m_Texture2D.m_StreamData?.path) && m_Texture2D.m_StreamData.size > 0:
                    source = m_Texture2D.m_StreamData.path;
                    return m_Texture2D.image_data;
                case AudioClip m_AudioClip when !string.IsNullOrEmpty(m_AudioClip.m_Source) && m_AudioClip.m_Size > 0:
                    source = m_AudioClip.m_Source;
                    return m_AudioClip.m_AudioData;
                case VideoClip m_VideoClip when !string.IsNullOrEmpty(m_VideoClip.m_ExternalResources?.m_Source) && m_VideoClip.m_ExternalResources.m_Size > 0:
                    source = m_VideoClip.m_ExternalResources.m_Source;
                    return m_VideoClip.m_VideoData;
                default:
                    source = null;
                    return null;
            }
        }

        /// <summary>
        /// The extension the external data of a type object is written with: that of its resource file, .resS or
        /// .resource, and .res for any other. A "cah:/" source without an extension (Unity 6000.6 on) names the
        /// file as ResourceReader finds it: .resource for audio and video, .resS for the rest.
        /// </summary>
        public static string ResourceExtension(string source, ClassIDType type = ClassIDType.UnknownType)
        {
            source ??= string.Empty;
            var extension = Path.GetExtension(source);
            if (string.Equals(extension, ".resS", StringComparison.OrdinalIgnoreCase))
                return ".resS";
            if (string.Equals(extension, ".resource", StringComparison.OrdinalIgnoreCase))
                return ".resource";
            if (source.StartsWith("cah:/", StringComparison.OrdinalIgnoreCase) && !Path.HasExtension(Path.GetFileName(source)))
                return type == ClassIDType.AudioClip || type == ClassIDType.VideoClip ? ".resource" : ".resS";
            return ".res";
        }

        /// <summary>
        /// The path of a file written with the raw file rawPath: in its folder, under its name, with extension in
        /// place of .dat. A name that is too long with the new extension is cut as ExportPaths.FixFileName cuts it.
        /// </summary>
        public static string CompanionPath(string rawPath, string extension)
        {
            var name = Path.GetFileNameWithoutExtension(rawPath);
            return Path.Combine(Path.GetDirectoryName(rawPath), ExportPaths.FixFileName(name, extension) + extension);
        }

        /// <summary>
        /// Writes the data obj keeps in a resource file (see ExternalData) next to its raw file rawPath, as
        /// name.resS or name.resource, and returns that path; null when obj keeps none there. The file goes with
        /// its .dat: it replaces one left by an earlier export. Throws when the resource file cannot be read.
        /// </summary>
        public static string WriteResourceData(Object obj, string rawPath)
        {
            var data = ExternalData(obj, out var source);
            if (data == null)
                return null;
            var path = CompanionPath(rawPath, ResourceExtension(source, obj.type));
            data.WriteData(path);
            return path;
        }

        /// <summary>
        /// The bytes of a MonoBehaviour's first field when that field is a byte array (a script that starts with
        /// byte[] data, as some games keep their tables), or null. With a type tree, the field must be an array of
        /// bytes. Without one (common in IL2CPP games) nothing says what the field is: the four bytes after m_Name
        /// are taken as the array's length when an array that long fits in the object, so a script whose first
        /// field is something else can come out as a few bytes of its data.
        /// </summary>
        public static byte[] LeadingByteArray(MonoBehaviour m_MonoBehaviour)
        {
            var nodes = m_MonoBehaviour.serializedType?.m_Type?.m_Nodes;
            if (nodes != null && nodes.Count > 0 && !FirstFieldIsByteArray(nodes))
                return null;

            var left = m_MonoBehaviour.byteSize - m_MonoBehaviour.FieldsOffset - 4;
            if (left < 0)
                return null;
            var reader = m_MonoBehaviour.reader;
            lock (reader.BaseStream)
            {
                reader.Position = reader.byteStart + m_MonoBehaviour.FieldsOffset;
                var length = reader.ReadInt32();
                if (length <= 0 || length > left)
                    return null;
                return reader.ReadBytes(length);
            }
        }

        /// <summary>
        /// Writes the MonoBehaviour's leading byte array (see LeadingByteArray) next to its raw file rawPath, as
        /// name.bytes, and returns that path; null when its first field is not one.
        /// </summary>
        public static string WriteLeadingByteArray(MonoBehaviour m_MonoBehaviour, string rawPath)
        {
            var bytes = LeadingByteArray(m_MonoBehaviour);
            if (bytes == null)
                return null;
            var path = CompanionPath(rawPath, ".bytes");
            File.WriteAllBytes(path, bytes);
            return path;
        }

        // The first field after m_Name: a byte[] or vector of bytes (the field, Array, int size, UInt8 data), or
        // TypelessData (the field, int size, UInt8 data)
        private static bool FirstFieldIsByteArray(List<TypeTreeNode> nodes)
        {
            var name = nodes.FindIndex(x => x.m_Level == 1 && x.m_Name == "m_Name");
            if (name < 0)
                return false;
            var field = nodes.FindIndex(name + 1, x => x.m_Level == 1);
            if (field < 0)
                return false;
            var level = nodes[field].m_Level;
            if (nodes[field].m_Type == "TypelessData")
                return field + 2 < nodes.Count && IsByte(nodes[field + 2], level + 1);
            return field + 3 < nodes.Count
                && nodes[field + 1].m_Type == "Array" && nodes[field + 1].m_Level == level + 1
                && IsByte(nodes[field + 3], level + 2)
                && (field + 4 == nodes.Count || nodes[field + 4].m_Level <= level);
        }

        private static bool IsByte(TypeTreeNode node, int level) => node.m_Level == level && (node.m_Type == "UInt8" || node.m_Type == "SInt8");
    }
}
