using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;

namespace AssetStudio
{
    public enum DumpNodeKind
    {
        /// <summary>A number, string, bool, char or null.</summary>
        Value,
        /// <summary>A class: its fields are the children.</summary>
        Class,
        /// <summary>A vector, array or TypelessData: its elements are the children, [0], [1]...</summary>
        Array,
        /// <summary>A map: its pairs are the children.</summary>
        Map,
        /// <summary>One pair of a map: first and second.</summary>
        Pair,
    }

    /// <summary>
    /// One line of the GUI's dump tree: a field of an object as <see cref="TypeTreeHelper.ReadType(TypeTree, ObjectReader)"/>
    /// reads it, with its name, its type from the type tree's nodes and its value. A node makes its children only
    /// when asked, a page at a time (<see cref="Children"/>), so an array of a million elements costs nothing until
    /// it is opened, and then only the page shown. The text dump is <see cref="TypeTreeHelper.ReadTypeString"/>, and
    /// nothing here changes it.
    /// </summary>
    public sealed class DumpNode
    {
        /// <summary>How many children the GUI shows at a time; the rest wait behind a "more" line.</summary>
        public const int PageSize = 1000;

        /// <summary>Longest value shown on a line. Copying the value gives all of it.</summary>
        public const int MaxValueLength = 256;

        // The field's own nodes, its node first (as TypeTreeHelper's GetNodes gives them); null when the field has no
        // node: an object without a type tree, or a [SerializeReference] entry's data, whose tree is elsewhere
        private readonly List<TypeTreeNode> nodes;
        private readonly Func<int, long, string> resolvePPtr;
        private object[] keys;
        private Dictionary<string, int> memberIndex;

        /// <summary>The field's name, or [n] for an element.</summary>
        public string Name { get; }
        /// <summary>The field's type in the type tree (int, string, PPtr&lt;Material&gt;, vector...), or null when not known.</summary>
        public string Type { get; }
        /// <summary>The value read: a primitive, a string, an OrderedDictionary, a list...</summary>
        public object Value { get; }
        public DumpNodeKind Kind { get; }
        /// <summary>The number of children: fields, elements or pairs.</summary>
        public int Count { get; }
        /// <summary>For a PPtr, what it points to ("name (Type)"), when that is loaded.</summary>
        public string Target { get; }

        public bool HasChildren => Count > 0;

        private DumpNode(string name, object value, List<TypeTreeNode> nodes, Func<int, long, string> resolvePPtr)
        {
            Name = name;
            Value = value;
            this.nodes = nodes != null && nodes.Count > 0 ? nodes : null;
            this.resolvePPtr = resolvePPtr;
            Type = this.nodes?[0].m_Type;
            switch (value)
            {
                case OrderedDictionary dict:
                    Kind = DumpNodeKind.Class;
                    Count = dict.Count;
                    Target = PPtrTarget(dict);
                    break;
                case IList<KeyValuePair<object, object>> map:
                    Kind = DumpNodeKind.Map;
                    Count = map.Count;
                    break;
                case KeyValuePair<object, object>:
                    Kind = DumpNodeKind.Pair;
                    Count = 2;
                    break;
                case IList list:
                    Kind = DumpNodeKind.Array;
                    Count = list.Count;
                    break;
                default:
                    Kind = DumpNodeKind.Value;
                    break;
            }
        }

        /// <summary>
        /// The tree of an object read through its type tree: <paramref name="obj"/> is what ReadType gave for
        /// <paramref name="typeTree"/>. <paramref name="resolvePPtr"/> names what a PPtr points to (see
        /// <see cref="TargetsIn"/>); without it, PPtrs show only their file and path IDs.
        /// </summary>
        public static DumpNode FromType(string name, OrderedDictionary obj, TypeTree typeTree, Func<int, long, string> resolvePPtr = null)
        {
            return new DumpNode(name, obj, typeTree?.m_Nodes, resolvePPtr);
        }

        /// <summary>
        /// The tree of a value without a type tree (types not known): an OrderedDictionary, a list or a primitive,
        /// or a JSON token, as the text dump shows an object that has no type tree.
        /// </summary>
        public static DumpNode FromValue(string name, object value, Func<int, long, string> resolvePPtr = null)
        {
            return new DumpNode(name, value is JToken token ? FromJson(token) : value, null, resolvePPtr);
        }

