using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AssetStudio
{
    public sealed class MovieTexture : Texture
    {
        // Null for the placeholders Unity writes from 2019.3 on, which hold no movie
        public byte[] m_MovieData;
        public PPtr<AudioClip> m_AudioClip;

        public MovieTexture(ObjectReader reader) : base(reader)
        {
            // MovieTexture was removed in 2019.3: the class is kept as a placeholder whose objects end after the
            // Texture fields, so reading on ran past the object and it failed to load
            if (version[0] < 2019 || (version[0] == 2019 && version[1] < 3)) //2019.3 down
            {
                var m_Loop = reader.ReadBoolean();
                reader.AlignStream();
                m_AudioClip = new PPtr<AudioClip>(reader);
                m_MovieData = reader.ReadUInt8Array();
            }
        }
    }
}
