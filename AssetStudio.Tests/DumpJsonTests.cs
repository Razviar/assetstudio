using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetStudio;
using AssetStudio.CLI;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Xunit;
using static AssetStudio.Tests.SyntheticUnityFiles;

namespace AssetStudio.Tests
{
    // --export_type DumpJSON / Export > Dump (JSON): any object's type-tree fields as JSON. Program.Run sets static
    // state, so these share the collection of CommandLineTests, which runs on its own.
    [Collection(nameof(CommandLineTests))]
    public class DumpJsonTests : IDisposable
    {
        private const int Align = 0x4000;
        private const int TextAssetClass = 49;
        private const int MonoBehaviourClass = 114;
        private readonly string dir = Path.Combine(Path.GetTempPath(), "assetstudio-dumpjson-" + Guid.NewGuid().ToString("N"));
        private AssetsManager manager;

        public DumpJsonTests() => Directory.CreateDirectory(dir);

        public void Dispose()
        {
            manager?.Clear();
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
        }

        private static TypeTreeNode Node(int level, string type, string name, int metaFlag = 0, int byteSize = 0) =>
            new() { m_Level = level, m_Type = type, m_Name = name, m_MetaFlag = metaFlag, m_ByteSize = byteSize };

        private static IEnumerable<TypeTreeNode> StringField(int level, string name) => new[]
        {
            Node(level, "string", name),
            Node(level + 1, "Array", "Array", Align),
            Node(level + 2, "int", "size", byteSize: 4),
            Node(level + 2, "char", "data", byteSize: 1),
        };

        private static IEnumerable<TypeTreeNode> PPtrField(int level, string type, string name) => new[]
        {
            Node(level, $"PPtr<{type}>", name),
            Node(level + 1, "int", "m_FileID", byteSize: 4),
            Node(level + 1, "SInt64", "m_PathID", byteSize: 8),
        };

        private static List<TypeTreeNode> TextAssetTree() =>
            new[] { Node(0, "TextAsset", "Base") }.Concat(StringField(1, "m_Name")).Concat(StringField(1, "m_Script")).ToList();

        private static List<TypeTreeNode> MonoBehaviourTree() =>
            new[] { Node(0, "MonoBehaviour", "Base") }
            .Concat(PPtrField(1, "GameObject", "m_GameObject"))
            .Append(Node(1, "UInt8", "m_Enabled", Align, 1))
            .Concat(PPtrField(1, "MonoScript", "m_Script"))
            .Concat(StringField(1, "m_Name"))
            .Append(Node(1, "int", "m_Speed", byteSize: 4))
            .ToList();

        private static void AlignedString(BinaryWriter w, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            w.Write(b.Length);
            w.Write(b);
            while (w.BaseStream.Position % 4 != 0)
                w.Write((byte)0);
        }

        private static byte[] TextAssetData(string name, string text)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            AlignedString(w, name);
            AlignedString(w, text);
            return ms.ToArray();
        }

        private static byte[] MonoBehaviourData(string name, int speed)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(0);
            w.Write(0L);           // m_GameObject
            w.Write((byte)1);      // m_Enabled, then align
            w.Write(new byte[3]);
            w.Write(0);
            w.Write(0L);           // m_Script
            AlignedString(w, name);
            w.Write(speed);
            return ms.ToArray();
        }

        // A file with a TextAsset "notes" and a MonoBehaviour "Spawner", with or without type trees
        private string WriteFile(bool typeTrees)
        {
            var objects = new[]
            {
                new SerializedObject { PathID = 1, ClassID = TextAssetClass, Data = TextAssetData("notes", "hello") },
                new SerializedObject { PathID = 2, ClassID = MonoBehaviourClass, Data = MonoBehaviourData("Spawner", 7) },
            };
            var input = Path.Combine(dir, "in");
            Directory.CreateDirectory(input);
            var path = Path.Combine(input, "level0");
            File.WriteAllBytes(path, typeTrees
                ? AssetsFileWithTypeTrees("2022.3.10f1", new Dictionary<int, List<TypeTreeNode>> { [TextAssetClass] = TextAssetTree(), [MonoBehaviourClass] = MonoBehaviourTree() }, objects)
                : AssetsFile("2022.3.10f1", null, objects));
            return path;
        }

        private T Load<T>(string path) where T : Object
        {
            manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };
            manager.LoadFiles(path);
            return Assert.Single(manager.assetsFileList).Objects.OfType<T>().Single();
        }

        [Fact]
        public void AnObjectWithATypeTree_IsWrittenAsItsTypeTreeFields()
        {
            var text = Load<TextAsset>(WriteFile(typeTrees: true));

            var json = DumpJson.Serialize(text);

            Assert.Equal(JsonConvert.SerializeObject(text.ToType(), Formatting.Indented), json);
            var parsed = JObject.Parse(json);
            Assert.Equal(new[] { "m_Name", "m_Script" }, parsed.Properties().Select(p => p.Name));
            Assert.Equal("notes", (string)parsed["m_Name"]);
            Assert.Equal("hello", (string)parsed["m_Script"]);
        }

        [Fact]
        public void AnObjectWithoutATypeTree_IsWrittenAsTheJsonExportWritesIt()
        {
            var text = Load<TextAsset>(WriteFile(typeTrees: false));

            var json = DumpJson.Serialize(text);

            var settings = new JsonSerializerSettings();
            settings.Converters.Add(new StringEnumConverter());
            Assert.Equal(JsonConvert.SerializeObject(text, Formatting.Indented, settings), json);
            Assert.Equal("notes", (string)JObject.Parse(json)["m_Name"]);
        }

        [Fact]
        public void TheCli_WritesDumpJson_OnlyWhenAsked()
        {
            var input = WriteFile(typeTrees: true);
            var dumpOut = Path.Combine(dir, "dump");
            var convertOut = Path.Combine(dir, "convert");

            Assert.Equal(0, CommandLine.Init(new[] { input, dumpOut, "--game", "Normal", "--export_type", "DumpJSON", "--logger_flags", "Error" }));
            Assert.Equal(0, CommandLine.Init(new[] { input, convertOut, "--game", "Normal", "--logger_flags", "Error" }));

            // DumpJSON: the TextAsset's fields as JSON; the MonoBehaviour as the Convert export writes it
            var textJson = JObject.Parse(File.ReadAllText(Path.Combine(dumpOut, "TextAsset", "notes.json")));
            Assert.Equal("hello", (string)textJson["m_Script"]);
            var monoJson = File.ReadAllText(Path.Combine(dumpOut, "MonoBehaviour", "Spawner.json"));
            Assert.Equal(7, (int)JObject.Parse(monoJson)["m_Speed"]);
            Assert.Equal(File.ReadAllText(Path.Combine(convertOut, "MonoBehaviour", "Spawner.json")), monoJson);

            // The default export is unchanged: the TextAsset's bytes, no JSON
            Assert.Equal("hello", File.ReadAllText(Path.Combine(convertOut, "TextAsset", "notes.txt")));
            Assert.False(File.Exists(Path.Combine(convertOut, "TextAsset", "notes.json")));
        }
    }
}