        // JSON objects become OrderedDictionaries and arrays lists, so they show as a type tree's values do
        private static object FromJson(JToken token)
        {
            switch (token)
            {
                case JObject obj:
                    var dict = new OrderedDictionary();
                    foreach (var property in obj.Properties())
                        dict[property.Name] = FromJson(property.Value);
                    return dict;
                case JArray array:
                    var list = new List<object>(array.Count);
                    foreach (var item in array)
                        list.Add(FromJson(item));
                    return list;
                case JValue value:
                    return value.Value;
                default:
                    return token?.ToString();
            }
        }

        /// <summary>
        /// Names what a PPtr of an object of <paramref name="file"/> points to: "name (Type)", the type alone for an
        /// object without a name, or null when the PPtr is null or its target is not loaded.
        /// </summary>
        public static Func<int, long, string> TargetsIn(SerializedFile file)
        {
            if (file == null)
                return null;
            return (fileID, pathID) =>
            {
                if (pathID == 0)
                    return null;
                try
                {
                    if (new PPtr<Object>(fileID, pathID, file).TryGet(out var target))
                        return string.IsNullOrEmpty(target.Name) ? target.type.ToString() : $"{target.Name} ({target.type})";
                }
                catch (Exception e)
                {
                    Logger.Verbose($"PPtr {fileID}:{pathID} of {file.fileName} not resolved: {e.Message}");
                }
                return null;
            };
        }

        /// <summary>The children from <paramref name="start"/> on, at most <paramref name="count"/> of them.</summary>
        public IReadOnlyList<DumpNode> Children(int start = 0, int count = int.MaxValue)
        {
            var end = (int)Math.Min((long)Count, (long)Math.Max(0, start) + Math.Max(0, count));
            var children = new List<DumpNode>(Math.Max(0, end - start));
            for (int i = Math.Max(0, start); i < end; i++)
                children.Add(Child(i));
            return children;
        }

        private DumpNode Child(int index)
        {
            switch (Kind)
            {
                case DumpNodeKind.Class:
                    {
                        var dict = (OrderedDictionary)Value;
                        if (keys == null)
                        {
                            keys = new object[dict.Count];
                            dict.Keys.CopyTo(keys, 0);
                        }
                        var name = keys[index]?.ToString() ?? string.Empty;
                        return new DumpNode(name, dict[index], MemberNodes(name), resolvePPtr);
                    }
                case DumpNodeKind.Array:
                    return new DumpNode($"[{index}]", ((IList)Value)[index], ElementNodes(), resolvePPtr);
                case DumpNodeKind.Map:
                    {
                        var pairNodes = nodes != null && nodes.Count > 3 && nodes[1].m_Type == "Array" ? Subtree(nodes, 3) : null;
                        return new DumpNode($"[{index}]", ((IList<KeyValuePair<object, object>>)Value)[index], pairNodes, resolvePPtr);
                    }
                case DumpNodeKind.Pair:
                    {
                        // A pair's nodes: pair data, then first and second with their own nodes
                        var pair = (KeyValuePair<object, object>)Value;
                        var first = nodes != null && nodes.Count > 1 ? Subtree(nodes, 1) : null;
                        if (index == 0)
                            return new DumpNode("first", pair.Key, first, resolvePPtr);
                        var second = first != null && nodes.Count > 1 + first.Count ? Subtree(nodes, 1 + first.Count) : null;
                        return new DumpNode("second", pair.Value, second, resolvePPtr);
                    }
                default:
                    throw new InvalidOperationException($"{Name} has no children");
            }
        }

        // A class's member of that name, among the class node's direct children
        private List<TypeTreeNode> MemberNodes(string name)
        {
            if (nodes == null)
                return null;
            if (memberIndex == null)
            {
                memberIndex = new Dictionary<string, int>();
                var level = nodes[0].m_Level + 1;
                for (int i = 1; i < nodes.Count; i++)
                {
                    if (nodes[i].m_Level == level)
                        memberIndex.TryAdd(nodes[i].m_Name, i);
                }
            }
            return memberIndex.TryGetValue(name, out var index) ? Subtree(nodes, index) : null;
        }

