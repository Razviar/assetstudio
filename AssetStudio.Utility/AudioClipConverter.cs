using FMOD;
using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AssetStudio
{
    public class AudioClipConverter
    {
        // FMOD allows 8 System objects in a process at a time, and the GUI's player keeps one. Each conversion
        // makes its own, and exports run in parallel: past the limit, System_Create failed and the clip was not
        // exported. At most this many conversions run at once.
        private const int MaxSystems = 4;
        private static readonly SemaphoreSlim systemSlots = new SemaphoreSlim(MaxSystems, MaxSystems);

        private AudioClip m_AudioClip;

        public AudioClipConverter(AudioClip audioClip)
        {
            m_AudioClip = audioClip;
        }

        public byte[] ConvertToWav()
        {
            return ConvertToWav(m_AudioClip.m_AudioData.GetData(), out _);
        }

        /// <summary>
        /// The clip's audio (audioData, the bytes of m_AudioData) decoded by FMOD and written as a WAV file, or
        /// null with the reason in error. Every FMOD object made here (system, sound, subsound) is released on
        /// every path: a system left open by a clip that failed counted against FMOD's limit, and after a few
        /// such clips no other clip converted.
        /// </summary>
        public byte[] ConvertToWav(byte[] audioData, out string error)
        {
            if (audioData == null || audioData.Length == 0)
            {
                error = "the clip holds no audio data";
                return null;
            }

            systemSlots.Wait();
            FMOD.System system = null;
            Sound sound = null;
            Sound subsound = null;
            try
            {
                var result = Factory.System_Create(out system);
                if (Failed(result, "System_Create", out error))
                    return null;
                result = system.init(1, INITFLAGS.NORMAL, IntPtr.Zero);
                if (Failed(result, "System::init", out error))
                    return null;
                var exinfo = new CREATESOUNDEXINFO();
                exinfo.cbsize = Marshal.SizeOf(exinfo);
                // FMOD reads this many bytes of the array: the bytes read, not m_Size, which a short resource
                // file does not hold
                exinfo.length = (uint)audioData.Length;
                // ACCURATETIME: the length of VBR MP3, AAC and tracker modules (MOD/S3M/XM/IT) is measured, not
                // guessed, so the whole clip is decoded
                result = system.createSound(audioData, MODE.OPENMEMORY | MODE.ACCURATETIME, ref exinfo, out sound);
                if (Failed(result, "System::createSound", out error))
                    return null;
                result = sound.getNumSubSounds(out var numsubsounds);
                if (Failed(result, "Sound::getNumSubSounds", out error))
                    return null;
                if (numsubsounds > 0)
                {
                    result = sound.getSubSound(0, out subsound);
                    if (Failed(result, "Sound::getSubSound", out error))
                        return null;
                    return SoundToWav(subsound, out error);
                }
                return SoundToWav(sound, out error);
            }
            catch (Exception e) when (e is DllNotFoundException || e is TypeInitializationException || e is EntryPointNotFoundException || e is BadImageFormatException)
            {
                error = $"the FMOD library could not be loaded ({e.GetBaseException().Message})";
                return null;
            }
            finally
            {
                Release(subsound);
                Release(sound);
                if (system != null && system.isValid())
                {
                    system.release();
                }
                systemSlots.Release();
            }
        }

        public byte[] SoundToWav(Sound sound)
        {
            return SoundToWav(sound, out _);
        }

        private unsafe byte[] SoundToWav(Sound sound, out string error)
        {
            var result = sound.getFormat(out _, out var format, out int channels, out int bits);
            if (Failed(result, "Sound::getFormat", out error))
                return null;
            result = sound.getDefaults(out var frequency, out _);
            if (Failed(result, "Sound::getDefaults", out error))
                return null;
            result = sound.getLength(out var length, TIMEUNIT.PCMBYTES);
            if (Failed(result, "Sound::getLength", out error))
                return null;
            result = sound.@lock(0, length, out var ptr1, out var ptr2, out var len1, out var len2);
            if (Failed(result, "Sound::lock", out error))
                return null;
            try
            {
                var samples = new ReadOnlySpan<byte>((void*)ptr1, (int)len1);
                return Wav(samples, format, channels, bits, (int)frequency, m_AudioClip.m_BitsPerSample);
            }
            finally
            {
                sound.unlock(ptr1, ptr2, len1, len2);
            }
        }

        /// <summary>
        /// A WAV file of the samples FMOD decoded, in FMOD's format. 16, 24 and 32-bit PCM are written as they
        /// are. FMOD's 8-bit PCM is signed and a WAV's is unsigned: each sample is shifted by 128. Floating point
        /// samples are written as floats when the clip says it has 32 bits per sample, and otherwise as 16-bit
        /// PCM, clamped: both used to be written as 32-bit integers, which play as noise.
        /// </summary>
        public static byte[] Wav(ReadOnlySpan<byte> samples, SOUND_FORMAT format, int channels, int bits, int sampleRate, int clipBitsPerSample)
        {
            const short PcmTag = 1;
            const short FloatTag = 3;
            var tag = PcmTag;
            byte[] buffer;
            switch (format)
            {
                case SOUND_FORMAT.PCM8:
                    bits = 8;
                    buffer = new byte[44 + samples.Length];
                    for (var i = 0; i < samples.Length; i++)
                    {
                        buffer[44 + i] = (byte)(samples[i] ^ 0x80);
                    }
                    break;
                case SOUND_FORMAT.PCMFLOAT when clipBitsPerSample == 32:
                    tag = FloatTag;
                    bits = 32;
                    buffer = new byte[44 + samples.Length];
                    samples.CopyTo(buffer.AsSpan(44));
                    break;
                case SOUND_FORMAT.PCMFLOAT:
                    bits = 16;
                    var count = samples.Length / 4;
                    buffer = new byte[44 + count * 2];
                    for (var i = 0; i < count; i++)
                    {
                        var value = BinaryPrimitives.ReadSingleLittleEndian(samples.Slice(i * 4, 4)) * short.MaxValue;
                        var sample = float.IsNaN(value) ? (short)0 : (short)Math.Clamp(value, short.MinValue, short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(44 + i * 2), sample);
                    }
                    break;
                default:
                    buffer = new byte[44 + samples.Length];
                    samples.CopyTo(buffer.AsSpan(44));
                    break;
            }

            var dataLength = buffer.Length - 44;
            //添加wav头
            Encoding.UTF8.GetBytes("RIFF").CopyTo(buffer, 0);
            BitConverter.GetBytes(dataLength + 36).CopyTo(buffer, 4);
            Encoding.UTF8.GetBytes("WAVEfmt ").CopyTo(buffer, 8);
            BitConverter.GetBytes(16).CopyTo(buffer, 16);
            BitConverter.GetBytes(tag).CopyTo(buffer, 20);
            BitConverter.GetBytes((short)channels).CopyTo(buffer, 22);
            BitConverter.GetBytes(sampleRate).CopyTo(buffer, 24);
            BitConverter.GetBytes(sampleRate * channels * bits / 8).CopyTo(buffer, 28);
            BitConverter.GetBytes((short)(channels * bits / 8)).CopyTo(buffer, 32);
            BitConverter.GetBytes((short)bits).CopyTo(buffer, 34);
            Encoding.UTF8.GetBytes("data").CopyTo(buffer, 36);
            BitConverter.GetBytes(dataLength).CopyTo(buffer, 40);
            return buffer;
        }

        private static bool Failed(RESULT result, string call, out string error)
        {
            error = result == RESULT.OK ? null : $"FMOD {call} returned {result}: {Error.String(result)}";
            return error != null;
        }

        private static void Release(Sound sound)
        {
            if (sound != null && sound.isValid())
            {
                sound.release();
            }
        }

        public string GetExtensionName()
        {
            if (m_AudioClip.version[0] < 5)
            {
                switch (m_AudioClip.m_Type)
                {
                    case FMODSoundType.ACC:
                        return ".m4a";
                    case FMODSoundType.AIFF:
                        return ".aif";
                    case FMODSoundType.IT:
                        return ".it";
                    case FMODSoundType.MOD:
                        return ".mod";
                    case FMODSoundType.MPEG:
                        return ".mp3";
                    case FMODSoundType.OGGVORBIS:
                        return ".ogg";
                    case FMODSoundType.S3M:
                        return ".s3m";
                    case FMODSoundType.WAV:
                        return ".wav";
                    case FMODSoundType.XM:
                        return ".xm";
                    case FMODSoundType.XMA:
                        return ".wav";
                    case FMODSoundType.VAG:
                        return ".vag";
                    case FMODSoundType.AUDIOQUEUE:
                        return ".fsb";
                }

            }
            else
            {
                switch (m_AudioClip.m_CompressionFormat)
                {
                    case AudioCompressionFormat.PCM:
                        return ".fsb";
                    case AudioCompressionFormat.Vorbis:
                        return ".fsb";
                    case AudioCompressionFormat.ADPCM:
                        return ".fsb";
                    case AudioCompressionFormat.MP3:
                        return ".fsb";
                    case AudioCompressionFormat.PSMVAG:
                        return ".fsb";
                    case AudioCompressionFormat.HEVAG:
                        return ".fsb";
                    case AudioCompressionFormat.XMA:
                        return ".fsb";
                    case AudioCompressionFormat.AAC:
                        return ".m4a";
                    case AudioCompressionFormat.GCADPCM:
                        return ".fsb";
                    case AudioCompressionFormat.ATRAC9:
                        return ".fsb";
                }
            }

            return ".AudioClip";
        }

        public bool IsSupport
        {
            get
            {
                if (m_AudioClip.version[0] < 5)
                {
                    switch (m_AudioClip.m_Type)
                    {
                        case FMODSoundType.AIFF:
                        case FMODSoundType.IT:
                        case FMODSoundType.MOD:
                        case FMODSoundType.S3M:
                        case FMODSoundType.XM:
                        case FMODSoundType.XMA:
                        case FMODSoundType.AUDIOQUEUE:
                            return true;
                        default:
                            return false;
                    }
                }
                else
                {
                    switch (m_AudioClip.m_CompressionFormat)
                    {
                        case AudioCompressionFormat.PCM:
                        case AudioCompressionFormat.Vorbis:
                        case AudioCompressionFormat.ADPCM:
                        case AudioCompressionFormat.MP3:
                        case AudioCompressionFormat.XMA:
                            return true;
                        default:
                            return false;
                    }
                }
            }
        }
    }
}
