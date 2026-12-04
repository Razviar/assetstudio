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
    }
}
