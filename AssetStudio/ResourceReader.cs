using System.IO;

namespace AssetStudio
{
    public class ResourceReader
    {
        private bool needSearch;
        private string path;
        private SerializedFile assetsFile;
        private long offset;
        private long size;
        private BinaryReader reader;

        public int Size { get => (int)size; }

        private ClassIDType type;

        /// <param name="type">The class whose data this is. From Unity 6000.6 a path can be "cah:/" and a name with
        /// no extension: audio and video data are then in the name's .resource file, the rest in its .resS file.</param>
        public ResourceReader(string path, SerializedFile assetsFile, long offset, long size, ClassIDType type = ClassIDType.UnknownType)
        {
            needSearch = true;
            this.path = path;
            this.assetsFile = assetsFile;
            this.offset = offset;
            this.size = size;
            this.type = type;
        }

        internal static string[] CandidateNames(string path, ClassIDType type)
        {
            var name = Path.GetFileName(path);
            if (!path.StartsWith("cah:/", System.StringComparison.OrdinalIgnoreCase) || Path.HasExtension(name))
            {
                return new[] { name };
            }
            return type == ClassIDType.AudioClip || type == ClassIDType.VideoClip
                ? new[] { name + ".resource", name + ".resS", name }
                : new[] { name + ".resS", name + ".resource", name };
        }

        public ResourceReader(BinaryReader reader, long offset, long size)
        {
            this.reader = reader;
            this.offset = offset;
            this.size = size;
        }

        private ResourceReader(ResourceReader source, long start, long length)
        {
            needSearch = source.needSearch;
            path = source.path;
            assetsFile = source.assetsFile;
            reader = source.reader;
            offset = source.offset + start;
            size = length;
        }

        /// <summary>
        /// A reader of <paramref name="length"/> bytes of this one's data from <paramref name="start"/> (counted from
        /// the start of this one's data), in the same file or stream: one slice of a Texture2DArray.
        /// </summary>
        public ResourceReader Slice(long start, long length)
        {
            if (start < 0 || length < 0 || start + length > size)
            {
                throw new System.ArgumentOutOfRangeException(nameof(start), $"bytes {start} to {start + length} are not within the {size} bytes of the data");
            }
            return new ResourceReader(this, start, length);
        }

        private BinaryReader GetReader()
        {
            if (needSearch)
            {
                var names = CandidateNames(path, type);
                foreach (var resourceFileName in names)
                {
                    if (assetsFile.assetsManager.resourceFileReaders.TryGetValue(resourceFileName, out reader))
                    {
                        needSearch = false;
                        return reader;
                    }
                }
                var assetsFileDirectory = Path.GetDirectoryName(assetsFile.fullName);
                foreach (var resourceFileName in names)
                {
                    var resourceFilePath = Path.Combine(assetsFileDirectory, resourceFileName);
                    if (!File.Exists(resourceFilePath))
                    {
                        var findFiles = Directory.GetFiles(assetsFileDirectory, resourceFileName, SearchOption.AllDirectories);
                        if (findFiles.Length > 0)
                        {
                            resourceFilePath = findFiles[0];
                        }
                    }
                    if (File.Exists(resourceFilePath))
                    {
                        needSearch = false;
                        reader = new BinaryReader(File.OpenRead(resourceFilePath));
                        assetsFile.assetsManager.resourceFileReaders.TryAdd(resourceFileName, reader);
                        return reader;
                    }
                }
                throw new FileNotFoundException($"Can't find the resource file {names[0]}");
            }
            else
            {
                return reader;
            }
        }

        public byte[] GetData()
        {
            var binaryReader = GetReader();
            lock (binaryReader.BaseStream)  // objects of one file share this stream: lock the stream, not the reader
            {
                binaryReader.BaseStream.Position = offset;
                return binaryReader.ReadBytes((int)size);
            }
        }

        public void GetData(byte[] buff)
        {
            var binaryReader = GetReader();
            lock (binaryReader.BaseStream)  // objects of one file share this stream: lock the stream, not the reader
            {
                binaryReader.BaseStream.Position = offset;
                binaryReader.Read(buff, 0, (int)size);
            }
        }

        public void WriteData(string path)
        {
            var binaryReader = GetReader();
            lock (binaryReader.BaseStream)  // objects of one file share this stream: lock the stream, not the reader
            {
                binaryReader.BaseStream.Position = offset;
                using (var writer = File.Create(path))
                {
                    binaryReader.BaseStream.CopyTo(writer, size);
                }
            }
        }
    }
}
