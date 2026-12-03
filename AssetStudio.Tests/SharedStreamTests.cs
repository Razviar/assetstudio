using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // Every object in an asset file gets its own reader, but all those readers wrap the
    // file's one stream. Parallel export must not let two of them move that stream at once.
    public class SharedStreamTests
    {
        [Fact]
        public void ParallelResourceReadsOnOneSharedStreamReturnTheRightBytes()
        {
            var data = new byte[1 << 20];
            new Random(1234).NextBytes(data);
            var stream = new MemoryStream(data);

            // Eight readers over the same stream, like ObjectReaders of one SerializedFile.
            var readers = Enumerable.Range(0, 8).Select(_ => new BinaryReader(stream)).ToArray();
            var rng = new Random(42);
            var slices = Enumerable.Range(0, 4000).Select(i =>
            {
                var size = rng.Next(1, 4096);
                var offset = rng.Next(0, data.Length - size);
                return (reader: new ResourceReader(readers[i % readers.Length], offset, size), offset, size);
            }).ToArray();

            for (var round = 0; round < 3; round++)
            {
                var wrong = 0;
                Parallel.ForEach(slices, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(4, Environment.ProcessorCount) }, s =>
                {
                    var bytes = s.reader.GetData();
                    if (!bytes.AsSpan().SequenceEqual(data.AsSpan(s.offset, s.size)))
                    {
                        System.Threading.Interlocked.Increment(ref wrong);
                    }
                });
                Assert.Equal(0, wrong);
            }
        }
    }
}
