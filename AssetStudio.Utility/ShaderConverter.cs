using AssetStudio.PInvoke;
using SharpGen.Runtime;
using SpirV;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Vortice.D3DCompiler;

namespace AssetStudio
{
    public static class ShaderConverter
    {
        public static string Convert(this Shader shader)
        {
            if (shader.m_SubProgramBlob != null) //5.3 - 5.4
            {
                var decompressedBytes = new byte[shader.decompressedSize];
                var numWrite = LZ4.Instance.Decompress(shader.m_SubProgramBlob, decompressedBytes);
                if (numWrite != shader.decompressedSize)
                {
                    throw new IOException($"Lz4 decompression error, write {numWrite} bytes but expected {shader.decompressedSize} bytes");
                }
                var program = new ShaderProgram(new[] { decompressedBytes }, shader);
                return header + program.Export(Encoding.UTF8.GetString(shader.m_Script));
            }

            if (shader.compressedBlob != null) //5.5 and up
            {
                return header + ConvertSerializedShader(shader);
            }

            return header + Encoding.UTF8.GetString(shader.m_Script);
        }

        private static string ConvertSerializedShader(Shader shader)
        {
            var length = shader.platforms.Length;
            var shaderPrograms = new ShaderProgram[length];
            var isUncompressed = shader.assetsFile?.game?.Type.IsGISubGroup() == true;
            for (var i = 0; i < length; i++)
            {
                if (i >= shader.offsets.Length || shader.offsets[i].Length == 0)
                {
                    continue; //no blob for this platform: its programs are written as an error comment
                }
                var segments = new byte[shader.offsets[i].Length][];
                for (var j = 0; j < shader.offsets[i].Length; j++)
                {
                    var offset = shader.offsets[i][j];
                    var compressedLength = shader.compressedLengths[i][j];
                    var decompressedLength = shader.decompressedLengths[i][j];
                    var decompressedBytes = new byte[decompressedLength];
                    if (isUncompressed)
                    {
                        Buffer.BlockCopy(shader.compressedBlob, (int)offset, decompressedBytes, 0, (int)decompressedLength);
                    }
                    else
                    {
                        var numWrite = LZ4.Instance.Decompress(shader.compressedBlob.AsSpan().Slice((int)offset, (int)compressedLength), decompressedBytes.AsSpan().Slice(0, (int)decompressedLength));
                        if (numWrite != decompressedLength)
                        {
                            throw new IOException($"Lz4 decompression error, write {numWrite} bytes but expected {decompressedLength} bytes");
                        }
                    }
                    segments[j] = decompressedBytes;
                }
                shaderPrograms[i] = new ShaderProgram(segments, shader);
            }

            return ConvertSerializedShader(shader.m_ParsedForm, shader.platforms, shaderPrograms);
        }

        private static string ConvertSerializedShader(SerializedShader m_ParsedForm, ShaderCompilerPlatform[] platforms, ShaderProgram[] shaderPrograms)
        {
            var sb = new StringBuilder();
            sb.Append($"Shader \"{m_ParsedForm.m_Name}\" {{\n");

            sb.Append(ConvertSerializedProperties(m_ParsedForm.m_PropInfo));

            foreach (var m_SubShader in m_ParsedForm.m_SubShaders)
            {
                sb.Append(ConvertSerializedSubShader(m_SubShader, platforms, shaderPrograms));
            }

            if (!string.IsNullOrEmpty(m_ParsedForm.m_FallbackName))
            {
                sb.Append($"Fallback \"{m_ParsedForm.m_FallbackName}\"\n");
            }

            if (!string.IsNullOrEmpty(m_ParsedForm.m_CustomEditorName))
            {
                sb.Append($"CustomEditor \"{m_ParsedForm.m_CustomEditorName}\"\n");
            }

            sb.Append("}");
            return sb.ToString();
        }

        private static string ConvertSerializedSubShader(SerializedSubShader m_SubShader, ShaderCompilerPlatform[] platforms, ShaderProgram[] shaderPrograms)
        {
            var sb = new StringBuilder();
            sb.Append("SubShader {\n");
            if (m_SubShader.m_LOD != 0)
            {
                sb.Append($" LOD {m_SubShader.m_LOD}\n");
            }

            sb.Append(ConvertSerializedTagMap(m_SubShader.m_Tags, 1));

            foreach (var m_Passe in m_SubShader.m_Passes)
            {
                sb.Append(ConvertSerializedPass(m_Passe, platforms, shaderPrograms));
            }
            sb.Append("}\n");
            return sb.ToString();
        }

        private static string ConvertSerializedPass(SerializedPass m_Passe, ShaderCompilerPlatform[] platforms, ShaderProgram[] shaderPrograms)
        {
            var sb = new StringBuilder();
            switch (m_Passe.m_Type)
            {
                case PassType.Normal:
                    sb.Append(" Pass ");
                    break;
                case PassType.Use:
                    sb.Append(" UsePass ");
                    break;
                case PassType.Grab:
                    sb.Append(" GrabPass ");
                    break;
            }
            if (m_Passe.m_Type == PassType.Use)
            {
                sb.Append($"\"{m_Passe.m_UseName}\"\n");
            }
            else
            {
                sb.Append("{\n");

                if (m_Passe.m_Type == PassType.Grab)
                {
                    if (!string.IsNullOrEmpty(m_Passe.m_TextureName))
                    {
                        sb.Append($"  \"{m_Passe.m_TextureName}\"\n");
                    }
                }
                else
                {
                    sb.Append(ConvertSerializedShaderState(m_Passe.m_State));

                    // The serialized parameters (m_CommonParameters) name things by index into the pass's name table.
                    var names = new Dictionary<int, string>();
                    foreach (var pair in m_Passe.m_NameIndices ?? new List<KeyValuePair<string, int>>())
                    {
                        names.TryAdd(pair.Value, pair.Key);
                    }

                    sb.Append(ConvertSerializedProgram(m_Passe.progVertex, "vp", platforms, shaderPrograms, names));
                    sb.Append(ConvertSerializedProgram(m_Passe.progFragment, "fp", platforms, shaderPrograms, names));
                    sb.Append(ConvertSerializedProgram(m_Passe.progGeometry, "gp", platforms, shaderPrograms, names));
                    sb.Append(ConvertSerializedProgram(m_Passe.progHull, "hp", platforms, shaderPrograms, names));
                    sb.Append(ConvertSerializedProgram(m_Passe.progDomain, "dp", platforms, shaderPrograms, names));
                    sb.Append(ConvertSerializedProgram(m_Passe.progRayTracing, "rtp", platforms, shaderPrograms, names));
                }
                sb.Append("}\n");
            }
            return sb.ToString();
        }

        /// <summary>
        /// One <c>Program "vp" { ... }</c> block. Editor builds and players before 2021.3.10 / 2022.1.13 list their
        /// programs in <see cref="SerializedProgram.m_SubPrograms"/>; later players leave that empty and use
        /// <see cref="SerializedProgram.m_PlayerSubPrograms"/>.
        /// </summary>
        private static string ConvertSerializedProgram(SerializedProgram program, string name, ShaderCompilerPlatform[] platforms, ShaderProgram[] shaderPrograms, IReadOnlyDictionary<int, string> names)
        {
            // Since 2021.1 the parameters all programs of a SerializedProgram share are kept once, here.
            var common = program?.m_CommonParameters != null ? ShaderSubProgramParameters.FromSerialized(program.m_CommonParameters, names) : null;
            string subPrograms = null;
            if (program?.m_SubPrograms.Count > 0)
            {
                subPrograms = ConvertSerializedSubPrograms(program.m_SubPrograms, platforms, shaderPrograms, common);
            }
            else if (program?.m_PlayerSubPrograms?.Any(x => x.Count > 0) == true)
            {
                subPrograms = ConvertSerializedPlayerSubPrograms(program, platforms, shaderPrograms, common);
            }
            if (subPrograms == null)
            {
                return string.Empty;
            }
            return $"Program \"{name}\" {{\n{subPrograms}}}\n";
        }

