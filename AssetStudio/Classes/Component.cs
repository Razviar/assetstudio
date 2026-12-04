using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Text;

namespace AssetStudio
{
    public abstract class Component : EditorExtension
    {
        public PPtr<GameObject> m_GameObject;

        protected Component(ObjectReader reader) : base(reader)
        {
            m_GameObject = new PPtr<GameObject>(reader);
        }

        // From a type tree read of the object (TypeTreeHelper.ReadType)
        protected Component(ObjectReader reader, OrderedDictionary type) : base(reader)
        {
            m_GameObject = new PPtr<GameObject>(type["m_GameObject"] as OrderedDictionary, assetsFile);
        }
    }
}
