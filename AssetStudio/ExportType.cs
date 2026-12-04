namespace AssetStudio
{
    public enum ExportType
    {
        Convert,
        Raw,
        Dump,
        JSON,
        /// <summary>Any object's type-tree fields as JSON: the Dump export's content in JSON (see <see cref="DumpJson"/>).</summary>
        DumpJSON
    }
}