        /// <summary>
        /// Programs from <see cref="SerializedProgram.m_SubPrograms"/>. Their code entries carry the parameters after
        /// the code (see <see cref="ShaderSubProgram.Parameters"/>); those are written with the program's common ones.
        /// </summary>
        private static string ConvertSerializedSubPrograms(List<SerializedSubProgram> m_SubPrograms, ShaderCompilerPlatform[] platforms, ShaderProgram[] shaderPrograms, ShaderSubProgramParameters common)
        {
            var sb = new StringBuilder();
            var groups = m_SubPrograms.GroupBy(x => x.m_BlobIndex);
            foreach (var group in groups)
            {
                var programs = group.GroupBy(x => x.m_GpuProgramType);
                foreach (var program in programs)
                {
                    var i = FindPlatform(platforms, program.Key);
                    if (i < 0)
                    {
                        continue;
                    }
                    var subPrograms = program.ToList();
                    var isTier = subPrograms.Count > 1;
                    foreach (var subProgram in subPrograms)
                    {
                        sb.Append($"SubProgram \"{GetPlatformString(platforms[i])} ");
                        if (isTier)
                        {
                            sb.Append($"hw_tier{subProgram.m_ShaderHardwareTier:00} ");
                        }
                        sb.Append("\" {\n");
                        sb.Append(ExportSubProgram(shaderPrograms[i], subProgram.m_BlobIndex,
                            x => x.Parameters != null ? ShaderSubProgramParameters.Merge(x.Parameters, common).Export() : null));
                        sb.Append("\n}\n");
                    }
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// The programs of a player build (2021.3.10 / 2022.1.13 and up). The outer list is indexed by hardware tier
        /// (as Unity's UnityDataTools reads it); the tier is written only when more than one tier has programs.
        /// Each program names its code entry by <see cref="SerializedPlayerSubProgram.m_BlobIndex"/>; its parameter
        /// entry is the one at the same place in <see cref="SerializedProgram.m_ParameterBlobIndices"/>, and is
        /// written with the program's <see cref="SerializedProgram.m_CommonParameters"/>.
        /// </summary>
        private static string ConvertSerializedPlayerSubPrograms(SerializedProgram program, ShaderCompilerPlatform[] platforms, ShaderProgram[] shaderPrograms, ShaderSubProgramParameters common)
        {
            var sb = new StringBuilder();
            var m_PlayerSubPrograms = program.m_PlayerSubPrograms;
            var isTier = m_PlayerSubPrograms.Count(x => x.Count > 0) > 1;
            for (var tier = 0; tier < m_PlayerSubPrograms.Count; tier++)
            {
                for (var k = 0; k < m_PlayerSubPrograms[tier].Count; k++)
                {
                    var subProgram = m_PlayerSubPrograms[tier][k];
                    var i = FindPlatform(platforms, subProgram.m_GpuProgramType);
                    if (i < 0)
                    {
                        continue;
                    }
                    sb.Append($"SubProgram \"{GetPlatformString(platforms[i])} ");
                    if (isTier)
                    {
                        sb.Append($"hw_tier{tier:00} ");
                    }
                    sb.Append("\" {\n");
                    string parameters = null;
                    var parameterIndices = program.m_ParameterBlobIndices;
                    if (shaderPrograms[i] != null && parameterIndices != null && tier < parameterIndices.Length && k < parameterIndices[tier].Length)
                    {
                        parameters = shaderPrograms[i].ExportParameters(parameterIndices[tier][k], common);
                    }
                    sb.Append(ExportSubProgram(shaderPrograms[i], subProgram.m_BlobIndex, _ => parameters));
                    sb.Append("\n}\n");
                }
            }
            return sb.ToString();
        }

        private static int FindPlatform(ShaderCompilerPlatform[] platforms, ShaderGpuProgramType programType)
        {
            for (var i = 0; i < platforms.Length; i++)
            {
                if (CheckGpuProgramUsable(platforms[i], programType))
                {
                    return i;
                }
            }
            return -1;
        }

        private static string ExportSubProgram(ShaderProgram shaderProgram, uint blobIndex, Func<ShaderSubProgram, string> parameters)
        {
            if (shaderProgram == null)
            {
                return "\"// this platform has no sub program blob\"";
            }
            return shaderProgram.ExportSubProgram(blobIndex, parameters);
        }

        private static string ConvertSerializedShaderState(SerializedShaderState m_State)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(m_State.m_Name))
            {
                sb.Append($"  Name \"{m_State.m_Name}\"\n");
            }
            if (m_State.m_LOD != 0)
            {
                sb.Append($"  LOD {m_State.m_LOD}\n");
            }

            sb.Append(ConvertSerializedTagMap(m_State.m_Tags, 2));

            sb.Append(ConvertSerializedShaderRTBlendState(m_State.rtBlend, m_State.rtSeparateBlend));

            if (m_State.alphaToMask.val > 0f)
            {
                sb.Append("  AlphaToMask On\n");
            }

            if (m_State.zClip?.val != 1f) //ZClip On
            {
                sb.Append("  ZClip Off\n");
            }

            if (m_State.zTest.val != 4f) //ZTest LEqual
            {
                sb.Append("  ZTest ");
                switch (m_State.zTest.val) //enum CompareFunction
                {
                    case 0f: //kFuncDisabled
                        sb.Append("Off");
                        break;
                    case 1f: //kFuncNever
                        sb.Append("Never");
                        break;
                    case 2f: //kFuncLess
                        sb.Append("Less");
                        break;
                    case 3f: //kFuncEqual
                        sb.Append("Equal");
                        break;
                    case 5f: //kFuncGreater
                        sb.Append("Greater");
                        break;
                    case 6f: //kFuncNotEqual
                        sb.Append("NotEqual");
                        break;
                    case 7f: //kFuncGEqual
                        sb.Append("GEqual");
                        break;
                    case 8f: //kFuncAlways
                        sb.Append("Always");
                        break;
                }

                sb.Append("\n");
            }

            if (m_State.zWrite.val != 1f) //ZWrite On
            {
                sb.Append("  ZWrite Off\n");
            }

            if (m_State.culling.val != 2f) //Cull Back
            {
                sb.Append("  Cull ");
                switch (m_State.culling.val) //enum CullMode
                {
                    case 0f: //kCullOff
                        sb.Append("Off");
                        break;
                    case 1f: //kCullFront
                        sb.Append("Front");
                        break;
                }
                sb.Append("\n");
            }

            if (m_State.offsetFactor.val != 0f || m_State.offsetUnits.val != 0f)
            {
                sb.Append($"  Offset {Invariant(m_State.offsetFactor.val)}, {Invariant(m_State.offsetUnits.val)}\n");
            }

            if (m_State.stencilRef.val != 0f ||
                m_State.stencilReadMask.val != 255f ||
                m_State.stencilWriteMask.val != 255f ||
                m_State.stencilOp.pass.val != 0f ||
                m_State.stencilOp.fail.val != 0f ||
                m_State.stencilOp.zFail.val != 0f ||
                m_State.stencilOp.comp.val != 8f ||
                m_State.stencilOpFront.pass.val != 0f ||
                m_State.stencilOpFront.fail.val != 0f ||
                m_State.stencilOpFront.zFail.val != 0f ||
                m_State.stencilOpFront.comp.val != 8f ||
                m_State.stencilOpBack.pass.val != 0f ||
                m_State.stencilOpBack.fail.val != 0f ||
                m_State.stencilOpBack.zFail.val != 0f ||
                m_State.stencilOpBack.comp.val != 8f)
            {
                sb.Append("  Stencil {\n");
                if (m_State.stencilRef.val != 0f)
                {
                    sb.Append($"   Ref {Invariant(m_State.stencilRef.val)}\n");
                }
                if (m_State.stencilReadMask.val != 255f)
                {
                    sb.Append($"   ReadMask {Invariant(m_State.stencilReadMask.val)}\n");
                }
                if (m_State.stencilWriteMask.val != 255f)
                {
                    sb.Append($"   WriteMask {Invariant(m_State.stencilWriteMask.val)}\n");
                }
                if (m_State.stencilOp.pass.val != 0f ||
                    m_State.stencilOp.fail.val != 0f ||
                    m_State.stencilOp.zFail.val != 0f ||
                    m_State.stencilOp.comp.val != 8f)
                {
                    sb.Append(ConvertSerializedStencilOp(m_State.stencilOp, ""));
                }
                if (m_State.stencilOpFront.pass.val != 0f ||
                    m_State.stencilOpFront.fail.val != 0f ||
                    m_State.stencilOpFront.zFail.val != 0f ||
                    m_State.stencilOpFront.comp.val != 8f)
                {
                    sb.Append(ConvertSerializedStencilOp(m_State.stencilOpFront, "Front"));
                }
                if (m_State.stencilOpBack.pass.val != 0f ||
                    m_State.stencilOpBack.fail.val != 0f ||
                    m_State.stencilOpBack.zFail.val != 0f ||
                    m_State.stencilOpBack.comp.val != 8f)
                {
                    sb.Append(ConvertSerializedStencilOp(m_State.stencilOpBack, "Back"));
                }
                sb.Append("  }\n");
            }

            if (m_State.fogMode != FogMode.Unknown ||
                m_State.fogColor.x.val != 0f ||
                m_State.fogColor.y.val != 0f ||
                m_State.fogColor.z.val != 0f ||
                m_State.fogColor.w.val != 0f ||
                m_State.fogDensity.val != 0f ||
                m_State.fogStart.val != 0f ||
                m_State.fogEnd.val != 0f)
            {
                sb.Append("  Fog {\n");
                if (m_State.fogMode != FogMode.Unknown)
                {
                    sb.Append("   Mode ");
                    switch (m_State.fogMode)
                    {
                        case FogMode.Disabled:
                            sb.Append("Off");
                            break;
                        case FogMode.Linear:
                            sb.Append("Linear");
                            break;
                        case FogMode.Exp:
                            sb.Append("Exp");
                            break;
                        case FogMode.Exp2:
                            sb.Append("Exp2");
                            break;
                    }
                    sb.Append("\n");
                }
                if (m_State.fogColor.x.val != 0f ||
                    m_State.fogColor.y.val != 0f ||
                    m_State.fogColor.z.val != 0f ||
                    m_State.fogColor.w.val != 0f)
                {
                    sb.AppendFormat("   Color ({0},{1},{2},{3})\n",
                        m_State.fogColor.x.val.ToString(CultureInfo.InvariantCulture),
                        m_State.fogColor.y.val.ToString(CultureInfo.InvariantCulture),
                        m_State.fogColor.z.val.ToString(CultureInfo.InvariantCulture),
                        m_State.fogColor.w.val.ToString(CultureInfo.InvariantCulture));
                }
                if (m_State.fogDensity.val != 0f)
                {
                    sb.Append($"   Density {m_State.fogDensity.val.ToString(CultureInfo.InvariantCulture)}\n");
                }
                if (m_State.fogStart.val != 0f ||
                    m_State.fogEnd.val != 0f)
                {
                    sb.Append($"   Range {m_State.fogStart.val.ToString(CultureInfo.InvariantCulture)}, {m_State.fogEnd.val.ToString(CultureInfo.InvariantCulture)}\n");
                }
                sb.Append("  }\n");
            }

            if (m_State.lighting)
            {
                sb.Append($"  Lighting {(m_State.lighting ? "On" : "Off")}\n");
            }

            sb.Append($"  GpuProgramID {m_State.gpuProgramID}\n");

            return sb.ToString();
        }

        private static string ConvertSerializedStencilOp(SerializedStencilOp stencilOp, string suffix)
        {
            var sb = new StringBuilder();
            sb.Append($"   Comp{suffix} {ConvertStencilComp(stencilOp.comp)}\n");
            sb.Append($"   Pass{suffix} {ConvertStencilOp(stencilOp.pass)}\n");
            sb.Append($"   Fail{suffix} {ConvertStencilOp(stencilOp.fail)}\n");
            sb.Append($"   ZFail{suffix} {ConvertStencilOp(stencilOp.zFail)}\n");
            return sb.ToString();
        }

        private static string ConvertStencilOp(SerializedShaderFloatValue op)
        {
            switch (op.val)
            {
                case 0f:
                default:
                    return "Keep";
                case 1f:
                    return "Zero";
                case 2f:
                    return "Replace";
                case 3f:
                    return "IncrSat";
                case 4f:
                    return "DecrSat";
                case 5f:
                    return "Invert";
                case 6f:
                    return "IncrWrap";
                case 7f:
                    return "DecrWrap";
            }
        }

        private static string ConvertStencilComp(SerializedShaderFloatValue comp)
        {
            switch (comp.val)
            {
                case 0f:
                    return "Disabled";
                case 1f:
                    return "Never";
                case 2f:
                    return "Less";
                case 3f:
                    return "Equal";
                case 4f:
                    return "LEqual";
                case 5f:
                    return "Greater";
                case 6f:
                    return "NotEqual";
                case 7f:
                    return "GEqual";
                case 8f:
                default:
                    return "Always";
            }
        }

        private static string ConvertSerializedShaderRTBlendState(List<SerializedShaderRTBlendState> rtBlend, bool rtSeparateBlend)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < rtBlend.Count; i++)
            {
                var blend = rtBlend[i];
                if (blend.srcBlend.val != 1f ||
                    blend.destBlend.val != 0f ||
                    blend.srcBlendAlpha.val != 1f ||
                    blend.destBlendAlpha.val != 0f)
                {
                    sb.Append("  Blend ");
                    if (i != 0 || rtSeparateBlend)
                    {
                        sb.Append($"{i} ");
                    }
                    sb.Append($"{ConvertBlendFactor(blend.srcBlend)} {ConvertBlendFactor(blend.destBlend)}");
                    if (blend.srcBlendAlpha.val != 1f ||
                        blend.destBlendAlpha.val != 0f)
                    {
                        sb.Append($", {ConvertBlendFactor(blend.srcBlendAlpha)} {ConvertBlendFactor(blend.destBlendAlpha)}");
                    }
                    sb.Append("\n");
                }

                if (blend.blendOp.val != 0f ||
                    blend.blendOpAlpha.val != 0f)
                {
                    sb.Append("  BlendOp ");
                    if (i != 0 || rtSeparateBlend)
                    {
                        sb.Append($"{i} ");
                    }
                    sb.Append(ConvertBlendOp(blend.blendOp));
                    if (blend.blendOpAlpha.val != 0f)
                    {
                        sb.Append($", {ConvertBlendOp(blend.blendOpAlpha)}");
                    }
                    sb.Append("\n");
                }

                var val = (int)blend.colMask.val;
                if (val != 0xf)
                {
                    sb.Append("  ColorMask ");
                    if (val == 0)
                    {
                        sb.Append(0);
                    }
                    else
                    {
                        if ((val & 0x2) != 0)
                        {
                            sb.Append("R");
                        }
                        if ((val & 0x4) != 0)
                        {
                            sb.Append("G");
                        }
                        if ((val & 0x8) != 0)
                        {
                            sb.Append("B");
                        }
                        if ((val & 0x1) != 0)
                        {
                            sb.Append("A");
                        }
                    }
                    sb.Append($" {i}\n");
                }
            }
            return sb.ToString();
        }

