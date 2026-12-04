using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Text;

namespace AssetStudio
{
    public sealed class MeshRenderer : Renderer
    {
        public PPtr<Mesh> m_AdditionalVertexStreams;
        public MeshRenderer(ObjectReader reader) : base(reader)
        {
            if (version[0] >= 5) //5.0 and up
            {
                m_AdditionalVertexStreams = new PPtr<Mesh>(reader);
            }
            if (version[0] >= 2020) //2020.1 and up
            {
                var m_EnlightenVertexStream = new PPtr<Mesh>(reader);
            }
        }

        internal MeshRenderer(ObjectReader reader, OrderedDictionary type) : base(reader, type)
        {
            if (type["m_AdditionalVertexStreams"] is OrderedDictionary additionalVertexStreams)
            {
                m_AdditionalVertexStreams = new PPtr<Mesh>(additionalVertexStreams, assetsFile);
            }
        }

        // Field by field, or from the type tree when that does not fit the object (Renderer.Read)
        public static MeshRenderer Read(ObjectReader reader) =>
            Read(reader, r => new MeshRenderer(r), (r, type) => new MeshRenderer(r, type));
    }
}
