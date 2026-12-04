using System;
using System.IO;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // EndianBinaryReader.ReadBytes reads into one array sized by what is left of the stream; it used to copy every
    // 4 KB chunk through a List<byte>, and a bad length grew that list to the end of the stream.
    public class ReadBytesTests
    {
        private static EndianBinaryReader Reader(byte[] bytes) => new EndianBinaryReader(new MemoryStream(bytes));

        [Fact]
        public void ReadsExactlyTheCount_AcrossManyChunks()
        {
            var data = SyntheticUnityFiles.Bytes(100_000, 3);
            var reader = Reader(data);
            reader.Position = 10;

            Assert.Equal(data.AsSpan(10, 70_000).ToArray(), reader.ReadBytes(70_000));
            Assert.Equal(70_010, reader.Position);
        }

        [Fact]
        public void ACountPastTheEnd_ReturnsWhatIsLeft_WithoutAllocatingTheCount()
        {
            var data = SyntheticUnityFiles.Bytes(10, 4);
            var reader = Reader(data);
            reader.Position = 4;

            // int.MaxValue bytes would be a 2 GB allocation
            var before = GC.GetAllocatedBytesForCurrentThread();
            var bytes = reader.ReadBytes(int.MaxValue);
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64 * 1024);
            Assert.Equal(data.AsSpan(4).ToArray(), bytes);
            Assert.Empty(reader.ReadBytes(1));
        }

        [Fact]
        public void APositionPastTheEnd_ReturnsNothing()
        {
            // FileReader's type check seeks to 0x20 in files shorter than that
            var reader = Reader(new byte[8]);
            reader.Position = 0x20;

            Assert.Empty(reader.ReadBytes(6));
        }

        [Fact]
        public void ZeroAndNegativeCounts()
        {
            Assert.Empty(Reader(new byte[4]).ReadBytes(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => Reader(new byte[4]).ReadBytes(-1));
        }

        [Fact]
        public void AStreamWithoutALength_IsReadUpToTheCount()
        {
            var data = SyntheticUnityFiles.Bytes(200_000, 5);
            var reader = new EndianBinaryReader(new ForwardOnlyStream(new MemoryStream(data)));

            Assert.Equal(data.AsSpan(0, 150_000).ToArray(), reader.ReadBytes(150_000));
            Assert.Equal(data.AsSpan(150_000).ToArray(), reader.ReadBytes(int.MaxValue));
        }

        private sealed class ForwardOnlyStream : Stream
        {
            private readonly Stream inner;
            public ForwardOnlyStream(Stream inner) => this.inner = inner;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, Math.Min(count, 1000));
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