        private static string ConvertBlendOp(SerializedShaderFloatValue op)
        {
            switch (op.val)
            {
                case 0f:
                default:
                    return "Add";
                case 1f:
                    return "Sub";
                case 2f:
                    return "RevSub";
                case 3f:
                    return "Min";
                case 4f:
                    return "Max";
                case 5f:
                    return "LogicalClear";
                case 6f:
                    return "LogicalSet";
                case 7f:
                    return "LogicalCopy";
                case 8f:
                    return "LogicalCopyInverted";
                case 9f:
                    return "LogicalNoop";
                case 10f:
                    return "LogicalInvert";
                case 11f:
                    return "LogicalAnd";
                case 12f:
                    return "LogicalNand";
                case 13f:
                    return "LogicalOr";
                case 14f:
                    return "LogicalNor";
                case 15f:
                    return "LogicalXor";
                case 16f:
                    return "LogicalEquiv";
                case 17f:
                    return "LogicalAndReverse";
                case 18f:
                    return "LogicalAndInverted";
                case 19f:
                    return "LogicalOrReverse";
                case 20f:
                    return "LogicalOrInverted";
            }
        }

        private static string ConvertBlendFactor(SerializedShaderFloatValue factor)
        {
            switch (factor.val)
            {
                case 0f:
                    return "Zero";
                case 1f:
                default:
                    return "One";
                case 2f:
                    return "DstColor";
                case 3f:
                    return "SrcColor";
                case 4f:
                    return "OneMinusDstColor";
                case 5f:
                    return "SrcAlpha";
                case 6f:
                    return "OneMinusSrcColor";
                case 7f:
                    return "DstAlpha";
                case 8f:
                    return "OneMinusDstAlpha";
                case 9f:
                    return "SrcAlphaSaturate";
                case 10f:
                    return "OneMinusSrcAlpha";
            }
        }

        private static string ConvertSerializedTagMap(SerializedTagMap m_Tags, int intent)
        {
            var sb = new StringBuilder();
            if (m_Tags.tags.Count > 0)
            {
                sb.Append(new string(' ', intent));
                sb.Append("Tags { ");
                foreach (var pair in m_Tags.tags)
                {
                    sb.Append($"\"{pair.Key}\" = \"{pair.Value}\" ");
                }
                sb.Append("}\n");
            }
            return sb.ToString();
        }

        private static string ConvertSerializedProperties(SerializedProperties m_PropInfo)
        {
            var sb = new StringBuilder();
            sb.Append("Properties {\n");
            foreach (var m_Prop in m_PropInfo.m_Props)
            {
                sb.Append(ConvertSerializedProperty(m_Prop));
            }
            sb.Append("}\n");
            return sb.ToString();
        }

        private static string ConvertSerializedProperty(SerializedProperty m_Prop)
        {
            var sb = new StringBuilder();
            foreach (var m_Attribute in m_Prop.m_Attributes)
            {
                sb.Append($"[{m_Attribute}] ");
            }
            foreach (var flag in Enum.GetValues<SerializedPropertyFlag>().Where(x => m_Prop.m_Flags.HasFlag(x)))
            {
                sb.Append($"[{flag}] ");
            }
            sb.Append($"{m_Prop.m_Name} (\"{m_Prop.m_Description}\", ");
            switch (m_Prop.m_Type)
            {
                case SerializedPropertyType.Color:
                    sb.Append("Color");
                    break;
                case SerializedPropertyType.Vector:
                    sb.Append("Vector");
                    break;
                case SerializedPropertyType.Float:
                    sb.Append("Float");
                    break;
                case SerializedPropertyType.Range:
                    sb.Append($"Range({Invariant(m_Prop.m_DefValue[1])}, {Invariant(m_Prop.m_DefValue[2])})");
                    break;
                case SerializedPropertyType.Int:
                    sb.Append("Integer");
                    break;
                case SerializedPropertyType.Texture:
                    sb.Append(GetTextureDimensionString(m_Prop.m_DefTexture.m_TexDim));
                    break;
                default:
                    sb.Append($"Unknown{(int)m_Prop.m_Type}");
                    break;
            }
            sb.Append(") = ");
            switch (m_Prop.m_Type)
            {
                case SerializedPropertyType.Float:
                case SerializedPropertyType.Range:
                case SerializedPropertyType.Int:
                    sb.Append(Invariant(m_Prop.m_DefValue[0]));
                    break;
                case SerializedPropertyType.Texture:
                    sb.Append($"\"{m_Prop.m_DefTexture.m_DefaultName}\" {{ }}");
                    break;
                default: //Color, Vector and unknown types
                    sb.Append($"({Invariant(m_Prop.m_DefValue[0])},{Invariant(m_Prop.m_DefValue[1])},{Invariant(m_Prop.m_DefValue[2])},{Invariant(m_Prop.m_DefValue[3])})");
                    break;
            }
            sb.Append("\n");
            return sb.ToString();
        }

