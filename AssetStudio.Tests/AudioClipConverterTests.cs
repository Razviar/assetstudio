using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using AssetStudio;
using AssetStudio.CLI;
using FMOD;
using Xunit;
using static AssetStudio.Tests.SyntheticUnityFiles;

namespace AssetStudio.Tests
{
    // AudioClip to WAV. FMOD's native library is not next to the tests: what is tested here runs without it (the WAV
    // written from FMOD's samples, and what an export does when FMOD cannot convert a clip). The exports set the
    // CLI's static state and read the log, so they run on their own.
    [Collection(nameof(CommandLineTests))]
    public class AudioClipConverterTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "assetstudio-audio-" + Guid.NewGuid().ToString("N"));

        public AudioClipConverterTests() => Directory.CreateDirectory(root);

        public void Dispose()
        {
            ExportPaths.Reset();
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
        }

        private static byte[] Header(int dataLength, short tag, short channels, int rate, short bits)
        {
            var h = new byte[44];
            Encoding.ASCII.GetBytes("RIFF").CopyTo(h, 0);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(4), dataLength + 36);
            Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(h, 8);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(16), 16);
            BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(20), tag);
            BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(22), channels);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(24), rate);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(28), rate * channels * bits / 8);
            BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(32), (short)(channels * bits / 8));
            BinaryPrimitives.WriteInt16LittleEndian(h.AsSpan(34), bits);
            Encoding.ASCII.GetBytes("data").CopyTo(h, 36);
            BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(40), dataLength);
            return h;
        }

        private static byte[] Floats(params float[] values)
        {
            var bytes = new byte[values.Length * 4];
            for (var i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
            return bytes;
        }

        [Fact]
        public void Wav_Pcm16_IsTheSamplesUnderAPcmHeader_AsBefore()
        {
            var samples = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
            var wav = AudioClipConverter.Wav(samples, SOUND_FORMAT.PCM16, 2, 16, 44100, 16);
            Assert.Equal(Header(8, 1, 2, 44100, 16).Concat(samples), wav);
        }

        [Fact]
        public void Wav_Pcm8_SignedSamplesBecomeUnsigned()
        {
            // FMOD's 8-bit PCM is signed; a WAV's is unsigned, with silence at 128
            var samples = new byte[] { 0x00, 0x7F, 0x80, 0xFF };
            var wav = AudioClipConverter.Wav(samples, SOUND_FORMAT.PCM8, 1, 8, 22050, 0);
            Assert.Equal(Header(4, 1, 1, 22050, 8), wav.Take(44));
            Assert.Equal(new byte[] { 0x80, 0xFF, 0x00, 0x7F }, wav.Skip(44));
        }

        [Fact]
        public void Wav_FloatSamples_OfA16BitClip_BecomeClampedPcm16()
        {
            var wav = AudioClipConverter.Wav(Floats(0f, 0.5f, -1f, 1.5f, -2f, float.NaN), SOUND_FORMAT.PCMFLOAT, 1, 32, 48000, 16);
            Assert.Equal(Header(12, 1, 1, 48000, 16), wav.Take(44));
            var pcm = Enumerable.Range(0, 6).Select(i => BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(44 + i * 2))).ToArray();
            Assert.Equal(new short[] { 0, 16383, -32767, 32767, -32768, 0 }, pcm);
        }

        [Fact]
        public void Wav_FloatSamples_OfAClipWithNoBitDepth_BecomePcm16()
        {
            // Clips from before Unity 5 have no m_BitsPerSample
            var wav = AudioClipConverter.Wav(Floats(0.25f, -0.25f), SOUND_FORMAT.PCMFLOAT, 2, 32, 44100, 0);
            Assert.Equal(Header(4, 1, 2, 44100, 16), wav.Take(44));
        }

        [Fact]
        public void Wav_FloatSamples_OfA32BitClip_StayFloats()
        {
            var samples = Floats(0.25f, -0.75f);
            var wav = AudioClipConverter.Wav(samples, SOUND_FORMAT.PCMFLOAT, 1, 32, 44100, 32);
            Assert.Equal(Header(8, 3, 1, 44100, 32).Concat(samples), wav);
        }

        private (AssetsManager manager, AudioClip clip) LoadClip(string name, byte[] audio)
        {
            var path = Path.Combine(root, "level0");
            var resource = new byte[16].Concat(audio).ToArray();
            File.WriteAllBytes(path + ".resource", resource);
            File.WriteAllBytes(path, AssetsFile(SyntheticObjects.Version, null, new SerializedObject
            {
                PathID = 1,
                ClassID = SyntheticObjects.AudioClipClass,
                Data = SyntheticObjects.AudioClip(name, "level0.resource", 16, audio.Length),
            }));
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };
            manager.LoadFiles(path);
            return (manager, Assert.Single(Assert.Single(manager.assetsFileList).Objects.OfType<AudioClip>()));
        }

        [Fact]
        public void ConvertToWav_OfDataFmodCannotDecode_FailsWithAReason_AndGivesItsFmodSlotBack()
        {
            var notAudio = Encoding.ASCII.GetBytes("this is not an FSB, an Ogg or anything FMOD reads");
            var (manager, clip) = LoadClip("voice", notAudio);
            var converter = new AudioClipConverter(clip);

            Assert.Null(converter.ConvertToWav(Array.Empty<byte>(), out var empty));
            Assert.Contains("no audio data", empty);

            // A slot (or an FMOD system) kept by a failed clip stopped every later conversion: more failures than
            // there are slots must all finish
            var run = Task.Run(() =>
            {
                for (var i = 0; i < 12; i++)
                {
                    Assert.Null(converter.ConvertToWav(notAudio, out var error));
                    Assert.False(string.IsNullOrEmpty(error));
                }
            });
            Assert.True(run.Wait(TimeSpan.FromSeconds(60)), "a failed conversion kept its FMOD slot");
            manager.Clear();
        }

        [Fact]
        public void ExportAudioClip_ThatFmodCannotConvert_WritesTheClipsOwnData_AndSaysWhichClip()
        {
            var notAudio = Encoding.ASCII.GetBytes("FSB5 in name only: not audio FMOD can decode");
            var (manager, clip) = LoadClip("Battle Theme", notAudio);
            var output = Path.Combine(root, "out") + Path.DirectorySeparatorChar;
            Studio.FileNameFormat = FileNameFormat.Name;
            Studio.AllowDuplicates = false;
            Studio.OverwriteExisting = false;
            ExportPaths.Reset();

            using (var log = new LogCapture())
            {
                // Vorbis is converted with convertAudio on (the default): the conversion fails, and the export used
                // to write nothing and log nothing
                Assert.True(Exporter.ExportAudioClip(new AssetItem(clip), output));
                Assert.Contains(log.Of(LoggerEvent.Warning), m => m.Contains("\"Battle Theme\"") && m.Contains("WAV") && m.Contains(".fsb"));
            }
            Assert.Equal(notAudio, File.ReadAllBytes(Path.Combine(output, "Battle Theme.fsb")));
            Assert.False(File.Exists(Path.Combine(output, "Battle Theme.wav")));
            manager.Clear();
        }
    }
}
