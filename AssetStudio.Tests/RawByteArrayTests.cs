using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.IO;
using System.Linq;
using AssetStudio;
using AssetStudio.CLI;
using Xunit;
using static AssetStudio.Tests.SyntheticUnityFiles;

namespace AssetStudio.Tests
{
    // --raw_byte_array (GUI: Raw: MonoBehaviour bytes): a raw export also writes a MonoBehaviour's first field, when
    // it is a byte array, as name.bytes. Off, the raw export is what it was. The CLI runs set static state, so these
    // run on their own.
    [Collection(nameof(CommandLineTests))]
    public class RawByteArrayTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "assetstudio-bytes-" + Guid.NewGuid().ToString("N"));
        private readonly byte[] table = Bytes(37, 11);

        public RawByteArrayTests() => Directory.CreateDirectory(root);

        public void Dispose()
        {
            ExportPaths.Reset();
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
        }

        private static byte[] Int(int value) => BitConverter.GetBytes(value);

        // level0 with the MonoBehaviours, each the fields its script wrote
        private string WriteGame(params (string name, byte[] fields)[] behaviours)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
            var path = Path.Combine(dir, "level0");
            File.WriteAllBytes(path, AssetsFile(SyntheticObjects.Version, null, behaviours.Select((b, i) =>
                new SerializedObject { PathID = i + 1, ClassID = SyntheticObjects.MonoBehaviourClass, Data = SyntheticObjects.MonoBehaviour(b.name, b.fields) }).ToArray()));
            return path;
        }

        private static AssetsManager Load(string path)
        {
            var manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal), Silent = true };
            manager.LoadFiles(path);
            return manager;
        }

        private static MonoBehaviour Behaviour(AssetsManager manager, string name) =>
            Assert.Single(manager.assetsFileList).Objects.OfType<MonoBehaviour>().Single(x => x.m_Name == name);

        // The type tree of a MonoBehaviour whose script has the field nodes, at level 1 and below, after m_Name
        private static SerializedType WithFields(params (int level, string type, string name)[] fields)
        {
            var nodes = new List<TypeTreeNode>
            {
                new() { m_Level = 0, m_Type = "MonoBehaviour", m_Name = "Base" },
                new() { m_Level = 1, m_Type = "PPtr<GameObject>", m_Name = "m_GameObject" },
                new() { m_Level = 2, m_Type = "int", m_Name = "m_FileID" },
                new() { m_Level = 2, m_Type = "SInt64", m_Name = "m_PathID" },
                new() { m_Level = 1, m_Type = "UInt8", m_Name = "m_Enabled", m_MetaFlag = 0x4000 },
                new() { m_Level = 1, m_Type = "PPtr<MonoScript>", m_Name = "m_Script" },
                new() { m_Level = 2, m_Type = "int", m_Name = "m_FileID" },
                new() { m_Level = 2, m_Type = "SInt64", m_Name = "m_PathID" },
                new() { m_Level = 1, m_Type = "string", m_Name = "m_Name" },
                new() { m_Level = 2, m_Type = "Array", m_Name = "Array", m_MetaFlag = 0x4000 },
                new() { m_Level = 3, m_Type = "int", m_Name = "size" },
                new() { m_Level = 3, m_Type = "char", m_Name = "data" },
            };
            nodes.AddRange(fields.Select(f => new TypeTreeNode { m_Level = f.level, m_Type = f.type, m_Name = f.name }));
            return new SerializedType { m_Type = new TypeTree { m_Nodes = nodes } };
        }

        private static readonly (int, string, string)[] ByteVector =
        {
            (1, "vector", "m_Table"), (2, "Array", "Array"), (3, "int", "size"), (3, "UInt8", "data"),
        };

        [Fact]
        public void LeadingByteArray_WithoutATypeTree_IsTheArrayAfterTheName()
        {
            var manager = Load(WriteGame(
                ("Table", SyntheticObjects.ByteArrayFields(table, 7)),
                ("TooLong", Int(1000).Concat(Bytes(8, 1)).ToArray()),
                ("Zero", Int(0)),
                ("NoFields", Array.Empty<byte>())));
            try
            {
                Assert.Equal(table, RawExport.LeadingByteArray(Behaviour(manager, "Table")));
                // A length that does not fit in the object is not an array's
                Assert.Null(RawExport.LeadingByteArray(Behaviour(manager, "TooLong")));
                Assert.Null(RawExport.LeadingByteArray(Behaviour(manager, "Zero")));
                Assert.Null(RawExport.LeadingByteArray(Behaviour(manager, "NoFields")));
            }
            finally
            {
                manager.Clear();
            }
        }

        [Fact]
        public void LeadingByteArray_WithATypeTree_IsOnlyABytesField()
        {
            var manager = Load(WriteGame(
                ("Vector", SyntheticObjects.ByteArrayFields(table, 7)),
                ("Typeless", SyntheticObjects.ByteArrayFields(table, 7)),
                ("Count", SyntheticObjects.ByteArrayFields(table, 7)),
                ("Strings", SyntheticObjects.ByteArrayFields(table, 7))));
            try
            {
                var vector = Behaviour(manager, "Vector");
                vector.serializedType = WithFields(ByteVector.Append((1, "int", "m_Count")).ToArray());
                Assert.Equal(table, RawExport.LeadingByteArray(vector));

                var typeless = Behaviour(manager, "Typeless");
                typeless.serializedType = WithFields((1, "TypelessData", "m_Data"), (2, "int", "size"), (2, "UInt8", "data"), (1, "int", "m_Count"));
                Assert.Equal(table, RawExport.LeadingByteArray(typeless));

                // The same bytes, but the type tree says the first field is an int
                var count = Behaviour(manager, "Count");
                count.serializedType = WithFields((1, "int", "m_Count"), (1, "int", "m_Other"));
                Assert.Null(RawExport.LeadingByteArray(count));

                // An array of strings is not one of bytes
                var strings = Behaviour(manager, "Strings");
                strings.serializedType = WithFields((1, "vector", "m_Names"), (2, "Array", "Array"), (3, "int", "size"), (3, "string", "data"), (4, "Array", "Array"), (5, "int", "size"), (5, "char", "data"));
                Assert.Null(RawExport.LeadingByteArray(strings));
            }
            finally
            {
                manager.Clear();
            }
        }

        private static string[] Files(string dir) =>
            Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)).OrderBy(f => f, StringComparer.Ordinal).ToArray();

        [Fact]
        public void RawExport_WithRawByteArray_WritesTheArrayNextToItsDat()
        {
            var input = WriteGame(("Table", SyntheticObjects.ByteArrayFields(table, 7)), ("Settings", Int(99999).Concat(Int(3)).ToArray()));
            var plain = Path.Combine(root, "plain");
            var withBytes = Path.Combine(root, "with bytes");

            Assert.Equal(0, CommandLine.Init(new[] { input, plain, "--game", "Normal", "--export_type", "Raw", "--logger_flags", "Error" }));
            Assert.Equal(0, CommandLine.Init(new[] { input, withBytes, "--game", "Normal", "--export_type", "Raw", "--raw_byte_array", "--logger_flags", "Error" }));

            // Off: one .dat per object, as before
            var datFiles = new[] { @"MonoBehaviour\Settings.dat", @"MonoBehaviour\Table.dat" };
            Assert.Equal(datFiles, Files(plain));

            // On: the array of the one whose first field is one, and the .dat files whole
            Assert.Equal(new[] { @"MonoBehaviour\Settings.dat", @"MonoBehaviour\Table.bytes", @"MonoBehaviour\Table.dat" }, Files(withBytes));
            Assert.Equal(table, File.ReadAllBytes(Path.Combine(withBytes, "MonoBehaviour", "Table.bytes")));
            foreach (var dat in datFiles)
            {
                Assert.Equal(File.ReadAllBytes(Path.Combine(plain, dat)), File.ReadAllBytes(Path.Combine(withBytes, dat)));
            }
        }

        [Fact]
        public void RawByteArray_IsOffUnlessGiven()
        {
            var binder = new OptionsBinder();
            var command = new RootCommand { binder.RawByteArray, binder.AssetExportType, binder.GameName, binder.Input, binder.Output };
            var off = command.Parse(new[] { "in", "out", "--game", "Normal", "--export_type", "Raw" });
            Assert.Empty(off.Errors);
            Assert.False(off.GetValueForOption(binder.RawByteArray));
            var on = command.Parse(new[] { "in", "out", "--game", "Normal", "--export_type", "Raw", "--raw_byte_array" });
            Assert.Empty(on.Errors);
            Assert.True(on.GetValueForOption(binder.RawByteArray));
        }
    }
}