        /// <summary>A float as ShaderLab writes it: '.' as the decimal separator whatever the current culture.</summary>
        private static string Invariant(float value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>A texture dimension as ShaderLab writes it (2D, Cube...); null for None, Unknown and values past CubeArray.</summary>
        internal static string GetTextureDimensionString(TextureDimension dimension)
        {
            switch (dimension)
            {
                case TextureDimension.Any:
                    return "any";
                case TextureDimension.Tex2D:
                    return "2D";
                case TextureDimension.Tex3D:
                    return "3D";
                case TextureDimension.Cube:
                    return "Cube";
                case TextureDimension.Tex2DArray:
                    return "2DArray";
                case TextureDimension.CubeArray:
                    return "CubeArray";
                default:
                    return null;
            }
        }

        private static bool CheckGpuProgramUsable(ShaderCompilerPlatform platform, ShaderGpuProgramType programType)
        {
            switch (platform)
            {
                case ShaderCompilerPlatform.GL:
                    return programType == ShaderGpuProgramType.GLLegacy;
                case ShaderCompilerPlatform.D3D9:
                    return programType == ShaderGpuProgramType.DX9VertexSM20
                        || programType == ShaderGpuProgramType.DX9VertexSM30
                        || programType == ShaderGpuProgramType.DX9PixelSM20
                        || programType == ShaderGpuProgramType.DX9PixelSM30;
                case ShaderCompilerPlatform.Xbox360:
                case ShaderCompilerPlatform.PS3:
                case ShaderCompilerPlatform.PSP2:
                case ShaderCompilerPlatform.PS4:
                case ShaderCompilerPlatform.XboxOne:
                case ShaderCompilerPlatform.N3DS:
                case ShaderCompilerPlatform.WiiU:
                case ShaderCompilerPlatform.Switch:
                case ShaderCompilerPlatform.XboxOneD3D12:
                case ShaderCompilerPlatform.GameCoreXboxOne:
                case ShaderCompilerPlatform.GameCoreScarlett:
                case ShaderCompilerPlatform.PS5:
                    return programType == ShaderGpuProgramType.ConsoleVS
                        || programType == ShaderGpuProgramType.ConsoleFS
                        || programType == ShaderGpuProgramType.ConsoleHS
                        || programType == ShaderGpuProgramType.ConsoleDS
                        || programType == ShaderGpuProgramType.ConsoleGS;
                case ShaderCompilerPlatform.PS5NGGC:
                    return programType == ShaderGpuProgramType.PS5NGGC;
                case ShaderCompilerPlatform.D3D11:
                    return programType == ShaderGpuProgramType.DX11VertexSM40
                        || programType == ShaderGpuProgramType.DX11VertexSM50
                        || programType == ShaderGpuProgramType.DX11PixelSM40
                        || programType == ShaderGpuProgramType.DX11PixelSM50
                        || programType == ShaderGpuProgramType.DX11GeometrySM40
                        || programType == ShaderGpuProgramType.DX11GeometrySM50
                        || programType == ShaderGpuProgramType.DX11HullSM50
                        || programType == ShaderGpuProgramType.DX11DomainSM50;
                case ShaderCompilerPlatform.GLES20:
                    return programType == ShaderGpuProgramType.GLES;
                case ShaderCompilerPlatform.D3D11_9x:
                    return programType == ShaderGpuProgramType.DX10Level9Vertex
                        || programType == ShaderGpuProgramType.DX10Level9Pixel;
                case ShaderCompilerPlatform.GLES3Plus:
                    return programType == ShaderGpuProgramType.GLES31AEP
                        || programType == ShaderGpuProgramType.GLES31
                        || programType == ShaderGpuProgramType.GLES3;
                case ShaderCompilerPlatform.Metal:
                    return programType == ShaderGpuProgramType.MetalVS
                        || programType == ShaderGpuProgramType.MetalFS;
                case ShaderCompilerPlatform.OpenGLCore:
                    return programType == ShaderGpuProgramType.GLCore32
                        || programType == ShaderGpuProgramType.GLCore41
                        || programType == ShaderGpuProgramType.GLCore43;
                case ShaderCompilerPlatform.Vulkan:
                    return programType == ShaderGpuProgramType.SPIRV;
                default: //NaCl and Flash (obsolete), PSM and platforms newer than this list: no program type is known for them
                    return false;
            }
        }

        public static string GetPlatformString(ShaderCompilerPlatform platform)
        {
            switch (platform)
            {
                case ShaderCompilerPlatform.GL:
                    return "openGL";
                case ShaderCompilerPlatform.D3D9:
                    return "d3d9";
                case ShaderCompilerPlatform.Xbox360:
                    return "xbox360";
                case ShaderCompilerPlatform.PS3:
                    return "ps3";
                case ShaderCompilerPlatform.D3D11:
                    return "d3d11";
                case ShaderCompilerPlatform.GLES20:
                    return "gles";
                case ShaderCompilerPlatform.NaCl:
                    return "glesdesktop";
                case ShaderCompilerPlatform.Flash:
                    return "flash";
                case ShaderCompilerPlatform.D3D11_9x:
                    return "d3d11_9x";
                case ShaderCompilerPlatform.GLES3Plus:
                    return "gles3";
                case ShaderCompilerPlatform.PSP2:
                    return "psp2";
                case ShaderCompilerPlatform.PS4:
                    return "ps4";
                case ShaderCompilerPlatform.XboxOne:
                    return "xboxone";
                case ShaderCompilerPlatform.PSM:
                    return "psm";
                case ShaderCompilerPlatform.Metal:
                    return "metal";
                case ShaderCompilerPlatform.OpenGLCore:
                    return "glcore";
                case ShaderCompilerPlatform.N3DS:
                    return "n3ds";
                case ShaderCompilerPlatform.WiiU:
                    return "wiiu";
                case ShaderCompilerPlatform.Vulkan:
                    return "vulkan";
                case ShaderCompilerPlatform.Switch:
                    return "switch";
                case ShaderCompilerPlatform.XboxOneD3D12:
                    return "xboxone_d3d12";
                case ShaderCompilerPlatform.GameCoreXboxOne:
                    return "xboxone";
                case ShaderCompilerPlatform.GameCoreScarlett:
                    return "xbox_scarlett";
                case ShaderCompilerPlatform.PS5:
                    return "ps5";
                case ShaderCompilerPlatform.PS5NGGC:
                    return "ps5_nggc";
                default:
                    return "unknown";
            }
        }

        private static string header = "//////////////////////////////////////////\n" +
                                      "//\n" +
                                      "// NOTE: This is *not* a valid shader file\n" +
                                      "//\n" +
                                      "///////////////////////////////////////////\n";
    }

    public class ShaderSubProgramEntry
    {
        public int Offset;
        public int Length;
        public int Segment;

        public ShaderSubProgramEntry(EndianBinaryReader reader, int[] version)
        {
            Offset = reader.ReadInt32();
            Length = reader.ReadInt32();
            if (version[0] > 2019 || (version[0] == 2019 && version[1] >= 3)) //2019.3 and up
            {
                Segment = reader.ReadInt32();
            }
        }
    }

    /// <summary>
    /// The sub program blob of one platform: a table of entries (offset, length and, from 2019.3, the segment
    /// that holds the entry) followed by the entries themselves.
    /// </summary>
    /// <remarks>
    /// An entry is read only when a sub program asks for it by its blob index. Since 2021.3.10 / 2022.1.13 a player
    /// build also stores parameter entries in the blob (the constant buffers and bindings of the programs, named by
    /// <see cref="SerializedProgram.m_ParameterBlobIndices"/>). They start with the same version number as a program
    /// but are not programs, so the blob cannot be read as a list of programs.
    /// </remarks>
    public class ShaderProgram
    {
        public ShaderSubProgramEntry[] entries;

        private readonly byte[][] segments;
        private readonly string shaderName;
        private readonly bool hasUpdatedGpuProgram = false;
        private readonly Dictionary<uint, ShaderSubProgram> subPrograms = new Dictionary<uint, ShaderSubProgram>();
        private readonly Dictionary<uint, string> exports = new Dictionary<uint, string>();
        private readonly HashSet<uint> unreadable = new HashSet<uint>();
        private readonly Dictionary<uint, ShaderSubProgramParameters> parameters = new Dictionary<uint, ShaderSubProgramParameters>();
        private readonly Dictionary<uint, string> parameterErrors = new Dictionary<uint, string>();

        /// <param name="segments">The decompressed segments of the blob, in order. The entry table is at the start of segment 0.</param>
        public ShaderProgram(byte[][] segments, Shader shader)
        {
            this.segments = segments;
            shaderName = shader.Name;
            using (var reader = new EndianBinaryReader(new MemoryStream(segments[0], false), EndianType.LittleEndian))
            {
                var subProgramsCapacity = reader.ReadInt32();
                if (subProgramsCapacity < 0 || subProgramsCapacity > reader.Remaining / 8)
                {
                    throw new InvalidDataException($"Shader sub program blob has an entry count of {subProgramsCapacity}");
                }
                entries = new ShaderSubProgramEntry[subProgramsCapacity];
                for (int i = 0; i < subProgramsCapacity; i++)
                {
                    entries[i] = new ShaderSubProgramEntry(reader, shader.version);
                }
            }
            if (shader.assetsFile?.game?.Type.IsGI() == true)
            {
                hasUpdatedGpuProgram = SerializedSubProgram.HasInstancedStructuredBuffers(shader.serializedType) || SerializedSubProgram.HasGlobalLocalKeywordIndices(shader.serializedType);
            }
        }

        /// <summary>Reads the program at <paramref name="blobIndex"/> (once; later calls return the same object).</summary>
        public ShaderSubProgram GetSubProgram(uint blobIndex)
        {
            if (subPrograms.TryGetValue(blobIndex, out var subProgram))
            {
                return subProgram;
            }
            using (var reader = OpenEntry(blobIndex))
            {
                subProgram = new ShaderSubProgram(reader, hasUpdatedGpuProgram);
            }
            subPrograms[blobIndex] = subProgram;
            return subProgram;
        }

