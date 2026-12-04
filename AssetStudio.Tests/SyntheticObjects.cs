using System.IO;
using System.Text;

namespace AssetStudio.Tests
{
    // The data of single objects as Unity 2022.3 writes them for a Windows player (little endian, 64-bit PathIDs, no
    // type tree), for SyntheticUnityFiles.AssetsFile. Objects start 8-aligned in that file, so aligning to 4 here
    // aligns them in the file.
    internal static class SyntheticObjects
    {
        public const string Version = "2022.3.62f1";
        public const int AudioClipClass = 83;
        public const int Texture2DClass = 28;
        public const int VideoClipClass = 329;
        public const int MonoBehaviourClass = 114;

        private static void AlignedString(BinaryWriter w, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            w.Write(b.Length);
            w.Write(b);
            Align(w);
        }

        private static void Align(BinaryWriter w)
        {
            while (w.BaseStream.Position % 4 != 0)
                w.Write((byte)0);
        }

        // An AudioClip whose audio is size bytes at offset in the resource file source. With source "", the audio
        // is the inline bytes at the end of the object.
        public static byte[] AudioClip(string name, string source, long offset, long size, AudioCompressionFormat format = AudioCompressionFormat.Vorbis, byte[] inline = null)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            AlignedString(w, name);
            w.Write(1);            // m_LoadType
            w.Write(2);            // m_Channels
            w.Write(44100);        // m_Frequency
            w.Write(16);           // m_BitsPerSample
            w.Write(1.5f);         // m_Length
            w.Write(false);        // m_IsTrackerFormat, then align
            Align(w);
            w.Write(0);            // m_SubsoundIndex
            w.Write(true);         // m_PreloadAudioData
            w.Write(false);        // m_LoadInBackground
            w.Write(false);        // m_Legacy3D, then align
            Align(w);
            AlignedString(w, source);
            w.Write(offset);
            w.Write(size);
            w.Write((int)format);  // m_CompressionFormat
            if (inline != null)
            {
                w.Write(inline);
                Align(w);
            }
            w.Flush();
            return ms.ToArray();
        }

        // A 4x4 RGBA32 Texture2D whose image is size bytes at offset in streamPath, or, with streamPath "", the
        // inline bytes in the object
        public static byte[] Texture2D(string name, string streamPath, long offset, uint size, byte[] inline = null)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            AlignedString(w, name);
            w.Write(0);            // m_ForcedFallbackFormat
            w.Write(false);        // m_DownscaleFallback
            w.Write(false);        // m_IsAlphaChannelOptional, then align
            Align(w);
            w.Write(4);            // m_Width
            w.Write(4);            // m_Height
            w.Write(64);           // m_CompleteImageSize
            w.Write(0);            // m_MipsStripped
            w.Write(4);            // m_TextureFormat: RGBA32
            w.Write(1);            // m_MipCount
            w.Write(false);        // m_IsReadable
            w.Write(false);        // m_IsPreProcessed
            w.Write(false);        // m_IgnoreMasterTextureLimit, then align
            Align(w);
            AlignedString(w, "");  // m_MipmapLimitGroupName
            w.Write(false);        // m_StreamingMipmaps, then align
            Align(w);
            w.Write(0);            // m_StreamingMipmapsPriority
            w.Write(1);            // m_ImageCount
            w.Write(2);            // m_TextureDimension
            w.Write(1);            // m_TextureSettings: m_FilterMode
            w.Write(1);            //   m_Aniso
            w.Write(0f);           //   m_MipBias
            w.Write(1);            //   m_WrapU
            w.Write(1);            //   m_WrapV
            w.Write(1);            //   m_WrapW
            w.Write(0);            // m_LightmapFormat
            w.Write(0);            // m_ColorSpace
            w.Write(0);            // m_PlatformBlob: none
            if (inline != null)
            {
                w.Write(inline.Length); // image data
                w.Write(inline);
                Align(w);
            }
            else
            {
                w.Write(0);            // image data: none, it streams
            }
            w.Write(offset);       // m_StreamData
            w.Write(size);
            AlignedString(w, streamPath);
            w.Flush();
            return ms.ToArray();
        }

        // A VideoClip whose video is size bytes at offset in source
        public static byte[] VideoClip(string name, string source, long offset, long size)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            AlignedString(w, name);
            AlignedString(w, "Assets/Movies/" + name + ".mp4"); // m_OriginalPath
            w.Write(0u);           // m_ProxyWidth
            w.Write(0u);           // m_ProxyHeight
            w.Write(640u);         // Width
            w.Write(360u);         // Height
            w.Write(1u);           // m_PixelAspecRatioNum
            w.Write(1u);           // m_PixelAspecRatioDen
            w.Write(30.0);         // m_FrameRate
            w.Write(90UL);         // m_FrameCount
            w.Write(0);            // m_Format
            w.Write(0);            // m_AudioChannelCount: none, then align
            w.Write(0);            // m_AudioSampleRate: none
            w.Write(0);            // m_AudioLanguage: none
            w.Write(0);            // m_VideoShaders: none
            AlignedString(w, source); // m_ExternalResources
            w.Write(offset);
            w.Write(size);
            w.Write(false);        // m_HasSplitAlpha
            w.Write(false);        // m_sRGB
            Align(w);
            w.Flush();
            return ms.ToArray();
        }

        // A MonoBehaviour named name whose script's fields are the bytes fields, as the script wrote them
        public static byte[] MonoBehaviour(string name, byte[] fields)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(0);            // m_GameObject: m_FileID
            w.Write(0L);           //   m_PathID
            w.Write((byte)1);      // m_Enabled, then align
            Align(w);
            w.Write(0);            // m_Script: m_FileID
            w.Write(0L);           //   m_PathID
            AlignedString(w, name);
            w.Write(fields);
            Align(w);
            w.Flush();
            return ms.ToArray();
        }

        // Script fields: a byte[] (int length, the bytes, align) followed by an int
        public static byte[] ByteArrayFields(byte[] array, int after)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(array.Length);
            w.Write(array);
            Align(w);
            w.Write(after);
            w.Flush();
            return ms.ToArray();
        }
    }
}
