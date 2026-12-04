using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AssetStudio
{
    public class EndianBinaryReader : BinaryReader
    {
        private readonly byte[] buffer;

        public EndianType Endian;

        public EndianBinaryReader(Stream stream, EndianType endian = EndianType.BigEndian, bool leaveOpen = false) : base(stream, Encoding.UTF8, leaveOpen)
        {
            Endian = endian;
            buffer = new byte[8];
        }

        public long Position
        {
            get => BaseStream.Position;
            set => BaseStream.Position = value;
        }

        public long Length => BaseStream.Length;
        public long Remaining => Length - Position;

        // Reads exactly count bytes into the primitive buffer through the virtual Read
        // (so ObjectReader's bounds check applies). A short read means the end of the
        // stream: throw like BinaryReader does, instead of decoding stale buffer bytes.
        private void FillPrimitiveBuffer(int count)
        {
            var offset = 0;
            while (offset < count)
            {
                var read = Read(buffer, offset, count - offset);
                if (read == 0)
                {
                    throw new EndOfStreamException("Unable to read beyond the end of the stream.");
                }
                offset += read;
            }
        }

        public override short ReadInt16()
        {
            FillPrimitiveBuffer(2);
            if (Endian == EndianType.BigEndian)
            {
                return BinaryPrimitives.ReadInt16BigEndian(buffer);
            }
            return BinaryPrimitives.ReadInt16LittleEndian(buffer);
        }

        public override int ReadInt32()
        {
            FillPrimitiveBuffer(4);
            if (Endian == EndianType.BigEndian)
            {
                return BinaryPrimitives.ReadInt32BigEndian(buffer);
            }
            return BinaryPrimitives.ReadInt32LittleEndian(buffer);
        }

        public override long ReadInt64()
        {
            FillPrimitiveBuffer(8);
            if (Endian == EndianType.BigEndian)
            {
                return BinaryPrimitives.ReadInt64BigEndian(buffer);
            }
            return BinaryPrimitives.ReadInt64LittleEndian(buffer);
        }

        public override ushort ReadUInt16()
        {
            FillPrimitiveBuffer(2);
            if (Endian == EndianType.BigEndian)
            {
                return BinaryPrimitives.ReadUInt16BigEndian(buffer);
            }
            return BinaryPrimitives.ReadUInt16LittleEndian(buffer);
        }

        public override uint ReadUInt32()
        {
            FillPrimitiveBuffer(4);
            if (Endian == EndianType.BigEndian)
            {
                return BinaryPrimitives.ReadUInt32BigEndian(buffer);
            }
            return BinaryPrimitives.ReadUInt32LittleEndian(buffer);
        }

        public override ulong ReadUInt64()
        {
            FillPrimitiveBuffer(8);
            if (Endian == EndianType.BigEndian)
            {
                return BinaryPrimitives.ReadUInt64BigEndian(buffer);
            }
            return BinaryPrimitives.ReadUInt64LittleEndian(buffer);
        }

        public override float ReadSingle()
        {
            FillPrimitiveBuffer(4);
            if (Endian == EndianType.BigEndian)
            {
                return BinaryPrimitives.ReadSingleBigEndian(buffer);
            }
            return BinaryPrimitives.ReadSingleLittleEndian(buffer);
        }

        public override double ReadDouble()
        {
            FillPrimitiveBuffer(8);
            if (Endian == EndianType.BigEndian)
            {
                return BinaryPrimitives.ReadDoubleBigEndian(buffer);
            }
            return BinaryPrimitives.ReadDoubleLittleEndian(buffer);
        }
        // As BinaryReader.ReadBytes: up to count bytes, fewer at the end of the stream. A count larger than
        // what is left (a bad length read from a file) is cut to what is left before anything is allocated,
        // and the bytes are read into one array. Reads go through the virtual Read, so ObjectReader's bounds
        // check still throws for a read past the end of its object.
        public override byte[] ReadBytes(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count);
            if (count == 0)
            {
                return Array.Empty<byte>();
            }

            if (!BaseStream.CanSeek)
            {
                return ReadBytesUnknownLength(count);
            }

            var left = Remaining;
            if (left <= 0)
            {
                return Array.Empty<byte>();
            }
            if (count > left)
            {
                count = (int)left;
            }

            var result = new byte[count];
            var offset = 0;
            while (offset < count)
            {
                var n = Read(result, offset, count - offset);
                if (n == 0)
                {
                    break;
                }
                offset += n;
            }
            if (offset < count)
            {
                Array.Resize(ref result, offset);
            }
            return result;
        }

        // A stream without a length: read in chunks, so a bad count cannot allocate more than the stream holds
        private byte[] ReadBytesUnknownLength(int count)
        {
            var chunk = ArrayPool<byte>.Shared.Rent(0x10000);
            try
            {
                using var result = new MemoryStream();
                while (count > 0)
                {
                    var n = Read(chunk, 0, Math.Min(count, chunk.Length));
                    if (n == 0)
                    {
                        break;
                    }
                    result.Write(chunk, 0, n);
                    count -= n;
                }
                return result.ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(chunk);
            }
        }

        public void AlignStream()
        {
            AlignStream(4);
        }

        public void AlignStream(int alignment)
        {
            var pos = Position;
            var mod = pos % alignment;
            if (mod != 0)
            {
                Position += alignment - mod;
            }
        }

        public string ReadAlignedString()
        {
            var result = "";
            var length = ReadInt32();
            if (length > 0 && length <= Remaining)
            {
                var stringData = ReadBytes(length);
                result = Encoding.UTF8.GetString(stringData);
            }
            AlignStream();
            return result;
        }

        public string ReadStringToNull(int maxLength = 32767)
        {
            var bytes = new List<byte>();
            int count = 0;
            while (Remaining > 0 && count < maxLength)
            {
                var b = ReadByte();
                if (b == 0)
                {
                    break;
                }
                bytes.Add(b);
                count++;
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        public Quaternion ReadQuaternion()
        {
            return new Quaternion(ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());
        }

        public Vector2 ReadVector2()
        {
            return new Vector2(ReadSingle(), ReadSingle());
        }

        public Vector4 ReadVector4()
        {
            return new Vector4(ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());
        }

        public Color ReadColor4()
        {
            return new Color(ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());
        }

        public Matrix4x4 ReadMatrix()
        {
            return new Matrix4x4(ReadSingleArray(16));
        }

        public Float ReadFloat()
        {
            return new Float(ReadSingle());
        }

        public int ReadMhyInt()
        {
            var buffer = ReadBytes(6);
            return buffer[2] | (buffer[4] << 8) | (buffer[0] << 0x10) | (buffer[5] << 0x18);
        }

        public uint ReadMhyUInt()
        {
            var buffer = ReadBytes(7);
            return (uint)(buffer[1] | (buffer[6] << 8) | (buffer[3] << 0x10) | (buffer[2] << 0x18));
        }

        public string ReadMhyString()
        {
            var pos = BaseStream.Position;
            var str = ReadStringToNull();
            BaseStream.Position += 0x105 - (BaseStream.Position - pos);
            return str;
        }

        internal T[] ReadArray<T>(Func<T> del, int length)
        {
            if (length < 0x1000)
            {
                var array = new T[length];
                for (int i = 0; i < length; i++)
                {
                    array[i] = del();
                }
                return array;
            }
            else
            {
                var list = new List<T>();
                for (int i = 0; i < length; i++)
                {
                    list.Add(del());
                }
                return list.ToArray();
            }
        }

        public bool[] ReadBooleanArray(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadBoolean, length);
        }

        public byte[] ReadUInt8Array(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadBytes(length);
        }

        public short[] ReadInt16Array(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadInt16, length);
        }

        public ushort[] ReadUInt16Array(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadUInt16, length);
        }

        public int[] ReadInt32Array(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadInt32, length);
        }

        public uint[] ReadUInt32Array(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadUInt32, length);
        }

        public uint[][] ReadUInt32ArrayArray(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(() => ReadUInt32Array(), length);
        }

        public float[] ReadSingleArray(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadSingle, length);
        }

        public string[] ReadStringArray(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadAlignedString, length);
        }

        public Vector2[] ReadVector2Array(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadVector2, length);
        }

        public Vector4[] ReadVector4Array(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadVector4, length);
        }

        public Matrix4x4[] ReadMatrixArray(int length = -1)
        {
            if (length == -1)
            {
                length = ReadInt32();
            }
            return ReadArray(ReadMatrix, length);
        }
    }
}