        /// <summary>
        /// Reads the parameter entry at <paramref name="blobIndex"/> (2021.3.10 / 2022.1.13 and up): a version number,
        /// then the parameters, which must end exactly where the entry does. Read once; later calls return the same
        /// object.
        /// </summary>
        public ShaderSubProgramParameters GetParameters(uint blobIndex)
        {
            if (parameters.TryGetValue(blobIndex, out var result))
            {
                return result;
            }
            using (var reader = OpenEntry(blobIndex))
            {
                var version = reader.ReadInt32();
                result = ShaderSubProgramParameters.Read(reader, version);
                if (reader.Remaining != 0)
                {
                    throw new InvalidDataException($"the parameters end {reader.Remaining} bytes before the end of entry {blobIndex}");
                }
            }
            parameters[blobIndex] = result;
            return result;
        }

        /// <summary>
        /// The parameter lines of a player program: its parameter entry at <paramref name="blobIndex"/> together with
        /// the <paramref name="common"/> parameters of its SerializedProgram. An entry that cannot be read is logged
        /// as a warning (once) and written as a comment line.
        /// </summary>
        public string ExportParameters(uint blobIndex, ShaderSubProgramParameters common)
        {
            if (parameterErrors.TryGetValue(blobIndex, out var error))
            {
                return error;
            }
            try
            {
                return ShaderSubProgramParameters.Merge(GetParameters(blobIndex), common).Export();
            }
            catch (Exception e)
            {
                Logger.Warning($"Shader \"{shaderName}\": parameters {blobIndex} could not be read: {e.Message}");
                error = $"// parameters {blobIndex} could not be read: {e.Message}\n";
                parameterErrors[blobIndex] = error;
                return error;
            }
        }

        private EndianBinaryReader OpenEntry(uint blobIndex)
        {
            if (blobIndex >= entries.Length)
            {
                throw new InvalidDataException($"blob index {blobIndex} is not in the blob ({entries.Length} entries)");
            }
            var entry = entries[blobIndex];
            if (entry.Segment < 0 || entry.Segment >= segments.Length)
            {
                throw new InvalidDataException($"entry {blobIndex} is in segment {entry.Segment}, the blob has {segments.Length}");
            }
            var segment = segments[entry.Segment];
            if (entry.Offset < 0 || entry.Offset >= segment.Length)
            {
                throw new InvalidDataException($"entry {blobIndex} starts at {entry.Offset}, segment {entry.Segment} is {segment.Length} bytes");
            }
            // Entries before 2019.3 may not give a usable length; then the entry runs to the end of the segment.
            var length = entry.Length > 0 && entry.Length <= segment.Length - entry.Offset ? entry.Length : segment.Length - entry.Offset;
            return new EndianBinaryReader(new MemoryStream(segment, entry.Offset, length, false), EndianType.LittleEndian);
        }

        /// <summary>
        /// The text of the program at <paramref name="blobIndex"/>, as <see cref="ShaderSubProgram.Export"/> writes it.
        /// A program that cannot be read is logged as a warning and written as a comment, so the rest of the shader is
        /// still exported.
        /// </summary>
        public string ExportSubProgram(uint blobIndex) => ExportSubProgram(blobIndex, null);

        /// <summary>
        /// The text of the program at <paramref name="blobIndex"/>: its keywords, then the lines
        /// <paramref name="parameters"/> gives for it (none when it is null or gives null), then its code. The code is
        /// decompiled once per entry, whichever parameters are written with it.
        /// </summary>
        public string ExportSubProgram(uint blobIndex, Func<ShaderSubProgram, string> parameters)
        {
            if (!exports.TryGetValue(blobIndex, out var code))
            {
                try
                {
                    code = GetSubProgram(blobIndex).ExportCode();
                }
                catch (Exception e)
                {
                    Logger.Warning($"Shader \"{shaderName}\": sub program {blobIndex} could not be read: {e.Message}");
                    code = $"\"// sub program {blobIndex} could not be read: {e.Message}\"";
                    unreadable.Add(blobIndex);
                }
                exports[blobIndex] = code;
            }
            if (unreadable.Contains(blobIndex))
            {
                return code;
            }
            var subProgram = subPrograms[blobIndex];
            return subProgram.ExportKeywords() + parameters?.Invoke(subProgram) + code;
        }

        public string Export(string shader)
        {
            var evaluator = new MatchEvaluator(match =>
            {
                var index = uint.Parse(match.Groups[1].Value.Trim(), CultureInfo.InvariantCulture);
                return ExportSubProgram(index);
            });
            shader = Regex.Replace(shader, "GpuProgramIndex (.+)", evaluator);
            return shader;
        }
    }

    public class ShaderSubProgram
    {
        private int m_Version;
        public ShaderGpuProgramType m_ProgramType;
        public string[] m_Keywords;
        public string[] m_LocalKeywords;
        public byte[] m_ProgramCode;

        /// <summary>
        /// The parameters stored after the code and bind channels, as blobs did before 2021.3.10 / 2022.1.13 (later
        /// players keep them in a parameter entry of their own). Null when the entry has none, or when what follows
        /// the code is not laid out as this reader expects: they are then left out, and the code is still written.
        /// </summary>
        public ShaderSubProgramParameters Parameters;

        public ShaderSubProgram(EndianBinaryReader reader, bool hasUpdatedGpuProgram)
        {
            //LoadGpuProgramFromData
            //201509030 - Unity 5.3
            //201510240 - Unity 5.4
            //201608170 - Unity 5.5
            //201609010 - Unity 5.6, 2017.1 & 2017.2
            //201708220 - Unity 2017.3, Unity 2017.4 & Unity 2018.1
            //201802150 - Unity 2018.2 & Unity 2018.3
            //201806140 - Unity 2019.1~2021.1
            //202012090 - Unity 2021.2
            m_Version = reader.ReadInt32();
            if (hasUpdatedGpuProgram && m_Version > 201806140)
            {
                m_Version = 201806140;
            }
            m_ProgramType = (ShaderGpuProgramType)reader.ReadInt32();
            reader.BaseStream.Position += 12;
            if (m_Version >= 201608170)
            {
                reader.BaseStream.Position += 4;
            }
            var m_KeywordsSize = reader.ReadInt32();
            m_Keywords = new string[m_KeywordsSize];
            for (int i = 0; i < m_KeywordsSize; i++)
            {
                m_Keywords[i] = reader.ReadAlignedString();
            }
            if (m_Version >= 201806140 && m_Version < 202012090)
            {
                var m_LocalKeywordsSize = reader.ReadInt32();
                m_LocalKeywords = new string[m_LocalKeywordsSize];
                for (int i = 0; i < m_LocalKeywordsSize; i++)
                {
                    m_LocalKeywords[i] = reader.ReadAlignedString();
                }
            }
            var programCodeLength = reader.ReadInt32();
            if (programCodeLength < 0 || programCodeLength > reader.Remaining)
            {
                throw new InvalidDataException($"program code length {programCodeLength} does not fit the {reader.Remaining} bytes left in the entry");
            }
            m_ProgramCode = reader.ReadBytes(programCodeLength);
            reader.AlignStream();

            try
            {
                ReadParameters(reader);
            }
            catch (Exception e)
            {
                Parameters = null;
                Logger.Verbose($"Shader sub program parameters left out: {e.Message}");
            }
        }

        /// <summary>
        /// After the code: the source map and the bind channels (source, target), then, in blobs that keep each
        /// program's parameters with its code, the parameters without a version number of their own
        /// (AssetRipper's ShaderSubProgram reads them the same way).
        /// </summary>
        private void ReadParameters(EndianBinaryReader reader)
        {
            if (reader.Remaining < 8)
            {
                return;
            }
            reader.ReadInt32(); // source map
            var bindCount = reader.ReadInt32();
            if (bindCount < 0 || bindCount > reader.Remaining / 8)
            {
                throw new InvalidDataException($"bind channel count {bindCount}");
            }
            reader.BaseStream.Position += bindCount * 8L;
            if (reader.Remaining == 0)
            {
                return;
            }
            var parameters = ShaderSubProgramParameters.Read(reader, m_Version);
            if (reader.Remaining != 0)
            {
                throw new InvalidDataException($"the parameters end {reader.Remaining} bytes before the end of the entry");
            }
            Parameters = parameters;
        }

        public string Export() => ExportKeywords() + ExportCode();

        /// <summary>The <c>Keywords { ... }</c> and <c>Local Keywords { ... }</c> lines; empty when there are none.</summary>
        public string ExportKeywords()
        {
            var sb = new StringBuilder();
            if (m_Keywords.Length > 0)
            {
                sb.Append("Keywords { ");
                foreach (string keyword in m_Keywords)
                {
                    sb.Append($"\"{keyword}\" ");
                }
                sb.Append("}\n");
            }
            if (m_LocalKeywords != null && m_LocalKeywords.Length > 0)
            {
                sb.Append("Local Keywords { ");
                foreach (string keyword in m_LocalKeywords)
                {
                    sb.Append($"\"{keyword}\" ");
                }
                sb.Append("}\n");
            }
            return sb.ToString();
        }