        // An element's nodes: a vector's are under its Array (vector, Array, size, data), TypelessData's after its size
        private List<TypeTreeNode> ElementNodes()
        {
            if (nodes == null)
                return null;
            if (nodes.Count > 3 && nodes[1].m_Type == "Array")
                return Subtree(nodes, 3);
            if (nodes[0].m_Type == "TypelessData" && nodes.Count > 2)
                return Subtree(nodes, 2);
            return null;
        }

        private static List<TypeTreeNode> Subtree(List<TypeTreeNode> nodes, int index)
        {
            var subtree = new List<TypeTreeNode> { nodes[index] };
            var level = nodes[index].m_Level;
            for (int i = index + 1; i < nodes.Count && nodes[i].m_Level > level; i++)
                subtree.Add(nodes[i]);
            return subtree;
        }

        private string PPtrTarget(OrderedDictionary dict)
        {
            // A PPtr is a class of two fields, m_FileID and m_PathID (in a JSON dump, too, where the type is not known)
            if (resolvePPtr == null || dict.Count != 2 || (Type != null && !Type.StartsWith("PPtr<", StringComparison.Ordinal)))
                return null;
            if (!dict.Contains("m_FileID") || !dict.Contains("m_PathID"))
                return null;
            try
            {
                var fileID = Convert.ToInt32(dict["m_FileID"], CultureInfo.InvariantCulture);
                var pathID = Convert.ToInt64(dict["m_PathID"], CultureInfo.InvariantCulture);
                return resolvePPtr(fileID, pathID);
            }
            catch (Exception e) when (e is FormatException || e is InvalidCastException || e is OverflowException)
            {
                return null;
            }
        }

        /// <summary>
        /// The line shown: "m_Width (int) = 512", "m_Name (string) = \"Hero\"", "m_Items (vector, 3 items)",
        /// "m_Script (PPtr&lt;MonoScript&gt;) -> Hero (MonoScript)". The type is left out when not known.
        /// </summary>
        public string Text
        {
            get
            {
                var type = Type;
                switch (Kind)
                {
                    case DumpNodeKind.Value:
                        return $"{Name}{Parenthesized(type)} = {Shorten(FormatValue(Value, quoted: true))}";
                    case DumpNodeKind.Array:
                    case DumpNodeKind.Map:
                        var items = Count == 1 ? "1 item" : $"{Count.ToString("N0", CultureInfo.InvariantCulture)} items";
                        return $"{Name} ({(type != null ? type + ", " : string.Empty)}{items})";
                    default:
                        return Target != null ? $"{Name}{Parenthesized(type)} -> {Target}" : $"{Name}{Parenthesized(type)}";
                }
            }
        }

        /// <summary>The whole value as text, for copying: a string without quotes, a PPtr's target; null for other containers.</summary>
        public string ValueText => Kind == DumpNodeKind.Value ? FormatValue(Value, quoted: false) : Target;

        public override string ToString() => Text;

        private static string Parenthesized(string type) => type != null ? $" ({type})" : string.Empty;

        // As the text dump writes values (en-US numbers, True/False); strings in quotes, line breaks and other control
        // characters escaped so a value stays on its line
        private static string FormatValue(object value, bool quoted)
        {
            switch (value)
            {
                case null:
                    return "null";
                case string s:
                    return quoted ? $"\"{Escape(s)}\"" : s;
                case char c:
                    return quoted ? Escape(c.ToString()) : c.ToString();
                case IFormattable formattable:
                    return formattable.ToString(null, CultureInfo.InvariantCulture);
                default:
                    return value.ToString();
            }
        }

        private static string Escape(string s)
        {
            StringBuilder sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                var c = s[i];
                string escaped = c switch
                {
                    '\r' => "\\r",
                    '\n' => "\\n",
                    '\t' => "\\t",
                    '\0' => "\\0",
                    _ when char.IsControl(c) => $"\\u{(int)c:X4}",
                    _ => null,
                };
                if (escaped == null)
                {
                    sb?.Append(c);
                    continue;
                }
                sb ??= new StringBuilder(s, 0, i, s.Length + 8);
                sb.Append(escaped);
            }
            return sb?.ToString() ?? s;
        }

        private static string Shorten(string text) =>
            text.Length > MaxValueLength ? text.Substring(0, MaxValueLength) + "..." : text;
    }
}
