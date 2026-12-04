using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AssetStudio
{
    public sealed class MonoBehaviour : Behaviour
    {
        public PPtr<MonoScript> m_Script;
        public string m_Name;

        /// <summary>Where the script's own fields start, after m_Name, counted from the start of the object's data.</summary>
        [JsonIgnore]
        public long FieldsOffset { get; }

        public override string Name => string.IsNullOrEmpty(m_Name) ? m_Script.Name : m_Name;
        public MonoBehaviour(ObjectReader reader) : base(reader)
        {
            m_Script = new PPtr<MonoScript>(reader);
            m_Name = reader.ReadAlignedString();
            FieldsOffset = reader.Position - reader.byteStart;
        }
    }
}