        /// <summary>The program's code in quotes, decompiled or disassembled where a decompiler is known for its type.</summary>
        public string ExportCode()
        {
            var sb = new StringBuilder();
            sb.Append("\"");
            if (m_ProgramCode.Length > 0)
            {
                switch (m_ProgramType)
                {
                    case ShaderGpuProgramType.GLLegacy:
                    case ShaderGpuProgramType.GLES31AEP:
                    case ShaderGpuProgramType.GLES31:
                    case ShaderGpuProgramType.GLES3:
                    case ShaderGpuProgramType.GLES:
                    case ShaderGpuProgramType.GLCore32:
                    case ShaderGpuProgramType.GLCore41:
                    case ShaderGpuProgramType.GLCore43:
                        sb.Append($"// hash: {ComputeHash64(m_ProgramCode):x8}\n");
                        sb.Append(Encoding.UTF8.GetString(m_ProgramCode));
                        break;
                    case ShaderGpuProgramType.DX9VertexSM20:
                    case ShaderGpuProgramType.DX9VertexSM30:
                    case ShaderGpuProgramType.DX9PixelSM20:
                    case ShaderGpuProgramType.DX9PixelSM30:
                        {
                            // A DX9 program is a bare SM2/SM3 token stream, not a DXBC container, so it is not given
                            // to the disassembler (which never decoded one here: see DxbcContainer.Disassemble).
                            sb.Append($"// hash: {ComputeHash64(m_ProgramCode):x8}\n");
                            var error = DxbcContainer.Find(m_ProgramCode, 0, out var offset, out var length);
                            if (error != null)
                            {
                                sb.Append($"// DXBC program not decoded: {error}\n");
                                break;
                            }
                            try
                            {
                                sb.Append(DxbcContainer.Disassemble(m_ProgramCode.AsSpan(offset, length).ToArray()));
                            }
                            catch (Exception e)
                            {
                                sb.Append($"// disassembly error {e.Message}\n");
                            }

                            break;
                        }
                    case ShaderGpuProgramType.DX10Level9Vertex:
                    case ShaderGpuProgramType.DX10Level9Pixel:
                    case ShaderGpuProgramType.DX11VertexSM40:
                    case ShaderGpuProgramType.DX11VertexSM50:
                    case ShaderGpuProgramType.DX11PixelSM40:
                    case ShaderGpuProgramType.DX11PixelSM50:
                    case ShaderGpuProgramType.DX11GeometrySM40:
                    case ShaderGpuProgramType.DX11GeometrySM50:
                    case ShaderGpuProgramType.DX11HullSM50:
                    case ShaderGpuProgramType.DX11DomainSM50:
                        {
                            int type = m_ProgramCode[0];
                            int start = 1;
                            if (type > 0)
                            {
                                if (type == 1)
                                {
                                    start = 6;
                                }
                                else if (type == 2)
                                {
                                    start = 38;
                                }
                            }

                            var buffSpan = m_ProgramCode.AsSpan(start);

                            sb.Append($"// hash: {ComputeHash64(buffSpan):x8}\n");
                            // The native decompiler and disassembler trust the container's sizes and offsets: they
                            // get only a container that has been checked, and only its own bytes.
                            var error = DxbcContainer.Find(m_ProgramCode, start, out var offset, out var length);
                            if (error != null)
                            {
                                Logger.Verbose($"DXBC program not decoded: {error}");
                                sb.Append($"// DXBC program not decoded: {error}\n");
                                break;
                            }
                            var container = m_ProgramCode.AsSpan(offset, length).ToArray();
                            try
                            {
                                HLSLDecompiler.DecompileShader(container, container.Length, out var hlslText);
                                sb.Append(hlslText);
                            }
                            catch (Exception e)
                            {
                                Logger.Verbose($"Decompile error {e.Message}");
                                Logger.Verbose($"Attempting to disassemble...");

                                try
                                {
                                    sb.Append(DxbcContainer.Disassemble(container));
                                }
                                catch (Exception ex)
                                {
                                    sb.Append($"// decompile/disassembly error {ex.Message}\n");
                                }
                            }
                            break;
                        }
                    case ShaderGpuProgramType.MetalVS:
                    case ShaderGpuProgramType.MetalFS:
                        sb.Append($"// hash: {ComputeHash64(m_ProgramCode):x8}\n");
                        using (var reader = new EndianBinaryReader(new MemoryStream(m_ProgramCode), EndianType.LittleEndian))
                        {
                            var fourCC = reader.ReadUInt32();
                            if (fourCC == 0xf00dcafe)
                            {
                                int offset = reader.ReadInt32();
                                reader.BaseStream.Position = offset;
                            }
                            var entryName = reader.ReadStringToNull();
                            var buff = reader.ReadBytes((int)(reader.BaseStream.Length - reader.BaseStream.Position));
                            sb.Append(Encoding.UTF8.GetString(buff));
                        }
                        break;
                    case ShaderGpuProgramType.SPIRV:
                        try
                        {
                            sb.Append($"// hash: {ComputeHash64(m_ProgramCode):x8}\n");
                            sb.Append(SpirVShaderConverter.Convert(m_ProgramCode));
                        }
                        catch (Exception e)
                        {
                            sb.Append($"// disassembly error {e.Message}\n");
                        }
                        break;
                    case ShaderGpuProgramType.ConsoleVS:
                    case ShaderGpuProgramType.ConsoleFS:
                    case ShaderGpuProgramType.ConsoleHS:
                    case ShaderGpuProgramType.ConsoleDS:
                    case ShaderGpuProgramType.ConsoleGS:
                        sb.Append($"//hash: {ComputeHash64(m_ProgramCode):x8}\n");
                        sb.Append(Encoding.UTF8.GetString(m_ProgramCode));
                        break;
                    default:
                        sb.Append($"//hash: {ComputeHash64(m_ProgramCode):x8}\n");
                        sb.Append($"//shader disassembly not supported on {m_ProgramType}");
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
        public ulong ComputeHash64(Span<byte> data)
        {
            ulong hval = 0;
            foreach (var b in data)
            {
                hval *= 0x100000001B3;
                hval ^= b;
            }
            return hval;
        }
    }

    /// <summary>
    /// The parameters of a sub program: its constant buffers with the parameters in them, and what is bound to its
    /// registers (constant buffers, textures, buffers, UAVs, inline samplers). They are written before the code in
    /// the style of Unity's compiled-shader listing, so a register the decompiled code reads can be named: with
    /// <c>BindCB "$Globals" 0</c> and <c>Matrix 1248 [unity_MatrixVP]</c>, <c>cb0[78]</c> to <c>cb0[81]</c> are
    /// unity_MatrixVP (offsets are in bytes, a register is 16).
    /// </summary>
    /// <remarks>
    /// Read from a blob entry, the layout is: a group count; per group a name, its size in bytes, the parameters
    /// (name, then type, rows, columns, is-matrix, array size and offset) and, from 2017.3, the structs (name,
    /// offset, array size, size, then their members like parameters, with offsets inside the struct). The first group
    /// holds the parameters outside any constant buffer (GL uniforms); every later one is a constant buffer. Then the
    /// other bindings: name, kind, index and an extra value (the sampler of a texture, the original index of a UAV,
    /// the state of an inline sampler), plus, from 2017.3, one more value for a texture (its dimension and
    /// multisampling). This is what AssetRipper's ShaderSubProgram.ReadParameters reads.
    /// </remarks>
    public class ShaderSubProgramParameters
    {
        /// <summary>A number, vector or matrix. <see cref="Columns"/> is 0 when the source does not say (serialized matrices).</summary>
        public class Numeric
        {
            public string Name;
            public int Type; // Unity's ShaderParamType: 0 float, 1 int, 2 bool, 3 half, 4 short, 5 uint
            public int Index;
            public int Rows;
            public int Columns;
            public bool IsMatrix;
            public int ArraySize;
        }

        public class Struct
        {
            public string Name;
            public int Index;
            public int ArraySize;
            public int Size;
            public List<Numeric> Members = new List<Numeric>();
        }

        public class ConstantBuffer
        {
            public string Name;
            public int Size;
            public List<Numeric> Parameters = new List<Numeric>();
            public List<Struct> Structs = new List<Struct>();
        }

        /// <summary>A name bound to a register. <see cref="Extra"/> is a texture's sampler (-1: none) or a UAV's original index.</summary>
        public class Binding
        {
            public string Name;
            public int Index;
            public int Extra;
            public TextureDimension Dimension;
            public bool MultiSampled;
        }

        public class Sampler
        {
            public string Name;
            public int BindPoint;
            public uint State;
        }

        public List<Numeric> Parameters = new List<Numeric>();
        public List<Struct> Structs = new List<Struct>();
        public List<ConstantBuffer> ConstantBuffers = new List<ConstantBuffer>();
        public List<Binding> ConstantBufferBindings = new List<Binding>();
        public List<Binding> Textures = new List<Binding>();
        public List<Binding> Buffers = new List<Binding>();
        public List<Binding> UAVs = new List<Binding>();
        public List<Sampler> Samplers = new List<Sampler>();

        //201708220 - Unity 2017.3: structs, and the texture's second value
        //201802150 - Unity 2018.2: that value holds the dimension, the first one the sampler
        private const int StructsVersion = 201708220;
        private const int NewTextureVersion = 201802150;

        /// <summary>Reads the parameters at the reader's position. <paramref name="programVersion"/> is the version number of the blob entry.</summary>
        public static ShaderSubProgramParameters Read(EndianBinaryReader reader, int programVersion)
        {
            var result = new ShaderSubProgramParameters();
            var groupCount = ReadCount(reader, 12, "constant buffer");
            for (var i = 0; i < groupCount; i++)
            {
                var name = ReadString(reader);
                var size = reader.ReadInt32();
                var parameters = new List<Numeric>();
                var paramCount = ReadCount(reader, 28, "parameter");
                for (var j = 0; j < paramCount; j++)
                {
                    parameters.Add(ReadNumeric(reader));
                }
                var structs = new List<Struct>();
                if (programVersion >= StructsVersion)
                {
                    var structCount = ReadCount(reader, 20, "struct");
                    for (var j = 0; j < structCount; j++)
                    {
                        var item = new Struct { Name = ReadString(reader), Index = reader.ReadInt32(), ArraySize = reader.ReadInt32(), Size = reader.ReadInt32() };
                        var memberCount = ReadCount(reader, 28, "struct member");
                        for (var k = 0; k < memberCount; k++)
                        {
                            item.Members.Add(ReadNumeric(reader));
                        }
                        structs.Add(item);
                    }
                }
                if (i == 0)
                {
                    result.Parameters.AddRange(parameters);
                    result.Structs.AddRange(structs);
                }
                else
                {
                    result.ConstantBuffers.Add(new ConstantBuffer { Name = name, Size = size, Parameters = parameters, Structs = structs });
                }
            }

            var bindingCount = ReadCount(reader, 16, "binding");
            for (var i = 0; i < bindingCount; i++)
            {
                var name = ReadString(reader);
                var type = reader.ReadInt32();
                var index = reader.ReadInt32();
                var extra = reader.ReadInt32();
                switch (type)
                {
                    case 0:
                        var texture = new Binding { Name = name, Index = index };
                        if (programVersion >= NewTextureVersion)
                        {
                            var value = reader.ReadUInt32();
                            texture.MultiSampled = (value & 1) != 0;
                            texture.Dimension = (TextureDimension)(value >> 1);
                            texture.Extra = extra;
                        }
                        else
                        {
                            if (programVersion >= StructsVersion)
                            {
                                texture.MultiSampled = reader.ReadUInt32() == 1;
                            }
                            texture.Dimension = (TextureDimension)(sbyte)(extra & 0xff);
                            texture.Extra = extra >> 8 == 0xffffff ? -1 : extra >> 8;
                        }
                        result.Textures.Add(texture);
                        break;
                    case 1:
                        result.ConstantBufferBindings.Add(new Binding { Name = name, Index = index });
                        break;
                    case 2:
                        result.Buffers.Add(new Binding { Name = name, Index = index });
                        break;
                    case 3:
                        result.UAVs.Add(new Binding { Name = name, Index = index, Extra = extra });
                        break;
                    case 4:
                        result.Samplers.Add(new Sampler { Name = name, BindPoint = index, State = (uint)extra });
                        break;
                    default:
                        throw new InvalidDataException($"binding \"{name}\" has an unknown kind {type}");
                }
            }
            return result;
        }

        private static Numeric ReadNumeric(EndianBinaryReader reader)
        {
            return new Numeric
            {
                Name = ReadString(reader),
                Type = reader.ReadInt32(),
                Rows = reader.ReadInt32(),
                Columns = reader.ReadInt32(),
                IsMatrix = reader.ReadInt32() > 0,
                ArraySize = reader.ReadInt32(),
                Index = reader.ReadInt32(),
            };
        }

        // A count that cannot fit in the rest of the entry (each item takes at least minSize bytes) means the entry
        // is not laid out as expected: stop there instead of reading on.
        private static int ReadCount(EndianBinaryReader reader, int minSize, string what)
        {
            var count = reader.ReadInt32();
            if (count < 0 || count > reader.Remaining / minSize)
            {
                throw new InvalidDataException($"{what} count {count} does not fit the {reader.Remaining} bytes left");
            }
            return count;
        }

        private static string ReadString(EndianBinaryReader reader)
        {
            var length = reader.ReadInt32();
            if (length < 0 || length > reader.Remaining)
            {
                throw new InvalidDataException($"string length {length} does not fit the {reader.Remaining} bytes left");
            }
            var value = Encoding.UTF8.GetString(reader.ReadBytes(length));
            reader.AlignStream();
            return value;
        }

        /// <summary>The serialized form (m_CommonParameters, m_Parameters), whose names are indices into the pass's name table.</summary>
        public static ShaderSubProgramParameters FromSerialized(SerializedProgramParameters parameters, IReadOnlyDictionary<int, string> names)
        {
            string Name(int index) => names != null && names.TryGetValue(index, out var name) ? name : $"#{index}";
            Numeric Vector(VectorParameter x) => new Numeric { Name = Name(x.m_NameIndex), Type = x.m_Type, Index = x.m_Index, Rows = 1, Columns = x.m_Dim, ArraySize = x.m_ArraySize };
            Numeric Matrix(MatrixParameter x) => new Numeric { Name = Name(x.m_NameIndex), Type = x.m_Type, Index = x.m_Index, Rows = x.m_RowCount, IsMatrix = true, ArraySize = x.m_ArraySize };
            List<Numeric> Numerics(List<VectorParameter> vectors, List<MatrixParameter> matrices) =>
                (vectors ?? new List<VectorParameter>()).Select(Vector).Concat((matrices ?? new List<MatrixParameter>()).Select(Matrix)).ToList();
            Struct ToStruct(StructParameter x) => new Struct { Name = Name(x.m_NameIndex), Index = x.m_Index, ArraySize = x.m_ArraySize, Size = x.m_StructSize, Members = Numerics(x.m_VectorParams, x.m_MatrixParams) };

            var result = new ShaderSubProgramParameters();
            result.Parameters.AddRange(Numerics(parameters.m_VectorParams, parameters.m_MatrixParams));
            foreach (var cb in parameters.m_ConstantBuffers ?? new List<AssetStudio.ConstantBuffer>())
            {
                result.ConstantBuffers.Add(new ConstantBuffer
                {
                    Name = Name(cb.m_NameIndex),
                    Size = cb.m_Size,
                    Parameters = Numerics(cb.m_VectorParams, cb.m_MatrixParams),
                    Structs = (cb.m_StructParams ?? new List<StructParameter>()).Select(ToStruct).ToList(),
                });
            }
            result.ConstantBufferBindings.AddRange((parameters.m_ConstantBufferBindings ?? new List<BufferBinding>()).Select(x => new Binding { Name = Name(x.m_NameIndex), Index = x.m_Index }));
            result.Textures.AddRange((parameters.m_TextureParams ?? new List<TextureParameter>()).Select(x => new Binding { Name = Name(x.m_NameIndex), Index = x.m_Index, Extra = x.m_SamplerIndex, Dimension = (TextureDimension)x.m_Dim, MultiSampled = x.m_MultiSampled }));
            result.Buffers.AddRange((parameters.m_BufferParams ?? new List<BufferBinding>()).Select(x => new Binding { Name = Name(x.m_NameIndex), Index = x.m_Index }));
            result.UAVs.AddRange((parameters.m_UAVParams ?? new List<UAVParameter>()).Select(x => new Binding { Name = Name(x.m_NameIndex), Index = x.m_Index, Extra = x.m_OriginalIndex }));
            result.Samplers.AddRange((parameters.m_Samplers ?? new List<SamplerParameter>()).Select(x => new Sampler { Name = string.Empty, BindPoint = x.bindPoint, State = x.sampler }));
            return result;
        }

        /// <summary>
        /// A program's own parameters with its SerializedProgram's common ones. On the 28,966 player programs of a
        /// Unity 6000.0.58f2 build, the two never name the same parameter: a constant buffer in both lists its shared
        /// parameters in the common ones and the variant's own in the entry, at the size of the larger of the two (the
        /// entry's is the larger in 176 programs, which the code needs). Each binding is in one of them. A name both
        /// give is written once, as <paramref name="own"/> gives it.
        /// </summary>
        public static ShaderSubProgramParameters Merge(ShaderSubProgramParameters own, ShaderSubProgramParameters common)
        {
            if (own == null || common == null)
            {
                return own ?? common;
            }
            var result = new ShaderSubProgramParameters();
            result.Parameters.AddRange(Union(own.Parameters, common.Parameters, x => x.Name));
            result.Structs.AddRange(Union(own.Structs, common.Structs, x => x.Name));
            foreach (var cb in own.ConstantBuffers)
            {
                var shared = common.ConstantBuffers.FirstOrDefault(x => x.Name == cb.Name);
                result.ConstantBuffers.Add(shared == null ? cb : new ConstantBuffer
                {
                    Name = cb.Name,
                    Size = Math.Max(cb.Size, shared.Size),
                    Parameters = Union(cb.Parameters, shared.Parameters, x => x.Name),
                    Structs = Union(cb.Structs, shared.Structs, x => x.Name),
                });
            }
            result.ConstantBuffers.AddRange(common.ConstantBuffers.Where(x => own.ConstantBuffers.All(y => y.Name != x.Name)));
            result.ConstantBufferBindings.AddRange(Union(own.ConstantBufferBindings, common.ConstantBufferBindings, x => x.Name));
            result.Textures.AddRange(Union(own.Textures, common.Textures, x => x.Name));
            result.Buffers.AddRange(Union(own.Buffers, common.Buffers, x => x.Name));
            result.UAVs.AddRange(Union(own.UAVs, common.UAVs, x => x.Name));
            result.Samplers.AddRange(Union(own.Samplers, common.Samplers, x => x.BindPoint));
            return result;
        }

        private static List<T> Union<T, TKey>(List<T> own, List<T> common, Func<T, TKey> key)
        {
            var keys = new HashSet<TKey>(own.Select(key));
            return own.Concat(common.Where(x => !keys.Contains(key(x)))).ToList();
        }

        /// <summary>
        /// The lines Unity's compiled-shader listing wrote before a program's code:
        /// <code>
        /// ConstBuffer "$Globals" 144
        /// Vector 96 [_Color]
        /// Matrix 0 [unity_ObjectToWorld]
        /// BindCB "$Globals" 0
        /// SetTexture 0 [_MainTex] 2D 0
        /// </code>
        /// A constant buffer lists its parameters by offset; the buffers come in the order of their registers. Empty
        /// when there are no parameters.
        /// </summary>
        public string Export()
        {
            var sb = new StringBuilder();
            AppendMembers(sb, Parameters, Structs);
            var slots = new Dictionary<string, int>();
            foreach (var binding in ConstantBufferBindings)
            {
                slots.TryAdd(binding.Name, binding.Index);
            }
            foreach (var cb in ConstantBuffers.OrderBy(x => slots.TryGetValue(x.Name, out var slot) ? slot : int.MaxValue))
            {
                sb.Append($"ConstBuffer \"{cb.Name}\" {cb.Size}\n");
                AppendMembers(sb, cb.Parameters, cb.Structs);
            }
            foreach (var binding in ConstantBufferBindings.OrderBy(x => x.Index))
            {
                sb.Append($"BindCB \"{binding.Name}\" {binding.Index}\n");
            }
            foreach (var buffer in Buffers.OrderBy(x => x.Index))
            {
                sb.Append($"SetBuffer {buffer.Index} [{buffer.Name}]\n");
            }
            foreach (var uav in UAVs.OrderBy(x => x.Index))
            {
                sb.Append($"SetUAV {uav.Index} [{uav.Name}] {uav.Extra}\n");
            }
            foreach (var texture in Textures.OrderBy(x => x.Index))
            {
                var dimension = ShaderConverter.GetTextureDimensionString(texture.Dimension) ?? ((int)texture.Dimension).ToString(CultureInfo.InvariantCulture);
                sb.Append($"SetTexture {texture.Index} [{texture.Name}] {dimension}{(texture.MultiSampled ? "MS" : "")} {texture.Extra}\n");
            }
            foreach (var sampler in Samplers.OrderBy(x => x.BindPoint))
            {
                sb.Append($"InlineSampler {sampler.BindPoint} {sampler.State}");
                sb.Append(string.IsNullOrEmpty(sampler.Name) ? "\n" : $" [{sampler.Name}]\n");
            }
            return sb.ToString();
        }

        private static void AppendMembers(StringBuilder sb, List<Numeric> parameters, List<Struct> structs)
        {
            // Parameters and structs together, by offset; a struct's members follow it, indented, with offsets
            // inside one element of the struct.
            var members = parameters.Select(x => (x.Index, (object)x)).Concat(structs.Select(x => (x.Index, (object)x))).OrderBy(x => x.Index);
            foreach (var (_, member) in members)
            {
                if (member is Numeric numeric)
                {
                    sb.Append(Line(numeric)).Append('\n');
                    continue;
                }
                var item = (Struct)member;
                sb.Append($"Struct {item.Index} [{item.Name}] {item.Size}{ArraySuffix(item.ArraySize)}\n");
                foreach (var memberOfStruct in item.Members.OrderBy(x => x.Index))
                {
                    sb.Append(' ').Append(Line(memberOfStruct)).Append('\n');
                }
            }
        }

        /// <summary>
        /// <c>Float 112 [_Cutoff]</c>, <c>Vector 64 [_WorldSpaceCameraPos] 3</c>, <c>Matrix 0 [unity_ObjectToWorld]</c>:
        /// the component count follows a vector of 2 or 3, the rows (x columns) a matrix that is not 4x4, and the
        /// element count an array (<c>Matrix 0 [_MainLightWorldToShadow] [5]</c>). A type other than float names the
        /// line (<c>Int 48 [_Mode]</c>, <c>IntVector</c>, <c>HalfMatrix</c>).
        /// </summary>
        private static string Line(Numeric x)
        {
            var type = x.Type switch
            {
                0 => "",
                1 => "Int",
                2 => "Bool",
                3 => "Half",
                4 => "Short",
                5 => "UInt",
                _ => $"Type{x.Type}",
            };
            string keyword;
            var shape = "";
            if (x.IsMatrix)
            {
                keyword = type + "Matrix";
                if (x.Rows != 4 || (x.Columns != 4 && x.Columns != 0))
                {
                    shape = x.Columns == 0 ? $" {x.Rows}" : $" {x.Rows}x{x.Columns}";
                }
            }
            else if (x.Columns == 1)
            {
                keyword = type == "" ? "Float" : type;
            }
            else
            {
                keyword = type + "Vector";
                if (x.Columns != 4)
                {
                    shape = $" {x.Columns}";
                }
            }
            return $"{keyword} {x.Index} [{x.Name}]{shape}{ArraySuffix(x.ArraySize)}";
        }

        private static string ArraySuffix(int arraySize) => arraySize > 0 ? $" [{arraySize}]" : "";
    }

    /// <summary>
    /// The DXBC container a DX10/DX11 program's bytecode comes in, found in the program's code and checked before
    /// any native call reads it. The native decompiler and the disassembler follow the container's size and chunk
    /// offsets without checking them, so a container that is cut short or misread can crash the whole process
    /// (an access violation, which .NET cannot catch).
    /// </summary>
    /// <remarks>
    /// The layout: "DXBC", a 16-byte checksum, a version, the total size and the chunk count (32 bytes), then one
    /// offset per chunk from the container's start; each chunk is a fourcc, its size and its data.
    /// </remarks>
    public static class DxbcContainer
    {
        public const int HeaderSize = 32;

        private static ReadOnlySpan<byte> Magic => "DXBC"u8;

        /// <summary>
        /// Finds the container in a program's <paramref name="code"/> and checks it. It is looked for at
        /// <paramref name="start"/>, where it begins after the header Unity writes before it, and, when the magic
        /// is not there (a header of a length this reader does not know), at the first "DXBC" in the code.
        /// </summary>
        /// <returns>
        /// Null when a well-formed container was found: it starts at <paramref name="offset"/> and is
        /// <paramref name="length"/> bytes long, as its size field says. Otherwise why it cannot be decoded.
        /// </returns>
        public static string Find(ReadOnlySpan<byte> code, int start, out int offset, out int length)
        {
            length = 0;
            offset = start >= 0 && start <= code.Length && code.Slice(start).StartsWith(Magic) ? start : code.IndexOf(Magic);
            if (offset < 0)
            {
                return $"no DXBC container in the {code.Length} bytes of code";
            }
            return Check(code.Slice(offset), out length);
        }

        /// <summary>
        /// Checks the container at the start of <paramref name="data"/>: the magic, a size that is within the bytes
        /// there are, a chunk table that fits in the container, every chunk (its header and its data) inside the
        /// container, and a chunk of shader code (SHDR or SHEX).
        /// </summary>
        /// <returns>Null when it is well formed, with its size in <paramref name="length"/>; otherwise why not.</returns>
        public static string Check(ReadOnlySpan<byte> data, out int length)
        {
            length = 0;
            if (data.Length < HeaderSize)
            {
                return $"the container header is cut short ({data.Length} of {HeaderSize} bytes)";
            }
            if (!data.StartsWith(Magic))
            {
                return "no DXBC magic";
            }
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(24));
            if (size < HeaderSize || size > data.Length)
            {
                return $"the container's size {size} does not fit the {data.Length} bytes there are";
            }
            var count = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(28));
            if (count > (size - HeaderSize) / 4)
            {
                return $"{count} chunk offsets do not fit in the {size}-byte container";
            }
            var hasCode = false;
            for (var i = 0; i < (int)count; i++)
            {
                var chunk = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(HeaderSize + 4 * i));
                if (chunk > size - 8)
                {
                    return $"chunk {i} at {chunk} is outside the {size}-byte container";
                }
                var fourCC = Encoding.ASCII.GetString(data.Slice((int)chunk, 4));
                var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice((int)chunk + 4));
                if (chunkSize > size - 8 - chunk)
                {
                    return $"chunk {i} ({fourCC}, {chunkSize} bytes at {chunk}) runs past the end of the {size}-byte container";
                }
                hasCode |= fourCC == "SHDR" || fourCC == "SHEX";
            }
            if (!hasCode)
            {
                return "the container has no shader code (no SHDR or SHEX chunk)";
            }
            length = (int)size;
            return null;
        }

