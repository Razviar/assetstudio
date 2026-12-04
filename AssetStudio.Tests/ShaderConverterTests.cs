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

            // A parameter group: a constant buffer (or, first, the parameters outside any) with its parameters.
            // Its structs (a count from 2017.3 on) follow the parameters.
            public BlobWriter Group(string name, int size, int parameterCount) => String(name).Int(size).Int(parameterCount);

            public BlobWriter Param(string name, int type, int rows, int columns, bool isMatrix, int arraySize, int offset)
            {
                return String(name).Int(type).Int(rows).Int(columns).Int(isMatrix ? 1 : 0).Int(arraySize).Int(offset);
            }

            // One of the bindings after the groups: kind 0 a texture (plus its dimension value from 2017.3), 1 a
            // constant buffer, 2 a buffer, 3 a UAV, 4 an inline sampler.
            public BlobWriter Binding(string name, int kind, int index, int extra) => String(name).Int(kind).Int(index).Int(extra);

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

        private static byte[] CodeEntry(ShaderGpuProgramType type, string code, params string[] keywords) => CodeEntry(type, Encoding.UTF8.GetBytes(code), keywords);

        private static byte[] CodeEntry(ShaderGpuProgramType type, byte[] code, params string[] keywords)
        {
            return new BlobWriter()
                .Int(Unity2021_2Version)
                .Int((int)type)
                .Int(10).Int(2).Int(0).Int(3) // ALU, TEX, flow, temp registers
                .Strings(keywords)
                .Bytes(code)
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

        // ParameterEntry() as it is written before the code.
        private const string ParameterListing =
            "ConstBuffer \"$Globals\" 32\n" +
            "Vector 0 [_Color]\n" +
            "Float 16 [_Cutoff]\n" +
            "BindCB \"$Globals\" 0\n" +
            "SetTexture 0 [_MainTex] 2D 0\n";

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

        // The blob of a Unity before 2019.3: one segment, and an entry table of (offset, length) only.
        private static byte[][] OldSegments(params byte[][] entries)
        {
            var table = new BlobWriter().Int(entries.Length);
            var position = 4 + entries.Length * 8;
            foreach (var data in entries)
            {
                table.Int(position).Int(data.Length);
                position += data.Length;
            }
            return new[] { table.ToArray().Concat(entries.SelectMany(x => x)).ToArray() };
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

            var vertex = Section(text, "Program \"vp\" {\nSubProgram \"gles3 \" {\nKeywords { \"FOG_LINEAR\" }\n" + ParameterListing + "\"// hash: ");
            Assert.Contains("void vert() {}\"\n}\n}\n", vertex);
            var fragment = Section(text, "Program \"fp\" {\nSubProgram \"gles3 \" {\n" + ParameterListing + "\"// hash: ");
            Assert.Contains("void frag() {}\"\n}\nSubProgram \"gles3 \" {\nKeywords { \"FOG_LINEAR\" \"_ALPHATEST_ON\" }\n" + ParameterListing + "\"// hash: ", fragment);
            Assert.Contains("void frag2() {}\"\n}\n}\n", fragment);
            Assert.Equal(3, text.Split("ConstBuffer").Length - 1);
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

            Assert.Contains("SubProgram \"gles3 hw_tier00 \" {\n" + ParameterListing + "\"// hash: ", text);
            Assert.Contains("SubProgram \"gles3 hw_tier02 \" {\n" + ParameterListing + "\"// hash: ", text);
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

            Assert.Contains("SubProgram \"glcore \" {\n" + ParameterListing + "\"// hash: ", text);
            Assert.Contains("glcore code\"", Section(text, "SubProgram \"glcore \""));
            Assert.Contains("gles code\"", Section(text, "SubProgram \"gles3 \""));
        }

        [Fact]
        public void APlatformWithoutKnownProgramTypesIsSkipped()
        {
            // A platform number this converter has no program types for (here a value past PS5NGGC) used to throw
            // NotSupportedException from the platform lookup and fail the whole shader.
            var unknown = (ShaderCompilerPlatform)99;
            var segments = Segments((CodeEntry(ShaderGpuProgramType.GLES3, "gles code"), 0), (CodeEntry(ShaderGpuProgramType.GLES3, "player code"), 0), (ParameterEntry(), 0));
            var editorProgram = Make<SerializedProgram>();
            var editorSubProgram = Make<SerializedSubProgram>();
            editorSubProgram.m_GpuProgramType = ShaderGpuProgramType.GLES3;
            editorProgram.m_SubPrograms.Add(editorSubProgram);
            var pass = Pass(editorProgram, PlayerProgram(1, (0, 1, 2, ShaderGpuProgramType.GLES3)));
            var shader = MakeShader(Unity6, new[] { unknown, ShaderCompilerPlatform.GLES3Plus }, new[] { segments, segments }, ParsedForm("Test/Unknown", pass));

            var text = shader.Convert();

            Assert.Contains("gles code\"", Section(text, "Program \"vp\" {\nSubProgram \"gles3 \" {\n\"// hash: "));
            Assert.Contains("player code\"", Section(text, "Program \"fp\" {\nSubProgram \"gles3 \" {\n" + ParameterListing + "\"// hash: "));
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

        // --- parameters: written before the code in Unity's compiled-shader listing style ---------------------

        private static VectorParameter Vector(int nameIndex, int offset, sbyte dim)
        {
            var parameter = Make<VectorParameter>();
            parameter.m_NameIndex = nameIndex;
            parameter.m_Index = offset;
            parameter.m_Dim = dim;
            return parameter;
        }

        private static MatrixParameter Matrix(int nameIndex, int offset)
        {
            var parameter = Make<MatrixParameter>();
            parameter.m_NameIndex = nameIndex;
            parameter.m_Index = offset;
            parameter.m_RowCount = 4;
            return parameter;
        }

        private static BufferBinding Bind(int nameIndex, int index)
        {
            var binding = Make<BufferBinding>();
            binding.m_NameIndex = nameIndex;
            binding.m_Index = index;
            return binding;
        }

        [Fact]
        public void PlayerParametersAreWrittenWithTheCommonParametersOfTheirProgram()
        {
            // As a Unity 6000.0.58f2 player keeps them: m_CommonParameters names what every variant of the program
            // shares, by index into the pass's name table; the variant's entry adds its own parameters and bindings.
            // A constant buffer in both is listed in both, with the variant's parameters in the entry and a size that
            // may be larger than the common one.
            var entry = new BlobWriter()
                .Int(Unity2021_2Version)
                .Int(3)
                .Group("", 0, 0).Int(0)
                .Group("UnityPerDraw", 720, 2)
                    .Param("unity_WorldToObject", 0, 4, 4, true, 0, 64)
                    .Param("unity_ObjectToWorld", 0, 4, 4, true, 0, 0)
                    .Int(0)
                .Group("$Globals", 2128, 1)
                    .Param("_VariantOnly", 0, 1, 4, false, 0, 2112)
                    .Int(0)
                .Int(1)
                .Binding("UnityPerDraw", 1, 1, 0)
                .ToArray();
            var segments = Segments(
                (CodeEntry(ShaderGpuProgramType.GLES3, "vertex code"), 0),
                (entry, 0),
                (CodeEntry(ShaderGpuProgramType.GLES3, "fragment code"), 0));

            var common = Make<SerializedProgramParameters>();
            var globals = Make<ConstantBuffer>();
            globals.m_NameIndex = 0;
            globals.m_Size = 2112;
            globals.m_MatrixParams.Add(Matrix(3, 1248));
            globals.m_VectorParams.Add(Vector(4, 336, 3));
            globals.m_VectorParams.Add(Vector(5, 240, 4));
            globals.m_VectorParams.Add(Vector(9, 2096, 1)); // not in the name table
            common.m_ConstantBuffers.Add(globals);
            common.m_ConstantBufferBindings.Add(Bind(0, 0));
            common.m_ConstantBufferBindings.Add(Bind(1, 1)); // also in the entry: written once
            var texture = Make<TextureParameter>();
            texture.m_NameIndex = 6;
            texture.m_Dim = 2;
            common.m_TextureParams.Add(texture);

            var vertex = PlayerProgram(4, (3, 0, 1, ShaderGpuProgramType.GLES3));
            vertex.m_CommonParameters = common;
            var pass = Pass(vertex, PlayerProgram(4, (3, 2, 1, ShaderGpuProgramType.GLES3)));
            foreach (var (name, index) in new[] { ("$Globals", 0), ("UnityPerDraw", 1), ("unity_MatrixVP", 3), ("_WorldSpaceCameraPos", 4), ("_Time", 5), ("_MainTex", 6) })
            {
                pass.m_NameIndices.Add(new KeyValuePair<string, int>(name, index));
            }
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, ParsedForm("Test/Common", pass));

            var text = shader.Convert();

            Assert.Contains(
                "Program \"vp\" {\nSubProgram \"gles3 \" {\n" +
                "ConstBuffer \"$Globals\" 2128\n" +
                "Vector 240 [_Time]\n" +
                "Vector 336 [_WorldSpaceCameraPos] 3\n" +
                "Matrix 1248 [unity_MatrixVP]\n" +
                "Float 2096 [#9]\n" +
                "Vector 2112 [_VariantOnly]\n" +
                "ConstBuffer \"UnityPerDraw\" 720\n" +
                "Matrix 0 [unity_ObjectToWorld]\n" +
                "Matrix 64 [unity_WorldToObject]\n" +
                "BindCB \"$Globals\" 0\n" +
                "BindCB \"UnityPerDraw\" 1\n" +
                "SetTexture 0 [_MainTex] 2D 0\n" +
                "\"// hash: ", text);
            // The fragment program shares the entry but not the vertex program's common parameters. A constant
            // buffer without a binding comes after the bound ones.
            Assert.Contains(
                "Program \"fp\" {\nSubProgram \"gles3 \" {\n" +
                "ConstBuffer \"UnityPerDraw\" 720\n" +
                "Matrix 0 [unity_ObjectToWorld]\n" +
                "Matrix 64 [unity_WorldToObject]\n" +
                "ConstBuffer \"$Globals\" 2128\n" +
                "Vector 2112 [_VariantOnly]\n" +
                "BindCB \"UnityPerDraw\" 1\n" +
                "\"// hash: ", text);
        }

        [Fact]
        public void ParameterTypesArraysStructsAndBindingsAreWritten()
        {
            var entry = new BlobWriter()
                .Int(Unity2021_2Version)
                .Int(3)
                .Group("", 0, 0).Int(0)
                .Group("Shapes", 400, 8)
                    .Param("_Shadows", 0, 4, 4, true, 4, 112)
                    .Param("_Mode", 1, 1, 1, false, 0, 0)
                    .Param("_Cutoff", 0, 1, 1, false, 0, 4)
                    .Param("_Flag", 2, 1, 1, false, 0, 8)
                    .Param("_Scroll", 0, 1, 2, false, 0, 16)
                    .Param("_Ids", 5, 1, 4, false, 0, 32)
                    .Param("_Tint", 3, 1, 3, false, 0, 48)
                    .Param("_Rotation", 0, 3, 3, true, 0, 64)
                    .Int(0)
                .Group("UnityInstancing_PerDraw0", 256, 0)
                    .Int(1)
                    .String("unity_Builtins0Array").Int(0).Int(2).Int(128) // offset, array size, size of one
                    .Int(2)
                    .Param("unity_WorldToObjectArray", 0, 4, 4, true, 0, 64)
                    .Param("unity_ObjectToWorldArray", 0, 4, 4, true, 0, 0)
                .Int(8)
                .Binding("UnityInstancing_PerDraw0", 1, 1, 0)
                .Binding("Shapes", 1, 0, 0)
                .Binding("_ShadowMap", 0, 1, -1).Int(4) // (dimension << 1) | multisampled: 2D
                .Binding("_Sky", 0, 0, 0).Int(8) // Cube
                .Binding("_Depth", 0, 2, -1).Int(5) // 2D, multisampled
                .Binding("unity_ParticleInstanceData", 2, 3, 0)
                .Binding("_Output", 3, 1, 1)
                .Binding("", 4, 1, 341)
                .ToArray();
            var segments = Segments((CodeEntry(ShaderGpuProgramType.GLES3, "code"), 0), (entry, 0));
            var pass = Pass(PlayerProgram(1, (0, 0, 1, ShaderGpuProgramType.GLES3)), PlayerProgram(1));
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, ParsedForm("Test/Listing", pass));

            var text = shader.Convert();

            Assert.Contains(
                "SubProgram \"gles3 \" {\n" +
                "ConstBuffer \"Shapes\" 400\n" +
                "Int 0 [_Mode]\n" +
                "Float 4 [_Cutoff]\n" +
                "Bool 8 [_Flag]\n" +
                "Vector 16 [_Scroll] 2\n" +
                "UIntVector 32 [_Ids]\n" +
                "HalfVector 48 [_Tint] 3\n" +
                "Matrix 64 [_Rotation] 3x3\n" +
                "Matrix 112 [_Shadows] [4]\n" +
                "ConstBuffer \"UnityInstancing_PerDraw0\" 256\n" +
                "Struct 0 [unity_Builtins0Array] 128 [2]\n" +
                " Matrix 0 [unity_ObjectToWorldArray]\n" +
                " Matrix 64 [unity_WorldToObjectArray]\n" +
                "BindCB \"Shapes\" 0\n" +
                "BindCB \"UnityInstancing_PerDraw0\" 1\n" +
                "SetBuffer 3 [unity_ParticleInstanceData]\n" +
                "SetUAV 1 [_Output] 1\n" +
                "SetTexture 0 [_Sky] Cube 0\n" +
                "SetTexture 1 [_ShadowMap] 2D -1\n" +
                "SetTexture 2 [_Depth] 2DMS -1\n" +
                "InlineSampler 1 341\n" +
                "\"// hash: ", text);
        }

        [Fact]
        public void AParameterEntryThatIsNotReadToItsEndIsReportedAndTheCodeIsStillWritten()
        {
            var tooLong = ParameterEntry().Concat(new byte[4]).ToArray();
            var unknownKind = new BlobWriter()
                .Int(Unity2021_2Version)
                .Int(1).Group("", 0, 0).Int(0)
                .Int(1).Binding("_Thing", 9, 0, 0)
                .ToArray();
            var segments = Segments(
                (CodeEntry(ShaderGpuProgramType.GLES3, "vertex code"), 0),
                (tooLong, 0),
                (CodeEntry(ShaderGpuProgramType.GLES3, "fragment code"), 0),
                (unknownKind, 0));
            var pass = Pass(PlayerProgram(1, (0, 0, 1, ShaderGpuProgramType.GLES3)), PlayerProgram(1, (0, 2, 3, ShaderGpuProgramType.GLES3)));
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, ParsedForm("Test/BadParameters", pass));

            var text = shader.Convert();

            Assert.Contains("SubProgram \"gles3 \" {\n// parameters 1 could not be read: the parameters end 4 bytes before the end of entry 1\n\"// hash: ", text);
            Assert.Contains("vertex code\"", text);
            Assert.Contains("SubProgram \"gles3 \" {\n// parameters 3 could not be read: binding \"_Thing\" has an unknown kind 9\n\"// hash: ", text);
            Assert.Contains("fragment code\"", text);
            Assert.DoesNotContain("ConstBuffer", text);
        }

        private static SerializedProgram EditorProgram(params uint[] blobIndices)
        {
            var program = Make<SerializedProgram>();
            foreach (var blobIndex in blobIndices)
            {
                var subProgram = Make<SerializedSubProgram>();
                subProgram.m_BlobIndex = blobIndex;
                subProgram.m_GpuProgramType = ShaderGpuProgramType.GLES3;
                program.m_SubPrograms.Add(subProgram);
            }
            return program;
        }

        [Fact]
        public void OlderCodeEntriesHaveTheirParametersAfterTheCode()
        {
            // Before 2021.3.10 / 2022.1.13 a code entry holds the program's parameters after its bind channels,
            // without a version number of their own. GL keeps its uniforms in the first group, outside any buffer.
            var withParameters = new BlobWriter()
                .Int(Unity2019Version).Int((int)ShaderGpuProgramType.GLES3)
                .Int(0).Int(0).Int(0).Int(0)
                .Strings("SHADOWS_ON")
                .Strings() // local keywords
                .Bytes(Encoding.UTF8.GetBytes("gl code"))
                .Int(0x7) // source map
                .Int(2).Int(0).Int(0).Int(3).Int(1) // bind channels (source, target)
                .Int(1)
                .Group("", 0, 2)
                    .Param("unity_MatrixVP", 0, 4, 4, true, 0, 1)
                    .Param("_Color", 0, 1, 4, false, 0, 0)
                    .Int(0)
                .Int(1).Binding("_MainTex", 0, 0, 0).Int(4)
                .ToArray();
            // What follows the bind channels here is not a parameter list: it is left out, and nothing is reported.
            var withOtherBytes = new BlobWriter()
                .Int(Unity2019Version).Int((int)ShaderGpuProgramType.GLES3)
                .Int(0).Int(0).Int(0).Int(0)
                .Strings("FOG")
                .Strings()
                .Bytes(Encoding.UTF8.GetBytes("other code"))
                .Int(0).Int(0)
                .Int(0x41414141)
                .ToArray();
            var segments = Segments((withParameters, 0), (withOtherBytes, 0));
            var pass = Pass(EditorProgram(0), EditorProgram(1));
            var shader = MakeShader(new[] { 2019, 4, 40, 1 }, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { segments }, ParsedForm("Test/Combined", pass));

            var text = shader.Convert();

            Assert.Contains(
                "SubProgram \"gles3 \" {\nKeywords { \"SHADOWS_ON\" }\n" +
                "Vector 0 [_Color]\n" +
                "Matrix 1 [unity_MatrixVP]\n" +
                "SetTexture 0 [_MainTex] 2D 0\n" +
                "\"// hash: ", text);
            Assert.Contains("gl code\"", text);
            Assert.Contains("SubProgram \"gles3 \" {\nKeywords { \"FOG\" }\n\"// hash: ", text);
            Assert.Contains("other code\"", text);
            Assert.DoesNotContain("could not be read", text);
        }

        [Theory]
        [InlineData(2017, 1, 201609010)] // 5.6 - 2017.2: no structs; a texture packs its dimension and sampler in one value
        [InlineData(2017, 4, 201708220)] // 2017.3 - 2018.1: structs, and one more value per texture (multisampled)
        public void OlderParameterLayoutsAreReadByTheVersionOfTheirEntry(int year, int minor, int programVersion)
        {
            var hasStructs = programVersion >= 201708220;
            var entry = new BlobWriter()
                .Int(programVersion).Int((int)ShaderGpuProgramType.GLES3)
                .Int(0).Int(0).Int(0).Int(0)
                .Strings()
                .Bytes(Encoding.UTF8.GetBytes("old code"))
                .Int(0).Int(0)
                .Int(2)
                .Group("", 0, 0);
            if (hasStructs)
            {
                entry.Int(0);
            }
            entry.Group("$Globals", 16, 1).Param("_Color", 0, 1, 4, false, 0, 0);
            if (hasStructs)
            {
                entry.Int(0);
            }
            entry.Int(4).Binding("_MainTex", 0, 0, 2 | (1 << 8)); // 2D, sampler 1
            if (hasStructs)
            {
                entry.Int(0);
            }
            entry.Binding("_Sky", 0, 1, unchecked((int)0xffffff00) | 4); // Cube, no sampler
            if (hasStructs)
            {
                entry.Int(0);
            }
            entry.Binding("_Depth", 0, 2, unchecked((int)0xffffff00) | 2); // 2D, no sampler, multisampled from 2017.3
            if (hasStructs)
            {
                entry.Int(1);
            }
            entry.Binding("$Globals", 1, 0, 0);
            var pass = Pass(EditorProgram(0), Make<SerializedProgram>());
            var shader = MakeShader(new[] { year, minor, 0, 1 }, new[] { ShaderCompilerPlatform.GLES3Plus }, new[] { OldSegments(entry.ToArray()) }, ParsedForm("Test/Old", pass));

            var text = shader.Convert();

            Assert.Contains(
                "SubProgram \"gles3 \" {\n" +
                "ConstBuffer \"$Globals\" 16\n" +
                "Vector 0 [_Color]\n" +
                "BindCB \"$Globals\" 0\n" +
                "SetTexture 0 [_MainTex] 2D 1\n" +
                "SetTexture 1 [_Sky] Cube -1\n" +
                $"SetTexture 2 [_Depth] {(hasStructs ? "2DMS" : "2D")} -1\n" +
                "\"// hash: ", text);
            Assert.Contains("old code\"", text);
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

        // --- DX programs: the DXBC container is checked before any native call reads it ------------------------
        // Nothing here reaches the native decompiler or disassembler: the well-formed containers are only given to
        // DxbcContainer, and the converter stops the bad ones before its native calls.

        // A DXBC container: "DXBC", a checksum (zeros here), version 1, the total size, the chunk count and the
        // chunk offsets (32 bytes plus 4 per chunk), then the chunks (fourcc, size, data).
        private static byte[] Dxbc(params (string fourCC, int size)[] chunks)
        {
            var bytes = new List<byte>(Encoding.ASCII.GetBytes("DXBC"));
            bytes.AddRange(new byte[16]);
            var offset = 32 + 4 * chunks.Length;
            bytes.AddRange(BitConverter.GetBytes(1));
            bytes.AddRange(BitConverter.GetBytes(offset + chunks.Sum(x => 8 + x.size)));
            bytes.AddRange(BitConverter.GetBytes(chunks.Length));
            foreach (var (_, size) in chunks)
            {
                bytes.AddRange(BitConverter.GetBytes(offset));
                offset += 8 + size;
            }
            foreach (var (fourCC, size) in chunks)
            {
                bytes.AddRange(Encoding.ASCII.GetBytes(fourCC));
                bytes.AddRange(BitConverter.GetBytes(size));
                bytes.AddRange(Enumerable.Repeat((byte)0xab, size));
            }
            return bytes.ToArray();
        }

        // 132 bytes: chunk 0 at 44, chunk 1 at 64, chunk 2 (the code) at 84.
        private static byte[] GoodDxbc() => Dxbc(("ISGN", 12), ("OSGN", 12), ("SHEX", 40));

        // A program's code as a player keeps it: Unity's header, whose first byte gives its kind (2: 38 bytes, as
        // Unity 6 writes it), then the container.
        private static byte[] WithUnityHeader(byte[] container, int headerLength = 38)
        {
            var header = new byte[headerLength];
            header[0] = 2;
            return header.Concat(container).ToArray();
        }

        private static void SetUInt32(byte[] bytes, int position, uint value) => BitConverter.GetBytes(value).CopyTo(bytes, position);

        [Fact]
        public void AWellFormedContainerIsFoundAfterUnitysHeaderAndEndsWhereItsSizeSays()
        {
            var container = GoodDxbc();
            var code = WithUnityHeader(container).Concat(new byte[] { 1, 2, 3, 4 }).ToArray();

            Assert.Null(DxbcContainer.Find(code, 38, out var offset, out var length));
            Assert.Equal(38, offset);
            Assert.Equal(container.Length, length); // the 4 bytes after it are not passed on
            Assert.Null(DxbcContainer.Check(container, out length));
            Assert.Equal(132, length);
        }

        [Fact]
        public void AContainerAfterAHeaderOfAnotherLengthIsFoundByItsMagic()
        {
            // The first byte says a 38-byte header, but the container starts after 6 bytes. Stripping 38 bytes
            // handed the native code a buffer that started 32 bytes into the container.
            var container = GoodDxbc();
            var code = WithUnityHeader(container, 6);

            Assert.Null(DxbcContainer.Find(code, 38, out var offset, out var length));
            Assert.Equal(6, offset);
            Assert.Equal(container.Length, length);
        }

        [Fact]
        public void AContainerWithoutTheMagicIsNotDecoded()
        {
            var container = GoodDxbc();
            container[3] = (byte)'D';

            Assert.Equal("no DXBC magic", DxbcContainer.Check(container, out var length));
            Assert.Equal(0, length);
            Assert.Equal("no DXBC container in the 170 bytes of code", DxbcContainer.Find(WithUnityHeader(container), 38, out _, out _));
        }

        [Fact]
        public void AContainerWhoseSizeRunsPastTheCodeIsNotDecoded()
        {
            var cut = GoodDxbc().Take(100).ToArray(); // the size field still says 132

            Assert.Equal("the container's size 132 does not fit the 100 bytes there are", DxbcContainer.Find(WithUnityHeader(cut), 38, out _, out _));
            Assert.Equal("the container header is cut short (20 of 32 bytes)", DxbcContainer.Check(GoodDxbc().Take(20).ToArray(), out _));
            var tooSmall = GoodDxbc();
            SetUInt32(tooSmall, 24, 16);
            Assert.Equal("the container's size 16 does not fit the 132 bytes there are", DxbcContainer.Check(tooSmall, out _));
        }

        [Fact]
        public void AChunkOutsideTheContainerIsNotDecoded()
        {
            var past = GoodDxbc();
            SetUInt32(past, 36, 128); // chunk 1's header would end 4 bytes past the end
            Assert.Equal("chunk 1 at 128 is outside the 132-byte container", DxbcContainer.Check(past, out _));

            var far = GoodDxbc();
            SetUInt32(far, 40, 0xfffffff0);
            Assert.Equal("chunk 2 at 4294967280 is outside the 132-byte container", DxbcContainer.Check(far, out _));

            var table = GoodDxbc();
            SetUInt32(table, 28, 26); // 26 offsets need 104 bytes after the header, the container has 100
            Assert.Equal("26 chunk offsets do not fit in the 132-byte container", DxbcContainer.Check(table, out _));

            var longChunk = GoodDxbc();
            SetUInt32(longChunk, 84 + 4, 41); // the code chunk says one byte more than there is
            Assert.Equal("chunk 2 (SHEX, 41 bytes at 84) runs past the end of the 132-byte container", DxbcContainer.Check(longChunk, out _));
        }

        [Fact]
        public void AContainerWithoutShaderCodeIsNotDecoded()
        {
            Assert.Equal("the container has no shader code (no SHDR or SHEX chunk)", DxbcContainer.Check(Dxbc(("ISGN", 12), ("RDEF", 20)), out _));
            Assert.Null(DxbcContainer.Check(Dxbc(("SHDR", 4)), out _));
        }

        [Fact]
        public void ADxProgramThatFailsTheCheckIsWrittenAsItsHashAndAComment()
        {
            var badMagic = GoodDxbc();
            badMagic[0] = (byte)'X';
            var d3d11 = Segments(
                (CodeEntry(ShaderGpuProgramType.DX11VertexSM50, WithUnityHeader(badMagic)), 0),
                (CodeEntry(ShaderGpuProgramType.DX11PixelSM50, WithUnityHeader(GoodDxbc().Take(100).ToArray())), 0));
            // A DX9 program is a bare token stream (here the ps_3_0 version token and the end token), not a container.
            var d3d9 = Segments((CodeEntry(ShaderGpuProgramType.DX9PixelSM30, new byte[] { 0x00, 0x03, 0xff, 0xff, 0xff, 0xff, 0x00, 0x00 }), 0));
            var vertex = PlayerProgram(1, (0, 0, 0, ShaderGpuProgramType.DX11VertexSM50));
            var fragment = PlayerProgram(1, (0, 1, 0, ShaderGpuProgramType.DX11PixelSM50), (0, 0, 0, ShaderGpuProgramType.DX9PixelSM30));
            vertex.m_ParameterBlobIndices = null;
            fragment.m_ParameterBlobIndices = null;
            var shader = MakeShader(Unity6, new[] { ShaderCompilerPlatform.D3D11, ShaderCompilerPlatform.D3D9 }, new[] { d3d11, d3d9 }, ParsedForm("Test/Dxbc", Pass(vertex, fragment)));

            var text = shader.Convert();

            Assert.Matches(
                "Program \"vp\" \\{\nSubProgram \"d3d11 \" \\{\n" +
                "\"// hash: [0-9a-f]+\n// DXBC program not decoded: no DXBC container in the 170 bytes of code\n\"\n\\}\n\\}\n", text);
            Assert.Matches(
                "Program \"fp\" \\{\nSubProgram \"d3d11 \" \\{\n" +
                "\"// hash: [0-9a-f]+\n// DXBC program not decoded: the container's size 132 does not fit the 100 bytes there are\n\"\n\\}\n" +
                "SubProgram \"d3d9 \" \\{\n" +
                "\"// hash: [0-9a-f]+\n// DXBC program not decoded: no DXBC container in the 8 bytes of code\n\"\n\\}\n\\}\n", text);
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
