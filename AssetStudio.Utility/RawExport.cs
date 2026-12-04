using System;
using System.IO;

namespace AssetStudio
{
    /// <summary>
    /// What a raw export (--export_type Raw, Export → Raw) can write next to an object's .dat, each behind an
    /// option that is off by default. Those files are named after the .dat with another extension: every raw file
    /// ends in .dat, so they never take another asset's name.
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

        /// <summary>The extension the external data is written with: that of its resource file, .resS or .resource, and .res for any other.</summary>
        public static string ResourceExtension(string source)
        {
            var extension = Path.GetExtension(source ?? string.Empty);
            if (string.Equals(extension, ".resS", StringComparison.OrdinalIgnoreCase))
                return ".resS";
            if (string.Equals(extension, ".resource", StringComparison.OrdinalIgnoreCase))
                return ".resource";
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
            var path = CompanionPath(rawPath, ResourceExtension(source));
            data.WriteData(path);
            return path;
        }
    }
}