        /// <summary>D3DDisassemble on a container that <see cref="Find"/> has checked.</summary>
        /// <remarks>
        /// Compiler.Disassemble takes the address of the bytes. The call this replaces passed
        /// <c>span.GetPinnableReference()</c>: that is a <c>ref byte</c>, and C# converts the byte's value to the
        /// IntPtr parameter, so the disassembler was handed address 0x00-0xFF: 0x44 ('D') for every DX11 container,
        /// which crashed the process, and null for most DX9 programs, which it refused.
        /// </remarks>
        public static unsafe string Disassemble(byte[] container)
        {
            fixed (byte* bytes = container)
            {
                using var blob = Compiler.Disassemble((IntPtr)bytes, container.Length, DisasmFlags.None, "");
                return blob.AsString();
            }
        }
    }

    public static class HLSLDecompiler
    {
        private const string DLL_NAME = "HLSLDecompiler";
        static HLSLDecompiler()
        {
            DllLoader.PreloadDll(DLL_NAME);
        }
        public static void DecompileShader(byte[] shaderByteCode, int shaderByteCodeSize, out string hlslText)
        {
            var code = Decompile(shaderByteCode, shaderByteCodeSize, out var shaderText, out var shaderTextSize);
            if (code != 0)
            {
                throw new Exception($"Unable to decompile shader, Error code: {code}");
            }

            hlslText = Marshal.PtrToStringAnsi(shaderText, shaderTextSize);
            Marshal.FreeHGlobal(shaderText);
        }

        #region importfunctions

        [DllImport(DLL_NAME, CallingConvention = CallingConvention.Cdecl)]
        private static extern int Decompile(byte[] shaderByteCode, int shaderByteCodeSize, out IntPtr shaderText, out int shaderTextSize);

        #endregion
    }
}
