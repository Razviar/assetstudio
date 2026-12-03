using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // ShaderConverter on shaders built here: the parsed form is filled with defaults (the real constructors read a
    // serialized file), the sub program blob is laid out as Unity writes it and LZ4-compressed as literals only.
    // The programs are GL ones because their code is written out as text, so no native decompiler is involved.
    //
    // The layout of a blob entry, checked on the 108 Shader objects of a Unity 6000.0.58f2 player (every entry
    // parsed to its exact end):
    //   code entry:      version, program type, 4 stats, keywords, code (aligned), source map, bind channels
    //   parameter entry: version, constant buffers (name, size, parameters, structs), then the other bindings
    // A player build (2021.3.10 / 2022.1.13 and up) names its code entries in m_PlayerSubPrograms and its parameter
    // entries in m_ParameterBlobIndices; m_SubPrograms is empty.
    public class ShaderConverterTests
    {
        private const int Unity2021_2Version = 202012090; // the program version of 2021.2 up to Unity 6
        private const int Unity2019Version = 201806140;
        private static readonly int[] Unity6 = { 6000, 0, 58, 2 };

        // --- building blocks ---------------------------------------------------------------------------------

        // An object of an AssetStudio class with every field set: strings empty, lists and arrays empty, numbers 0
        // and every AssetStudio class it holds built the same way.
        private static T Make<T>() => (T)Make(typeof(T), 0);

        private static object Make(Type type, int depth)
        {
            if (type == typeof(string))
            {
                return string.Empty;
            }
            if (type.IsArray)
            {
                return Array.CreateInstance(type.GetElementType(), 0);
            }
            if (type.IsValueType)
            {
                return Activator.CreateInstance(type);
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            {
                return Activator.CreateInstance(type);
            }
            if (type.Namespace != "AssetStudio" || depth > 8)
            {
                return null;
            }
            var obj = RuntimeHelpers.GetUninitializedObject(type);
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                field.SetValue(obj, Make(field.FieldType, depth + 1));
            }
            return obj;
        }

        private sealed class BlobWriter
        {
            private readonly MemoryStream stream = new MemoryStream();
            private readonly BinaryWriter writer;

            public BlobWriter() => writer = new BinaryWriter(stream);

            public BlobWriter Int(int value) { writer.Write(value); return this; }

            public BlobWriter Bytes(byte[] value)
            {
                writer.Write(value.Length);
                writer.Write(value);
                return Align();
            }

            public BlobWriter String(string value) => Bytes(Encoding.UTF8.GetBytes(value));

            public BlobWriter Strings(params string[] values)
            {
                Int(values.Length);
                foreach (var value in values)
                {
                    String(value);
                }
                return this;
            }

            public BlobWriter Align()
            {
                while (stream.Length % 4 != 0)
                {
                    writer.Write((byte)0);
                }
                return this;
            }

            public byte[] ToArray() => stream.ToArray();
        }

        private static byte[] CodeEntry(ShaderGpuProgramType type, string code, params string[] keywords)
        {
            return new BlobWriter()
                .Int(Unity2021_2Version)
                .Int((int)type)
                .Int(10).Int(2).Int(0).Int(3) // ALU, TEX, flow, temp registers
                .Strings(keywords)
                .Bytes(Encoding.UTF8.GetBytes(code))
                .Int(0).Int(0) // source map, bind channel count
                .ToArray();
        }

        // What made the old reader fail: after the version comes the constant buffer count (1 to 7 reads as a GL
        // program type), then "$Globals" and its size where keywords were expected.
        private static byte[] ParameterEntry()
        {
            return new BlobWriter()
                .Int(Unity2021_2Version)
                .Int(2) // constant buffers, the first one holds the parameters outside any buffer
                .String("").Int(0).Int(0).Int(0)
                .String("$Globals").Int(32).Int(2)
                .String("_Color").Int(0).Int(1).Int(4).Int(0).Int(0).Int(0)
                .String("_Cutoff").Int(0).Int(1).Int(1).Int(0).Int(0).Int(16)
                .Int(0) // structs
                .Int(2) // other bindings
                .String("_MainTex").Int(0).Int(0).Int(0).Int(4)
                .String("$Globals").Int(1).Int(0).Int(0)
                .ToArray();
        }

        // The blob of one platform: the entry table (offset, length, segment) at the start of segment 0, then the
        // entries of each segment. Returns the segments uncompressed.
        private static byte[][] Segments(params (byte[] data, int segment)[] entries)
        {
            var segmentCount = entries.Max(x => x.segment) + 1;
            var tableSize = 4 + entries.Length * 12;
            var positions = new int[segmentCount];
            positions[0] = tableSize;
            var table = new BlobWriter().Int(entries.Length);
            foreach (var (data, segment) in entries)
            {
                table.Int(positions[segment]).Int(data.Length).Int(segment);
                positions[segment] += data.Length;
            }
            var segments = new byte[segmentCount][];
            for (var s = 0; s < segmentCount; s++)
            {
                var bytes = new List<byte>();
                if (s == 0)
                {
                    bytes.AddRange(table.ToArray());
                }
                foreach (var (data, segment) in entries)
                {
                    if (segment == s)
                    {
                        bytes.AddRange(data);
                    }
                }
                segments[s] = bytes.ToArray();
            }
            return segments;
        }

        // An LZ4 block made of one literal run, which every LZ4 decoder reads back as the input.
        private static byte[] Lz4Literals(byte[] data)
        {
            var block = new List<byte>();
            var length = data.Length;
            block.Add((byte)(Math.Min(length, 15) << 4));
            if (length >= 15)
            {
                var rest = length - 15;
                for (; rest >= 255; rest -= 255)
                {
                    block.Add(255);
                }
                block.Add((byte)rest);
            }
            block.AddRange(data);
            return block.ToArray();
        }

        private static Shader MakeShader(int[] version, ShaderCompilerPlatform[] platforms, byte[][][] segmentsPerPlatform, SerializedShader parsedForm)
        {
            var shader = (Shader)RuntimeHelpers.GetUninitializedObject(typeof(Shader));
            var assetsFile = (SerializedFile)RuntimeHelpers.GetUninitializedObject(typeof(SerializedFile));
            assetsFile.game = GameManager.GetGame(GameType.Normal);
            shader.assetsFile = assetsFile;
            shader.version = version;
            shader.m_ParsedForm = parsedForm;
            shader.platforms = platforms;
            var blob = new List<byte>();
            shader.offsets = new uint[platforms.Length][];
            shader.compressedLengths = new uint[platforms.Length][];
            shader.decompressedLengths = new uint[platforms.Length][];
            for (var p = 0; p < platforms.Length; p++)
            {
                var segments = segmentsPerPlatform[p];
                shader.offsets[p] = new uint[segments.Length];
                shader.compressedLengths[p] = new uint[segments.Length];
                shader.decompressedLengths[p] = new uint[segments.Length];
                for (var s = 0; s < segments.Length; s++)
                {
                    var compressed = Lz4Literals(segments[s]);
                    shader.offsets[p][s] = (uint)blob.Count;
                    shader.compressedLengths[p][s] = (uint)compressed.Length;
                    shader.decompressedLengths[p][s] = (uint)segments[s].Length;
                    blob.AddRange(compressed);
                }
            }
            shader.compressedBlob = blob.ToArray();
            return shader;
        }

        private static SerializedShader ParsedForm(string name, params SerializedPass[] passes)
        {
            var parsedForm = Make<SerializedShader>();
            parsedForm.m_Name = name;
            var subShader = Make<SerializedSubShader>();
            subShader.m_Passes.AddRange(passes);
            parsedForm.m_SubShaders.Add(subShader);
            return parsedForm;
        }

        private static SerializedPass Pass(SerializedProgram vertex, SerializedProgram fragment)
        {
            var pass = Make<SerializedPass>();
            pass.m_Type = PassType.Normal;
            pass.progVertex = vertex;
            pass.progFragment = fragment;
            return pass;
        }

        private static SerializedPlayerSubProgram PlayerSubProgram(uint blobIndex, ShaderGpuProgramType type)
        {
            var subProgram = Make<SerializedPlayerSubProgram>();
            subProgram.m_BlobIndex = blobIndex;
            subProgram.m_GpuProgramType = type;
            return subProgram;
        }

        // A program of a player build: m_SubPrograms empty, the programs in m_PlayerSubPrograms[tier] and their
        // parameter entries at the same places in m_ParameterBlobIndices. Snap fills tier 3 of 4.
        private static SerializedProgram PlayerProgram(int tierCount, params (int tier, uint blobIndex, uint parameterIndex, ShaderGpuProgramType type)[] subPrograms)
        {
            var program = Make<SerializedProgram>();
            program.m_PlayerSubPrograms = Enumerable.Range(0, tierCount).Select(_ => new List<SerializedPlayerSubProgram>()).ToList();
            var parameterIndices = Enumerable.Range(0, tierCount).Select(_ => new List<uint>()).ToArray();
            foreach (var (tier, blobIndex, parameterIndex, type) in subPrograms)
            {
                program.m_PlayerSubPrograms[tier].Add(PlayerSubProgram(blobIndex, type));
                parameterIndices[tier].Add(parameterIndex);
            }
            program.m_ParameterBlobIndices = parameterIndices.Select(x => x.ToArray()).ToArray();
            return program;
        }

        private static string Section(string text, string start)
        {
            var index = text.IndexOf(start, StringComparison.Ordinal);
            Assert.True(index >= 0, $"\"{start}\" is not in the output:\n{text}");
            return text.Substring(index);
        }

        // --- player sub programs ------------------------------------------------------------------------------

        [Fact]
        public void PlayerSubProgramsAreWrittenAndParameterEntriesAreNotReadAsPrograms()
        {
            var segments = Segments(
                (CodeEntry(ShaderGpuProgramType.GLES3, "void vert() {}", "FOG_LINEAR"), 0),
                (ParameterEntry(), 0),
                (CodeEntry(ShaderGpuProgramType.GLES3, "void frag() {}"), 0),
                (ParameterEntry(), 0),
                (CodeEntry(ShaderGpuProgramType.GLES3, "void frag2() {}", "FOG_LINEAR", "_ALPHATEST_ON"), 0));
            var pass = Pass(
                PlayerProgram(4, (3, 0, 1, ShaderGpuProgramType.GLES3)),
                PlayerProgram(4, (3, 2, 3, ShaderGpuProgramType.GLES3), (3, 4, 3, ShaderGpuProgramType.GLES3)));
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, ParsedForm("Test/Player", pass));

            var text = shader.Convert();

            var vertex = Section(text, "Program \"vp\" {\nSubProgram \"gles3 \" {\nKeywords { \"FOG_LINEAR\" }\n\"// hash: ");
            Assert.Contains("void vert() {}\"\n}\n}\n", vertex);
            var fragment = Section(text, "Program \"fp\" {\nSubProgram \"gles3 \" {\n\"// hash: ");
            Assert.Contains("void frag() {}\"\n}\nSubProgram \"gles3 \" {\nKeywords { \"FOG_LINEAR\" \"_ALPHATEST_ON\" }\n", fragment);
            Assert.Contains("void frag2() {}\"\n}\n}\n", fragment);
            Assert.DoesNotContain("$Globals", text);
            Assert.DoesNotContain("hw_tier", text);
            Assert.DoesNotContain("could not be read", text);
        }

        [Fact]
        public void PlayerSubProgramsOfSeveralTiersAreLabelledWithTheirTier()
        {
            var segments = Segments(
                (CodeEntry(ShaderGpuProgramType.GLES3, "tier0"), 0),
                (CodeEntry(ShaderGpuProgramType.GLES3, "tier2"), 0),
                (ParameterEntry(), 0));
            var pass = Pass(
                PlayerProgram(3, (0, 0, 2, ShaderGpuProgramType.GLES3), (2, 1, 2, ShaderGpuProgramType.GLES3)),
                PlayerProgram(3));
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, ParsedForm("Test/Tiers", pass));

            var text = shader.Convert();

            Assert.Contains("SubProgram \"gles3 hw_tier00 \" {\n\"// hash: ", text);
            Assert.Contains("SubProgram \"gles3 hw_tier02 \" {\n\"// hash: ", text);
            Assert.True(text.IndexOf("tier0\"", StringComparison.Ordinal) < text.IndexOf("tier2\"", StringComparison.Ordinal));
            Assert.DoesNotContain("Program \"fp\"", text);
        }

        [Fact]
        public void EntriesInLaterSegmentsAreReadFromTheirSegment()
        {
            var segments = Segments(
                (CodeEntry(ShaderGpuProgramType.GLCore41, "segment zero"), 0),
                (ParameterEntry(), 1),
                (CodeEntry(ShaderGpuProgramType.GLCore41, "segment two"), 2),
                (CodeEntry(ShaderGpuProgramType.GLCore41, "segment one"), 1));
            Assert.Equal(3, segments.Length);
            var pass = Pass(
                PlayerProgram(1, (0, 0, 1, ShaderGpuProgramType.GLCore41), (0, 3, 1, ShaderGpuProgramType.GLCore41)),
                PlayerProgram(1, (0, 2, 1, ShaderGpuProgramType.GLCore41)));
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.OpenGLCore }, new[] { segments }, ParsedForm("Test/Segments", pass));

            var text = shader.Convert();

            Assert.Contains("segment zero\"", Section(text, "Program \"vp\""));
            Assert.Contains("segment one\"", Section(text, "Program \"vp\""));
            Assert.Contains("segment two\"", Section(text, "Program \"fp\""));
        }

        [Fact]
        public void EachProgramIsReadFromTheBlobOfItsPlatform()
        {
            // Two platforms, each blob with its own entries: blob index 0 is a different entry in each.
            var gles = Segments((CodeEntry(ShaderGpuProgramType.GLES3, "gles code"), 0), (ParameterEntry(), 0));
            var glcore = Segments((CodeEntry(ShaderGpuProgramType.GLCore41, "glcore code"), 0), (ParameterEntry(), 0));
            var pass = Pass(
                PlayerProgram(1, (0, 0, 1, ShaderGpuProgramType.GLCore41), (0, 0, 1, ShaderGpuProgramType.GLES3)),
                PlayerProgram(1));
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.GLES3Plus, ShaderCompilerPlatform.OpenGLCore }, new[] { gles, glcore }, ParsedForm("Test/Platforms", pass));

            var text = shader.Convert();

            Assert.Contains("SubProgram \"glcore \" {\n\"// hash: ", text);
            Assert.Contains("glcore code\"", Section(text, "SubProgram \"glcore \""));
            Assert.Contains("gles code\"", Section(text, "SubProgram \"gles3 \""));
        }

        [Fact]
        public void APlatformWithoutKnownProgramTypesIsSkipped()
        {
            // A platform number this converter has no program types for (here a value past PS5NGGC) used to throw
            // NotSupportedException from the platform lookup and fail the whole shader.
            var unknown = (ShaderCompilerPlatform)99;
            var segments = Segments((CodeEntry(ShaderGpuProgramType.GLES3, "gles code"), 0), (CodeEntry(ShaderGpuProgramType.GLES3, "player code"), 0));
            var editorProgram = Make<SerializedProgram>();
            var editorSubProgram = Make<SerializedSubProgram>();
            editorSubProgram.m_GpuProgramType = ShaderGpuProgramType.GLES3;
            editorProgram.m_SubPrograms.Add(editorSubProgram);
            var pass = Pass(editorProgram, PlayerProgram(1, (0, 1, 0, ShaderGpuProgramType.GLES3)));
            var shader = MakeShader(Unity6, new[] { unknown, ShaderCompilerPlatform.GLES3Plus }, new[] { segments, segments }, ParsedForm("Test/Unknown", pass));

            var text = shader.Convert();

            Assert.Contains("gles code\"", Section(text, "Program \"vp\" {\nSubProgram \"gles3 \" {\n\"// hash: "));
            Assert.Contains("player code\"", Section(text, "Program \"fp\" {\nSubProgram \"gles3 \" {\n\"// hash: "));
        }

        [Fact]
        public void AnUnreadableSubProgramIsWrittenAsACommentAndTheRestIsExported()
        {
            var broken = new BlobWriter()
                .Int(Unity2021_2Version).Int((int)ShaderGpuProgramType.GLES3)
                .Int(0).Int(0).Int(0).Int(0)
                .Strings()
                .Int(-7) // code length
                .ToArray();
            var segments = Segments(
                (broken, 0),
                (CodeEntry(ShaderGpuProgramType.GLES3, "still here"), 0));
            var pass = Pass(
                PlayerProgram(1, (0, 0, 0, ShaderGpuProgramType.GLES3), (0, 7, 0, ShaderGpuProgramType.GLES3)),
                PlayerProgram(1, (0, 1, 0, ShaderGpuProgramType.GLES3)));
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, ParsedForm("Test/Broken", pass));

            var text = shader.Convert();

            Assert.Contains("\"// sub program 0 could not be read: program code length -7", text);
            Assert.Contains("\"// sub program 7 could not be read: blob index 7 is not in the blob (2 entries)\"", text);
            Assert.Contains("still here\"", Section(text, "Program \"fp\""));
        }

        [Fact]
        public void ACodeLengthPastTheEndOfTheEntryIsReported()
        {
            // The entry is cut short: the code length says 100 bytes, the entry has 4 after it.
            var entry = new BlobWriter()
                .Int(Unity2021_2Version).Int((int)ShaderGpuProgramType.GLES3)
                .Int(0).Int(0).Int(0).Int(0)
                .Strings()
                .Int(100).Int(0x20202020)
                .ToArray();
            var segments = Segments((entry, 0), (CodeEntry(ShaderGpuProgramType.GLES3, "next entry"), 0));
            var pass = Pass(PlayerProgram(1, (0, 0, 0, ShaderGpuProgramType.GLES3)), PlayerProgram(1));
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, ParsedForm("Test/Short", pass));

            var text = shader.Convert();

            Assert.Contains("could not be read: program code length 100 does not fit the 4 bytes left in the entry", text);
            Assert.DoesNotContain("next entry", text);
        }

        // --- editor sub programs (m_SubPrograms), the path older players and editor builds take ---------------

        [Fact]
        public void EditorSubProgramsAreWrittenWithTheirHardwareTiers()
        {
            static byte[] EditorCodeEntry(string code, string keyword, string localKeyword)
            {
                return new BlobWriter()
                    .Int(Unity2019Version).Int((int)ShaderGpuProgramType.GLES3)
                    .Int(0).Int(0).Int(0).Int(0)
                    .Strings(keyword)
                    .Strings(localKeyword) // 2019.1 - 2021.1 keep local keywords apart
                    .Bytes(Encoding.UTF8.GetBytes(code))
                    .ToArray();
            }

            static SerializedSubProgram SubProgram(uint blobIndex, sbyte tier)
            {
                var subProgram = Make<SerializedSubProgram>();
                subProgram.m_BlobIndex = blobIndex;
                subProgram.m_ShaderHardwareTier = tier;
                subProgram.m_GpuProgramType = ShaderGpuProgramType.GLES3;
                return subProgram;
            }

            var segments = Segments((EditorCodeEntry("shared code", "SHADOWS_ON", "_LOCAL"), 0), (EditorCodeEntry("own code", "FOG", "_LOCAL2"), 0));
            var vertex = Make<SerializedProgram>();
            vertex.m_SubPrograms.AddRange(new[] { SubProgram(0, 0), SubProgram(0, 1), SubProgram(1, 2) });
            var pass = Pass(vertex, Make<SerializedProgram>());
            var shader = MakeShader(new[] { 2019, 4, 40, 1 }, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, ParsedForm("Test/Editor", pass));

            var text = shader.Convert();

            Assert.Contains("SubProgram \"gles3 hw_tier00 \" {\nKeywords { \"SHADOWS_ON\" }\nLocal Keywords { \"_LOCAL\" }\n\"// hash: ", text);
            Assert.Contains("SubProgram \"gles3 hw_tier01 \" {\nKeywords { \"SHADOWS_ON\" }\n", text);
            Assert.Contains("SubProgram \"gles3 \" {\nKeywords { \"FOG\" }\nLocal Keywords { \"_LOCAL2\" }\n", text);
            Assert.Equal(2, text.Split("shared code\"").Length - 1);
            Assert.Contains("own code\"", text);
        }

        // --- properties and state -----------------------------------------------------------------------------

        private static SerializedProperty Property(string name, SerializedPropertyType type, params float[] values)
        {
            var property = Make<SerializedProperty>();
            property.m_Name = name;
            property.m_Description = name.TrimStart('_');
            property.m_Type = type;
            property.m_DefValue = values.Concat(new float[4]).Take(4).ToArray();
            return property;
        }

        private static string ConvertWithProperties(SerializedShaderState state, params SerializedProperty[] properties)
        {
            var pass = Pass(PlayerProgram(1), PlayerProgram(1));
            if (state != null)
            {
                pass.m_State = state;
            }
            var parsedForm = ParsedForm("Test/Properties", pass);
            parsedForm.m_PropInfo.m_Props.AddRange(properties);
            var segments = Segments((CodeEntry(ShaderGpuProgramType.GLES3, "unused"), 0));
            return MakeShader(Unity6, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, parsedForm).Convert();
        }

        [Theory]
        [InlineData("de-DE")]
        [InlineData("uk-UA")]
        [InlineData("en-US")]
        public void NumbersAreWrittenWithADecimalPointInEveryCulture(string culture)
        {
            var state = Make<SerializedShaderState>();
            state.offsetFactor.val = -0.5f;
            state.offsetUnits.val = -1.25f;
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            try
            {
                var text = ConvertWithProperties(state,
                    Property("_Smoothness", SerializedPropertyType.Range, 0.01f, 0.002f, 0.05f),
                    Property("_Tint", SerializedPropertyType.Color, 0.5f, 0.25f, 1f, 0.75f),
                    Property("_Scroll", SerializedPropertyType.Vector, -1.5f, 2.5f, 0f, 0f),
                    Property("_Height", SerializedPropertyType.Float, 1234.5f));

                Assert.Contains("_Smoothness (\"Smoothness\", Range(0.002, 0.05)) = 0.01\n", text);
                Assert.Contains("_Tint (\"Tint\", Color) = (0.5,0.25,1,0.75)\n", text);
                Assert.Contains("_Scroll (\"Scroll\", Vector) = (-1.5,2.5,0,0)\n", text);
                Assert.Contains("_Height (\"Height\", Float) = 1234.5\n", text);
                Assert.Contains("  Offset -0.5, -1.25\n", text);
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }

        [Fact]
        public void AnIntegerPropertyIsWrittenAsInteger()
        {
            // SerializedPropertyType.Int (Unity 2021.1 and up) used to throw ArgumentOutOfRangeException and fail the
            // whole shader.
            var text = ConvertWithProperties(null, Property("_StencilRef", SerializedPropertyType.Int, 3f));

            Assert.Contains("_StencilRef (\"StencilRef\", Integer) = 3\n", text);
        }
    }
}
