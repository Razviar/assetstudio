using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // Class layouts that changed in Unity 6000.2 to 7000, each read at the version before the change and after it.
    // The bytes follow Unity's type trees (UnityPy's TPK database, up to 6000.7.0a3); 7000's discrete curves follow
    // AssetStudioMod. Each object is read to its last byte: a field read where there is none, or missed, fails that.
    public class NewerClassLayoutTests
    {
        private static ObjectReader Reader(string version, UnityBytes bytes, ClassIDType type = ClassIDType.TextAsset) =>
            SerializedFileBytes.ReaderFor(version, bytes.ToArray(), type);

        private static void AssertAtEnd(ObjectReader reader) => Assert.Equal(reader.byteStart + reader.byteSize, reader.Position);

        private static bool AtLeast(string version, int major, int minor)
        {
            var parts = version.Split('.');
            var v0 = int.Parse(parts[0]);
            var v1 = int.Parse(parts[1]);
            return v0 > major || (v0 == major && v1 >= minor);
        }

        // --- Sprite: 6000.5 drops m_IsPolygon (6000.5.0a3) and adds blend shapes to the render data (6000.5.0a7)

        // One secondary texture (texture PPtr 9, the name as an aligned string), or none
        private static UnityBytes SecondaryTextures(UnityBytes b, string name) =>
            name == null ? b.I32(0) : b.I32(1).PPtr(9).Str(name);

        private static UnityBytes SpriteBytes(bool isPolygon, bool blendShapes, string secondaryTexture = null)
        {
            var b = new UnityBytes().Str("sprite")
                .F32s(1, 2, 30, 40)            // m_Rect
                .F32s(0, 0)                    // m_Offset
                .F32s(1, 1, 1, 1)              // m_Border
                .F32(100)                      // m_PixelsToUnits
                .F32s(0.5f, 0.25f)             // m_Pivot
                .U32(1);                       // m_Extrude
            if (isPolygon)
            {
                b.Bool(true).Align();
            }
            b.Zeros(16).I64(7)                 // m_RenderDataKey
                .I32(0)                        // m_AtlasTags
                .PPtr()                        // m_SpriteAtlas
                .PPtr().PPtr()                 // m_RD: texture, alphaTexture
                .Do(x => SecondaryTextures(x, secondaryTexture))
                .I32(0)                        // m_SubMeshes
                .I32(0).Align()                // m_IndexBuffer
                .EmptyVertexData()
                .I32(0);                       // m_Bindpose
            if (blendShapes)
            {
                b.I32(1).F32s(0, 0, 0, 0, 0, 0, 0, 0, 0).U32(7) // one vertex, index 7
                    .I32(0).I32(0).I32(0);     // shapes, channels, full weights
            }
            return b.F32s(0, 0, 30, 40)        // textureRect
                .F32s(0, 0)                    // textureRectOffset
                .F32s(0, 0)                    // atlasRectOffset
                .U32(0)                        // settingsRaw
                .F32s(1, 1, 0, 0)              // uvTransform
                .F32(0.5f)                     // downscaleMultiplier
                .I32(1).I32(2).F32s(1, 2, 3, 4); // m_PhysicsShape: one outline of two points
        }

        [Theory]
        [InlineData("2022.3.62f1")]
        [InlineData("6000.4.0f1")]
        [InlineData("6000.5.0f1")]
        [InlineData("6000.7.0b2")]
        public void Sprite(string version)
        {
            var newer = AtLeast(version, 6000, 5);
            var reader = Reader(version, SpriteBytes(isPolygon: !newer, blendShapes: newer), ClassIDType.Sprite);

            var sprite = new Sprite(reader);

            Assert.Equal("sprite", sprite.m_Name);
            Assert.Equal(!newer, sprite.m_IsPolygon);
            Assert.Equal(newer ? 7u : (uint?)null, sprite.m_RD.m_BlendShapes?.vertices.Single().index);
            Assert.Equal(0.5f, sprite.m_RD.downscaleMultiplier);
            Assert.Equal(2, sprite.m_PhysicsShape.Single().Length);
            AssertAtEnd(reader);
        }

        // A secondary texture's name is an aligned string (AssetStudioMod 75ebe67), not a null-terminated one
        [Theory]
        [InlineData("2022.3.62f1", "_NormalMap")]
        [InlineData("6000.5.0f1", "_NormalMap")]
        [InlineData("6000.5.0f1", "_MaskTex")]
        public void Sprite_SecondaryTextureName(string version, string name)
        {
            var newer = AtLeast(version, 6000, 5);
            var reader = Reader(version, SpriteBytes(isPolygon: !newer, blendShapes: newer, secondaryTexture: name), ClassIDType.Sprite);

            var sprite = new Sprite(reader);

            var secondary = Assert.Single(sprite.m_RD.secondaryTextures);
            Assert.Equal(name, secondary.name);
            Assert.Equal(9, secondary.texture.m_PathID);
            Assert.Equal(0.5f, sprite.m_RD.downscaleMultiplier);
            AssertAtEnd(reader);
        }

        // --- SpriteAtlas: 6000.5 adds m_Guid (6000.5.0a4); 6000.6 drops the packed sprite lists and keeps each
        // sprite's instance data in its render data (6000.6.0a3)

        private static UnityBytes SpriteAtlasBytes(bool packedSprites, bool instanceData, bool guid, string secondaryTexture = null)
        {
            var b = new UnityBytes().Str("atlas");
            if (packedSprites)
            {
                b.I32(1).PPtr(5)               // m_PackedSprites
                    .I32(1).Str("sprite");     // m_PackedSpriteNamesToIndex
            }
            b.I32(1).Zeros(16).I64(7)          // m_RenderDataMap: one entry
                .PPtr().PPtr()                 // texture, alphaTexture
                .F32s(0, 0, 64, 64)            // textureRect
                .F32s(0, 0).F32s(0, 0)         // textureRectOffset, atlasRectOffset
                .F32s(1, 1, 0, 0)              // uvTransform
                .F32(0.25f)                    // downscaleMultiplier
                .U32(0)                        // settingsRaw
                .Do(x => SecondaryTextures(x, secondaryTexture)).Align();
            if (instanceData)
            {
                b.Str("instance")
                    .F32s(0, 0, 16, 16)        // rect
                    .F32s(0, 0, 0, 0)          // border
                    .F32s(0.5f, 0.5f)          // pivot
                    .F32(100)                  // pixelsToUnits
                    .I32(0)                    // m_IndexFormat
                    .I32(0)                    // m_SubMeshes
                    .I32(0).Align()            // m_IndexBuffer
                    .EmptyVertexData()
                    .I32(0)                    // m_Bindpose
                    .I32(0).I32(0).I32(0).I32(0) // m_BlendShapes
                    .I32(1).Str("bone").Str("guid").F32s(1, 2, 3).F32s(0, 0, 0, 1).F32(2).I32(-1).U32(0xFF00FF00) // spriteBones
                    .I32(0);                   // physicsShape
            }
            b.Str("tag").Bool(true).Align();   // m_Tag, m_IsVariant
            if (guid)
            {
                b.Raw(AtlasGuid.ToByteArray());
            }
            return b;
        }

        private static readonly Guid AtlasGuid = new Guid("0f1e2d3c-4b5a-6978-8796-a5b4c3d2e1f0");

        [Theory]
        [InlineData("6000.4.0f1")]
        [InlineData("6000.5.0f1")]
        [InlineData("6000.6.0f1")]
        [InlineData("6000.7.0b2")]
        public void SpriteAtlas(string version)
        {
            var guid = AtLeast(version, 6000, 5);
            var instances = AtLeast(version, 6000, 6);
            var reader = Reader(version, SpriteAtlasBytes(packedSprites: !instances, instanceData: instances, guid: guid), ClassIDType.SpriteAtlas);

            var atlas = new SpriteAtlas(reader);

            Assert.Equal("atlas", atlas.m_Name);
            Assert.Equal(instances ? 0 : 1, atlas.m_PackedSprites.Count);
            var data = Assert.Single(atlas.m_RenderDataMap).Value;
            Assert.Equal(0.25f, data.downscaleMultiplier);
            Assert.Equal(instances ? "instance" : null, data.spriteInstanceData?.spriteName);
            Assert.Equal(instances ? 0xFF00FF00u : (uint?)null, data.spriteInstanceData?.spriteBones.Single().color);
            Assert.True(atlas.m_IsVariant);
            Assert.Equal(guid ? AtlasGuid : Guid.Empty, atlas.m_Guid);
            AssertAtEnd(reader);
        }

        [Theory]
        [InlineData("6000.4.0f1")]
        [InlineData("6000.6.0f1")]
        public void SpriteAtlas_SecondaryTextureName(string version)
        {
            var guid = AtLeast(version, 6000, 5);
            var instances = AtLeast(version, 6000, 6);
            var reader = Reader(version, SpriteAtlasBytes(!instances, instances, guid, secondaryTexture: "_NormalMap"), ClassIDType.SpriteAtlas);

            var atlas = new SpriteAtlas(reader);

            var data = Assert.Single(atlas.m_RenderDataMap).Value;
            var secondary = Assert.Single(data.secondaryTextures);
            Assert.Equal("_NormalMap", secondary.name);
            Assert.Equal(9, secondary.texture.m_PathID);
            Assert.Equal(instances ? "instance" : null, data.spriteInstanceData?.spriteName);
            Assert.Equal(guid ? AtlasGuid : Guid.Empty, atlas.m_Guid);
            AssertAtEnd(reader);
        }

        // --- AnimatorController: 6000.2 adds entity IDs to the default values, 4 bytes each and 8 from 6000.5
        // (6000.5.0b1); 6000.4 adds m_EvaluateTransitionsOnStart to the controller and to each state machine

        private static UnityBytes ValueArrayBytes(UnityBytes b, string version)
        {
            b.I32(0).I32(0).I32(0)             // positions, quaternions, scales
                .I32(1).F32(1.5f)              // floats
                .I32(1).I32(9)                 // ints
                .I32(1).Bool(true).Align();    // bools
            if (AtLeast(version, 6000, 2))
            {
                b.I32(2);
                if (AtLeast(version, 6000, 5))
                {
                    b.U64(5).U64(0x1_0000_0006);
                }
                else
                {
                    b.U32(5).U32(6);
                }
            }
            return b;
        }

        [Theory]
        [InlineData("6000.1.0f1", null)]
        [InlineData("6000.2.0f1", new ulong[] { 5, 6 })]
        [InlineData("6000.4.0f1", new ulong[] { 5, 6 })]
        [InlineData("6000.5.0f1", new ulong[] { 5, 0x1_0000_0006 })]
        public void ValueArray_EntityIds(string version, ulong[] expected)
        {
            var reader = Reader(version, ValueArrayBytes(new UnityBytes(), version));

            var values = new ValueArray(reader);

            Assert.Equal(new[] { 9 }, values.m_IntValues);
            Assert.Equal(expected, values.m_EntityIdValues);
            AssertAtEnd(reader);
        }

        private static UnityBytes StateMachineBytes(UnityBytes b, string version)
        {
            b.I32(0).I32(0).I32(0)             // states, any state transitions, selectors
                .U32(3).U32(1);                // m_DefaultState, m_MotionSetCount
            if (AtLeast(version, 6000, 4))
            {
                b.Bool(true).Align();
            }
            return b;
        }

        [Theory]
        [InlineData("6000.3.0f1")]
        [InlineData("6000.4.0f1")]
        public void StateMachineConstant_EvaluateTransitionsOnStart(string version)
        {
            var reader = Reader(version, StateMachineBytes(new UnityBytes(), version));

            var stateMachine = new StateMachineConstant(reader);

            Assert.Equal(3u, stateMachine.m_DefaultState);
            Assert.Equal(AtLeast(version, 6000, 4), stateMachine.m_EvaluateTransitionsOnStart);
            AssertAtEnd(reader);
        }

        [Theory]
        [InlineData("6000.0.58f2")]
        [InlineData("6000.3.0f1")]
        [InlineData("6000.4.0f1")]
        [InlineData("6000.5.0f1")]
        public void AnimatorController(string version)
        {
            var b = new UnityBytes().Str("controller");
            if (AtLeast(version, 6000, 4))
            {
                b.Bool(true).Align();
            }
            b.U32(0)                           // m_ControllerSize
                .I32(0)                        // layers
                .I32(1).Do(x => StateMachineBytes(x, version))
                .I32(0)                        // m_Values
                .Do(x => ValueArrayBytes(x, version))
                .I32(1).U32(0xABCD).Str("Root/Hips") // m_TOS
                .I32(1).PPtr(9);               // m_AnimationClips
            var reader = Reader(version, b, ClassIDType.AnimatorController);

            var controller = new AnimatorController(reader);

            Assert.Equal("Root/Hips", controller.m_TOS[0xABCD]);
            Assert.Equal(9, controller.m_AnimationClips.Single().m_PathID);
            AssertAtEnd(reader);
        }

        // --- AnimationClip: the streamed clip's curve count is two 16-bit counts from 2022.3.19 and 2023.2.8;
        // bindings gain isSerializeReferenceCurve (2022.2) and metaData (6000.5.0a7); 7000 adds discrete curves

        [Theory]
        [InlineData("2022.3.18f1", false)]
        [InlineData("2022.3.19f1", true)]
        [InlineData("2023.1.20f1", false)]
        [InlineData("2023.2.7f1", false)]
        [InlineData("2023.2.8f1", true)]
        [InlineData("6000.0.58f2", true)]
        [InlineData("7000.0.0a1", true)]
        public void StreamedClip_CurveCounts(string version, bool split)
        {
            var b = new UnityBytes().I32(1).U32(0xDEADBEEF);
            if (split)
            {
                b.U16(5).U16(2);
            }
            else
            {
                b.U32(0x0002_0005);
            }
            var reader = Reader(version, b);

            var clip = new StreamedClip(reader);

            Assert.Equal(split ? 5u : 0x0002_0005u, clip.curveCount);
            Assert.Equal(split ? 2u : 0u, clip.discreteCurveCount);
            AssertAtEnd(reader);
        }

        private static UnityBytes BindingBytes(UnityBytes b, string version)
        {
            b.U32(1).U32(2).PPtr()             // path, attribute, script
                .I32((int)ClassIDType.Transform)
                .U8(0).U8(0).U8(1);            // customType, isPPtrCurve, isIntCurve
            if (!AtLeast(version, 2022, 2))
            {
                return b.U8(0xCC);             // padding, not a field: junk to catch a read of it
            }
            b.U8(1);                           // isSerializeReferenceCurve
            if (AtLeast(version, 6000, 5))
            {
                b.U16(0x1234).Align();         // metaData
            }
            return b;
        }

        [Theory]
        [InlineData("2022.1.24f1")]
        [InlineData("2022.2.0f1")]
        [InlineData("6000.4.0f1")]
        [InlineData("6000.5.0f1")]
        public void GenericBinding(string version)
        {
            var reader = Reader(version, BindingBytes(new UnityBytes(), version).U32(0x5E5E5E5E));

            var binding = new GenericBinding(reader);

            Assert.Equal(ClassIDType.Transform, binding.typeID);
            Assert.Equal(1, binding.isIntCurve);
            Assert.Equal(AtLeast(version, 2022, 2) ? 1 : 0, binding.isSerializeReferenceCurve);
            Assert.Equal(AtLeast(version, 6000, 5) ? 0x1234 : 0, binding.metaData);
            Assert.Equal(0x5E5E5E5Eu, reader.ReadUInt32());
        }

        private static UnityBytes XForm(UnityBytes b) => b.F32s(0, 0, 0, 0, 0, 0, 1, 1, 1, 1);

        private static UnityBytes HandPose(UnityBytes b) => XForm(b).I32(0).F32s(0, 0, 0, 0);

        [Theory]
        [InlineData("6000.4.0f1")]
        [InlineData("6000.5.0f1")]
        [InlineData("7000.0.0a1")]
        public void AnimationClip(string version)
        {
            var discrete = version.StartsWith("7000");
            var b = new UnityBytes().Str("clip")
                .Bool(false).Bool(false).Bool(false).Align() // m_Legacy, m_Compressed, m_UseHighQualityCurve
                .I32(0).I32(0).I32(0).I32(0).I32(0).I32(0).I32(0); // rotation, compressed rotation, euler, position, scale, float, PPtr curves
            if (discrete)
            {
                b.I32(1)                       // m_DiscreteCurves
                    .I32(1).F32(0.5f).I32(3)   // one key: time, value
                    .Str("m_Enabled").Str("Root").I32((int)ClassIDType.Behaviour).PPtr().I32(0);
            }
            b.F32(30).I32(0)                   // m_SampleRate, m_WrapMode
                .F32s(0, 0, 0, 1, 1, 1)        // m_Bounds
                .U32(0)                        // m_MuscleClipSize
                // m_MuscleClip: m_DeltaPose (root, look-at, goals, hands, DoFs), start/stop/feet, average speed
                .Do(x => XForm(x)).F32s(0, 0, 0).F32s(0, 0, 0, 0).I32(0).Do(x => HandPose(x)).Do(x => HandPose(x)).I32(0).I32(0)
                .Do(x => XForm(x)).Do(x => XForm(x)).Do(x => XForm(x)).Do(x => XForm(x))
                .F32s(0, 0, 0)
                // m_Clip: streamed (two counts), dense, constant
                .I32(0).U16(5).U16(2)
                .I32(0).U32(0).F32(30).F32(0).I32(0)
                .I32(0)
                .F32s(0, 1, 0, 0, 0, 0)        // start, stop, orientation offset, level, cycle offset, angular speed
                .I32(0).I32(0).I32(0)          // index array, value deltas, reference pose
                .Zeros(11).Align()             // mirror ... height from feet
                // m_ClipBindingConstant
                .I32(1).Do(x => BindingBytes(x, version)).I32(0);
            b.Bool(false).Bool(false).Align()  // m_HasGenericRootTransform, m_HasMotionFloatCurves
                .I32(0);                       // m_Events
            var reader = Reader(version, b, ClassIDType.AnimationClip);

            var clip = new AnimationClip(reader);

            Assert.Equal(30f, clip.m_SampleRate);
            Assert.Equal(2u, clip.m_MuscleClip.m_Clip.m_StreamedClip.discreteCurveCount);
            Assert.Equal(AtLeast(version, 6000, 5) ? 0x1234 : 0, clip.m_ClipBindingConstant.genericBindings.Single().metaData);
            if (discrete)
            {
                var curve = Assert.Single(clip.m_DiscreteCurves);
                Assert.Equal(3, curve.curve.Single().value);
                Assert.Equal("m_Enabled", curve.attribute);
                Assert.Equal("Root", curve.path);
            }
            else
            {
                Assert.Null(clip.m_DiscreteCurves);
            }
            AssertAtEnd(reader);
        }

        // --- Mesh: 6000.6 has two collision flags where m_MeshUsageFlags was (the same four bytes)

        [Theory]
        [InlineData("6000.5.0f1")]
        [InlineData("6000.6.0f1")]
        public void Mesh(string version)
        {
            static UnityBytes PackedFloats(UnityBytes b) => b.U32(0).F32(0).F32(0).I32(0).U8(0).Align();
            static UnityBytes PackedInts(UnityBytes b) => b.U32(0).I32(0).U8(0).Align();

            var b = new UnityBytes().Str("mesh")
                .I32(0)                        // m_SubMeshes
                .I32(0).I32(0).I32(0).I32(0)   // m_Shapes
                .I32(0).I32(0).U32(0)          // m_BindPose, m_BoneNameHashes, m_RootBoneNameHash
                .I32(0).I32(0)                 // m_BonesAABB, m_VariableBoneCountWeights
                .U8(0).Bool(true).Bool(false).Bool(false) // m_MeshCompression, m_IsReadable, m_KeepVertices, m_KeepIndices
                .I32(0)                        // m_IndexFormat
                .I32(0)                        // m_IndexBuffer
                .EmptyVertexData()
                // m_CompressedMesh: vertices, UV, normals, tangents, weights, normal signs, tangent signs,
                // float colors, bone indices, triangles, UV info
                .Do(x => PackedFloats(x)).Do(x => PackedFloats(x)).Do(x => PackedFloats(x)).Do(x => PackedFloats(x))
                .Do(x => PackedInts(x)).Do(x => PackedInts(x)).Do(x => PackedInts(x))
                .Do(x => PackedFloats(x))
                .Do(x => PackedInts(x)).Do(x => PackedInts(x))
                .U32(0)
                .Zeros(24);                    // m_LocalAABB
            if (AtLeast(version, 6000, 6))
            {
                b.I32(30).Bool(true).Bool(false).Align(); // m_CookingOptions, m_PreBake...CollisionMesh
            }
            else
            {
                b.I32(0).I32(30);              // m_MeshUsageFlags, m_CookingOptions
            }
            b.I32(0).Align().I32(0).Align()    // m_BakedConvexCollisionMesh, m_BakedTriangleCollisionMesh
                .F32s(1, 1)                    // m_MeshMetrics
                .I64(0).U32(77).Str("mesh.resS"); // m_StreamData
            var reader = Reader(version, b, ClassIDType.Mesh);

            var mesh = new Mesh(reader);

            var streamData = (StreamingInfo)typeof(Mesh).GetField("m_StreamData", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(mesh);
            Assert.Equal("mesh", mesh.m_Name);
            Assert.Equal(77u, streamData.size);
            Assert.Equal("mesh.resS", streamData.path);
            AssertAtEnd(reader);
        }

        // --- Shader: 6000.6 binds each texture, buffer, UAV and sampler with a Binding (encoded data, slot) where
        // there was an index (6000.6.0a2), and buffers gain m_ResourceType (6000.6.0a7); 6000.7 replaces a program's
        // own vector and matrix parameters with specialization constants (6000.7.0a2) and adds a dynamic branch
        // keyword mask to each pass (6000.7.0a3)

        private static UnityBytes ProgramParametersBytes(UnityBytes b, string version)
        {
            var bindings = AtLeast(version, 6000, 6);
            UnityBytes Bind(uint slot) => bindings ? b.U32(0x100 + slot).U32(slot) : b.I32((int)slot);

            if (AtLeast(version, 6000, 7))
            {
                b.I32(1).I32(15).U32(0x10F).U32(16); // m_SpecializationConstantParams
            }
            else
            {
                b.I32(1).I32(1).I32(2).I32(0).I8(0).I8(4).Align(); // m_VectorParams: one float4
                b.I32(0);                      // m_MatrixParams
            }
            b.I32(1).I32(3); Bind(4); Bind(5); b.Bool(false).I8(2).Align();  // m_TextureParams
            b.I32(1).I32(6); Bind(7); b.I32(1); if (bindings) b.I32(2);      // m_BufferParams
            b.I32(0);                                                           // m_ConstantBuffers
            b.I32(1).I32(8); Bind(9); b.I32(0); if (bindings) b.I32(3);      // m_ConstantBufferBindings
            b.I32(1).I32(10); Bind(11); Bind(12);                              // m_UAVParams
            b.I32(1).U32(13); Bind(14);                                        // m_Samplers
            return b;
        }

        [Theory]
        [InlineData("6000.5.0f1")]
        [InlineData("6000.6.0f1")]
        [InlineData("6000.7.0b2")]
        public void ShaderProgramParameters(string version)
        {
            var reader = Reader(version, ProgramParametersBytes(new UnityBytes(), version));

            var parameters = new SerializedProgramParameters(reader);
            AssertAtEnd(reader);

            var bindings = AtLeast(version, 6000, 6);
            var specialization = AtLeast(version, 6000, 7);
            Assert.Equal(specialization ? 0 : 1, parameters.m_VectorParams.Count);
            Assert.Equal(specialization ? new uint[] { 16 } : Array.Empty<uint>(), parameters.m_SpecializationConstantParams.Select(x => x.m_Binding.m_Slot));
            var texture = parameters.m_TextureParams.Single();
            Assert.Equal((4, 5, 2), (texture.m_Index, texture.m_SamplerIndex, (int)texture.m_Dim));
            Assert.Equal(bindings ? 0x104u : (uint?)null, texture.m_Binding?.m_EncodedData);
            Assert.Equal((7, 1, bindings ? 2 : 0), (parameters.m_BufferParams.Single().m_Index, parameters.m_BufferParams.Single().m_ArraySize, parameters.m_BufferParams.Single().m_ResourceType));
            Assert.Equal((9, bindings ? 3 : 0), (parameters.m_ConstantBufferBindings.Single().m_Index, parameters.m_ConstantBufferBindings.Single().m_ResourceType));
            Assert.Equal((11, 12), (parameters.m_UAVParams.Single().m_Index, parameters.m_UAVParams.Single().m_OriginalIndex));
            Assert.Equal((13u, 14), (parameters.m_Samplers.Single().sampler, parameters.m_Samplers.Single().bindPoint));

            // the shader converter sees the same registers whichever way they were stored
            var converted = ShaderSubProgramParameters.FromSerialized(parameters, new Dictionary<int, string> { [3] = "_MainTex" });
            var convertedTexture = converted.Textures.Single();
            Assert.Equal(("_MainTex", 4, 5), (convertedTexture.Name, convertedTexture.Index, convertedTexture.Extra));
            Assert.Equal(7, converted.Buffers.Single().Index);
            Assert.Equal(9, converted.ConstantBufferBindings.Single().Index);
            Assert.Equal((11, 12), (converted.UAVs.Single().Index, converted.UAVs.Single().Extra));
            Assert.Equal(14, converted.Samplers.Single().BindPoint);
        }

        private static UnityBytes FloatValue(UnityBytes b) => b.F32(0).Str("");

        private static UnityBytes Repeat(UnityBytes b, int count, Func<UnityBytes, UnityBytes> write)
        {
            for (int i = 0; i < count; i++)
            {
                write(b);
            }
            return b;
        }

        [Theory]
        [InlineData("6000.6.0f1")]
        [InlineData("6000.7.0b2")]
        public void ShaderPass(string version)
        {
            var mask = AtLeast(version, 6000, 7);
            var b = new UnityBytes()
                .I32(1).Str("_Color").I32(0)   // m_NameIndices
                .I32(0)                        // m_Type
                // m_State: name, 8 render target blend states of 7 values, separate blend, zClip ... alphaToMask,
                // 3 stencil ops of 4, stencil masks and ref and fog (6), fog color, fog mode, program ID, tags, LOD, lighting
                .Str("state")
                .Do(x => Repeat(x, 8 * 7, FloatValue)).Bool(false).Align()
                .Do(x => Repeat(x, 8, FloatValue))
                .Do(x => Repeat(x, 3 * 4, FloatValue))
                .Do(x => Repeat(x, 6, FloatValue))
                .Do(x => Repeat(x, 4, FloatValue)).Str("")
                .I32(0).I32(0).I32(0).I32(0).Bool(false).Align()
                .U32(0x3F);                    // m_ProgramMask
            for (int i = 0; i < 6; i++)        // vertex, fragment, geometry, hull, domain, ray tracing
            {
                b.I32(0).I32(0).I32(0)         // m_SubPrograms, m_PlayerSubPrograms, m_ParameterBlobIndices
                    .Do(x => ProgramParametersBytes(x, version))
                    .I32(0).Align();           // m_SerializedKeywordStateMask
            }
            b.Bool(false).Bool(false).Align()  // m_HasInstancingVariant, m_HasProceduralInstancingVariant
                .Str("").Str("FORWARD").Str("")
                .I32(1).Str("LightMode").Str("UniversalForward");
            if (mask)
            {
                b.I32(3).U16(1).U16(2).U16(4).Align();
            }
            var reader = Reader(version, b);

            var pass = new SerializedPass(reader);

            Assert.Equal("FORWARD", pass.m_Name);
            Assert.Equal("UniversalForward", pass.m_Tags.tags.Single().Value);
            Assert.Equal(14, pass.progRayTracing.m_CommonParameters.m_Samplers.Single().bindPoint);
            Assert.Equal(mask ? new ushort[] { 1, 2, 4 } : null, pass.m_SerializedDynamicBranchKeywordMask);
            AssertAtEnd(reader);
        }
    }

    internal static class LayoutBytes
    {
        public static UnityBytes PPtr(this UnityBytes b, long pathID = 0) => b.I32(0).I64(pathID);

        // VertexData with no vertices: count, one channel (stream, offset, format, dimension), data
        public static UnityBytes EmptyVertexData(this UnityBytes b) => b.U32(0).I32(1).U8(0).U8(0).U8(0).U8(3).I32(0).Align();
    }
}
