using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace AssetStudio
{
    /// <summary>
    /// The "Dump (JSON)" export (<see cref="ExportType.DumpJSON"/>): any object as JSON, with the fields its type tree
    /// gives, which are the fields the text dump shows. An object of a file without type trees has none, so it is
    /// written as the JSON export writes it, from the fields its reader class holds.
    /// </summary>
    public static class DumpJson
    {
        public static string Serialize(Object obj)
        {
            var type = obj.serializedType?.m_Type;
            if (type?.m_Nodes?.Count > 0)
            {
                var fields = obj.ToType(type);
                if (fields != null)
                {
                    // As a MonoBehaviour's JSON is written (the Convert export)
                    return JsonConvert.SerializeObject(fields, Formatting.Indented);
                }
            }
            var settings = new JsonSerializerSettings();
            settings.Converters.Add(new StringEnumConverter());
            return JsonConvert.SerializeObject(obj, Formatting.Indented, settings);
        }
    }
}
