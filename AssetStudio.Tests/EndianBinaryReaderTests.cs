using System;
using System.IO;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    public class EndianBinaryReaderTests
    {
        private static EndianBinaryReader Reader(EndianType endian, params byte[] bytes) =>
            new EndianBinaryReader(new MemoryStream(bytes), endian);

        [Fact]
        public void ReadsLittleAndBigEndianPrimitives()
        {
            var bytes = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 };
            Assert.Equal(0x04030201, Reader(EndianType.LittleEndian, bytes).ReadInt32());
            Assert.Equal(0x01020304, Reader(EndianType.BigEndian, bytes).ReadInt32());
            Assert.Equal((short)0x0201, Reader(EndianType.LittleEndian, bytes).ReadInt16());
            Assert.Equal(0x0102030405060708L, Reader(EndianType.BigEndian, bytes).ReadInt64());
            Assert.Equal(1.5f, Reader(EndianType.LittleEndian, BitConverter.GetBytes(1.5f)).ReadSingle());
            Assert.Equal(2.25, Reader(EndianType.LittleEndian, BitConverter.GetBytes(2.25)).ReadDouble());
        }

        [Theory]
        [InlineData(EndianType.LittleEndian)]
        [InlineData(EndianType.BigEndian)]
        public void ReadingPastTheEndThrows(EndianType endian)
        {
            // 6 bytes: the first Int32 fits, the second has only 2 bytes left.
            var reader = Reader(endian, 1, 2, 3, 4, 5, 6);
            reader.ReadInt32();
            Assert.Throws<EndOfStreamException>(() => reader.ReadInt32());
        }

        [Fact]
        public void EveryPrimitiveThrowsOnAnEmptyStream()
        {
            Assert.Throws<EndOfStreamException>(() => Reader(EndianType.LittleEndian).ReadInt16());
            Assert.Throws<EndOfStreamException>(() => Reader(EndianType.LittleEndian).ReadUInt16());
            Assert.Throws<EndOfStreamException>(() => Reader(EndianType.LittleEndian).ReadInt32());
            Assert.Throws<EndOfStreamException>(() => Reader(EndianType.LittleEndian).ReadUInt32());
            Assert.Throws<EndOfStreamException>(() => Reader(EndianType.LittleEndian).ReadInt64());
            Assert.Throws<EndOfStreamException>(() => Reader(EndianType.LittleEndian).ReadUInt64());
            Assert.Throws<EndOfStreamException>(() => Reader(EndianType.LittleEndian).ReadSingle());
            Assert.Throws<EndOfStreamException>(() => Reader(EndianType.LittleEndian).ReadDouble());
        }
    }
}
