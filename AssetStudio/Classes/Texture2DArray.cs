using System;
using System.Collections.Specialized;
using System.IO;

namespace AssetStudio
{
    /// <summary>
    /// A Texture2DArray (class 187): m_Depth slices of one size and format, stored one after another, each with its
    /// own mip chain, so slice i is the i-th m_DataSize / m_Depth bytes of the image data.
    /// It is read by version. When that throws, or does not end where the object ends, and the file has a type
    /// tree, it is read again from the type tree.
    /// </summary>
    public sealed class Texture2DArray : Texture
    {
        public int m_Width;
        public int m_Height;
        public int m_Depth;
        /// <summary>A GraphicsFormat in every version: see <see cref="GraphicsFormatExtensions.TryGetTextureFormat"/>.</summary>
        public GraphicsFormat m_Format;
        public int m_MipCount;
        public uint m_DataSize;
        public GLTextureSettings m_TextureSettings;
        public int m_ColorSpace;
        public ResourceReader image_data;
        public StreamingInfo m_StreamData;

        /// <summary>Whether the fields came from the type tree, the version layout not fitting the object.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public bool ReadFromTypeTree { get; private set; }

        /// <summary>The bytes of one slice, its mip chain included: the image data split evenly over m_Depth.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public int SliceSize => m_Depth > 0 && image_data != null ? image_data.Size / m_Depth : 0;

        public Texture2DArray(ObjectReader reader) : base(reader)
        {
            Exception error = null;
            var fits = false;
            try
            {
                fits = ReadByVersion(reader);
            }
            catch (Exception e)
            {
                error = e;
            }
            if (fits)
            {
                return;
            }
            var read = reader.Position - reader.byteStart;
            if (serializedType?.m_Type?.m_Nodes == null)
            {
                if (error != null)
                {
                    throw new InvalidDataException($"Texture2DArray \"{m_Name}\": the Unity {string.Join(".", version)} layout does not fit, and the file has no type tree", error);
                }
                Logger.Warning($"Texture2DArray \"{m_Name}\": read {read} of its {byteSize} bytes with the Unity {string.Join(".", version)} layout and the file has no type tree, its fields may be wrong");
                return;
            }
            Logger.Verbose($"Texture2DArray \"{m_Name}\": the Unity {string.Join(".", version)} layout does not fit ({(error != null ? error.Message : $"read {read} of {byteSize} bytes")}), reading its type tree");
            ReadTypeTree(reader);
        }

        private bool AtLeast(int major, int minor) => version[0] > major || (version[0] == major && version[1] >= minor);

        // The layout of AssetStudioMod 188ee08 (from AssetRipper): colour space and format moved to the front in 2019,
        // m_UsageMode from 2020.2, m_MipsStripped from 2023.2, the mipmap limit fields after 2023.2. Returns whether
        // the read ended at the object's end; throws when the image data would not fit in the object.
        private bool ReadByVersion(ObjectReader reader)
        {
            if (AtLeast(2019, 0))
            {
                m_ColorSpace = reader.ReadInt32();
                m_Format = (GraphicsFormat)reader.ReadInt32();
            }
            m_Width = reader.ReadInt32();
            m_Height = reader.ReadInt32();
            m_Depth = reader.ReadInt32();
            if (!AtLeast(2019, 0))
            {
                m_Format = (GraphicsFormat)reader.ReadInt32();
            }
            m_MipCount = reader.ReadInt32();
            if (AtLeast(2023, 2))
            {
                var m_MipsStripped = reader.ReadInt32();
            }
            m_DataSize = reader.ReadUInt32();
            m_TextureSettings = new GLTextureSettings(reader);
            if (!AtLeast(2019, 0))
            {
                m_ColorSpace = reader.ReadInt32();
            }
            if (AtLeast(2020, 2))
            {
                var m_UsageMode = reader.ReadInt32();
            }
            var m_IsReadable = reader.ReadBoolean();
            if (AtLeast(2023, 3))
            {
                var m_IgnoreMipmapLimit = reader.ReadBoolean();
                reader.AlignStream();
                var m_MipmapLimitGroupName = reader.ReadAlignedString();
            }
            else
            {
                reader.AlignStream();
            }
            var end = reader.byteStart + reader.byteSize;
            var imageDataSize = reader.ReadInt32();
            var imageDataStart = reader.Position;
            if (imageDataSize < 0 || imageDataSize > end - imageDataStart)
            {
                throw new InvalidDataException($"image data of {imageDataSize} bytes at {imageDataStart - reader.byteStart} does not fit in the object's {reader.byteSize} bytes");
            }
            reader.Position = imageDataStart + imageDataSize;
            reader.AlignStream();
            if (AtLeast(5, 6))
            {
                m_StreamData = new StreamingInfo(reader);
            }
            image_data = !string.IsNullOrEmpty(m_StreamData?.path)
                ? new ResourceReader(m_StreamData.path, assetsFile, m_StreamData.offset, m_StreamData.size)
                : new ResourceReader(reader, imageDataStart, imageDataSize);
            return reader.Position == end;
        }

        private void ReadTypeTree(ObjectReader reader)
        {
            var tree = TypeTreeHelper.ReadType(serializedType.m_Type, reader);
            if (tree["m_Width"] == null || tree["m_Height"] == null || tree["m_Depth"] == null || tree["m_Format"] == null)
            {
                throw new InvalidDataException($"Texture2DArray \"{m_Name}\": its type tree has no size or format");
            }
            m_Width = Convert.ToInt32(tree["m_Width"]);
            m_Height = Convert.ToInt32(tree["m_Height"]);
            m_Depth = Convert.ToInt32(tree["m_Depth"]);
            m_Format = (GraphicsFormat)Convert.ToInt32(tree["m_Format"]);
            m_ColorSpace = Convert.ToInt32(tree["m_ColorSpace"]);
            m_MipCount = Convert.ToInt32(tree["m_MipCount"]);
            m_DataSize = Convert.ToUInt32(tree["m_DataSize"]);
            m_TextureSettings = null;
            if (tree["m_TextureSettings"] is OrderedDictionary settings)
            {
                m_TextureSettings = new GLTextureSettings
                {
                    m_FilterMode = Convert.ToInt32(settings["m_FilterMode"]),
                    m_Aniso = Convert.ToInt32(settings["m_Aniso"]),
                    m_MipBias = Convert.ToSingle(settings["m_MipBias"]),
                    m_WrapMode = Convert.ToInt32(settings["m_WrapU"] ?? settings["m_WrapMode"]),
                };
            }
            m_StreamData = null;
            if (tree["m_StreamData"] is OrderedDictionary stream)
            {
                m_StreamData = new StreamingInfo
                {
                    offset = Convert.ToInt64(stream["offset"]),
                    size = Convert.ToUInt32(stream["size"]),
                    path = stream["path"] as string,
                };
            }
            if (!string.IsNullOrEmpty(m_StreamData?.path))
            {
                image_data = new ResourceReader(m_StreamData.path, assetsFile, m_StreamData.offset, m_StreamData.size);
            }
            else
            {
                // the type tree read copied the data out; it is kept rather than found again in the file
                var data = tree["image data"] as byte[] ?? Array.Empty<byte>();
                image_data = new ResourceReader(new BinaryReader(new MemoryStream(data, false)), 0, data.Length);
            }
            ReadFromTypeTree = true;
        }
    }
}
