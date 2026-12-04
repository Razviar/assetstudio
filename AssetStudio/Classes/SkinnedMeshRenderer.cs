using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text;

namespace AssetStudio
{
    public sealed class SkinnedMeshRenderer : Renderer
    {
        public PPtr<Mesh> m_Mesh;
        public List<PPtr<Transform>> m_Bones;
        public float[] m_BlendShapeWeights;
        public PPtr<Transform> m_RootBone;
        public AABB m_AABB;
        public bool m_DirtyAABB;

        public SkinnedMeshRenderer(ObjectReader reader) : base(reader)
        {
            int m_Quality = reader.ReadInt32();
            var m_UpdateWhenOffscreen = reader.ReadBoolean();
            var m_SkinNormals = reader.ReadBoolean(); //3.1.0 and below
            reader.AlignStream();

            if (version[0] == 2 && version[1] < 6) //2.6 down
            {
                var m_DisableAnimationWhenOffscreen = new PPtr<Animation>(reader);
            }

            m_Mesh = new PPtr<Mesh>(reader);

            var numBones = reader.ReadInt32();
            m_Bones = new List<PPtr<Transform>>();
            for (int b = 0; b < numBones; b++)
            {
                m_Bones.Add(new PPtr<Transform>(reader));
            }

            if (version[0] > 4 || (version[0] == 4 && version[1] >= 3)) //4.3 and up
            {
                m_BlendShapeWeights = reader.ReadSingleArray();
            }

            // m_RootBone and m_AABB end the object in Unity's layout, but only the Genshin group read them before.
            // For any other game a tail that does not fit (its own layout, read without a type tree) is left out, so
            // the renderer still loads with what was read, as it did; with a type tree, Read then uses that instead.
            var tailStart = reader.Position;
            try
            {
                ReadTail(reader);
            }
            catch (Exception) when (!reader.Game.Type.IsGIGroup())
            {
                reader.Position = tailStart;
                m_RootBone = null;
                m_AABB = null;
                m_DirtyAABB = false;
            }
        }

        private void ReadTail(ObjectReader reader)
        {
            if (version[0] > 3 || (version[0] == 3 && version[1] >= 5)) //3.5 and up
            {
                m_RootBone = new PPtr<Transform>(reader);
            }

            if (version[0] > 3 || (version[0] == 3 && version[1] >= 4)) //3.4 and up
            {
                // Vector3f: three floats in every version (ReadVector3 reads four before 5.4)
                var m_Center = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var m_Extent = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                m_AABB = new AABB(m_Center, m_Extent);
                m_DirtyAABB = reader.ReadBoolean();
                if (version[0] > 4 || (version[0] == 4 && version[1] >= 1)) //4.1 and up
                {
                    reader.AlignStream();
                }
            }
        }

        internal SkinnedMeshRenderer(ObjectReader reader, OrderedDictionary type) : base(reader, type)
        {
            m_Mesh = new PPtr<Mesh>(type["m_Mesh"] as OrderedDictionary, assetsFile);
            if (type["m_Bones"] is not List<object> bones)
            {
                throw new InvalidDataException("No m_Bones in the type tree read");
            }
            m_Bones = bones.Select(x => new PPtr<Transform>(x as OrderedDictionary, assetsFile)).ToList();
            if (type["m_BlendShapeWeights"] is List<object> blendShapeWeights) //4.3 and up
            {
                m_BlendShapeWeights = blendShapeWeights.Select(x => Convert.ToSingle(x)).ToArray();
            }
            if (type["m_RootBone"] is OrderedDictionary rootBone) //3.5 and up
            {
                m_RootBone = new PPtr<Transform>(rootBone, assetsFile);
            }
            if (type["m_AABB"] is OrderedDictionary aabb)
            {
                m_AABB = new AABB(ToVector3(aabb["m_Center"]), ToVector3(aabb["m_Extent"]));
            }
            if (type["m_DirtyAABB"] is bool dirtyAABB)
            {
                m_DirtyAABB = dirtyAABB;
            }
        }

        // Field by field, or from the type tree when that does not fit the object (Renderer.Read)
        public static SkinnedMeshRenderer Read(ObjectReader reader) =>
            Read(reader, r => new SkinnedMeshRenderer(r), (r, type) => new SkinnedMeshRenderer(r, type));

        private static Vector3 ToVector3(object value)
        {
            var v = (OrderedDictionary)value;
            return new Vector3(Convert.ToSingle(v["x"]), Convert.ToSingle(v["y"]), Convert.ToSingle(v["z"]));
        }
    }
}
