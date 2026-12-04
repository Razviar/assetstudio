using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // ModelConverter on hand-made objects: one GameObject with a mesh and a legacy Animation component
    [Collection(nameof(LogCapture))]
    public class ModelConverterTests
    {
        private static T Make<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        private sealed class Scene
        {
            private readonly SerializedFile file;
            private long nextPathID = 1;

            public Scene()
            {
                file = Make<SerializedFile>();
                file.ObjectsDic = new Dictionary<long, Object>();
            }

            public PPtr<T> Add<T>(T obj) where T : Object
            {
                obj.assetsFile = file;
                obj.m_PathID = nextPathID++;
                file.ObjectsDic.Add(obj.m_PathID, obj);
                return new PPtr<T>(0, obj.m_PathID, file);
            }

            public PPtr<T> Missing<T>() where T : Object => new PPtr<T>(0, 0, file);
        }

        // "root" with a MeshFilter and MeshRenderer for the mesh, and an Animation component playing the clips
        private static GameObject Model(Mesh mesh, params AnimationClip[] clips)
        {
            var scene = new Scene();
            var gameObject = Make<GameObject>();
            gameObject.m_Name = "root";
            var gameObjectPtr = scene.Add(gameObject);

            var transform = Make<Transform>();
            transform.m_GameObject = gameObjectPtr;
            transform.m_Children = new List<PPtr<Transform>>();
            transform.m_Father = scene.Missing<Transform>();
            transform.m_LocalRotation = new Quaternion(0, 0, 0, 1);
            transform.m_LocalScale = Vector3.One;
            scene.Add(transform);
            gameObject.m_Transform = transform;

            if (mesh != null)
            {
                var meshFilter = Make<MeshFilter>();
                meshFilter.m_GameObject = gameObjectPtr;
                meshFilter.m_Mesh = scene.Add(mesh);
                scene.Add(meshFilter);
                gameObject.m_MeshFilter = meshFilter;

                var renderer = Make<MeshRenderer>();
                renderer.m_GameObject = gameObjectPtr;
                renderer.m_Materials = new List<PPtr<Material>>();
                scene.Add(renderer);
                gameObject.m_MeshRenderer = renderer;
            }

            if (clips.Length > 0)
            {
                var animation = Make<Animation>();
                animation.m_GameObject = gameObjectPtr;
                animation.m_Animations = clips.Select(clip => scene.Add(clip)).ToList();
                scene.Add(animation);
                gameObject.m_Animation = animation;
            }
            return gameObject;
        }

        // A legacy clip moving "root" to (1, 2, 3); a broken one has no rotation curve list, as a misread clip may not
        private static AnimationClip Clip(string name, float sampleRate, bool broken = false)
        {
            var clip = Make<AnimationClip>();
            clip.m_Name = name;
            clip.m_Legacy = true;
            clip.m_SampleRate = sampleRate;
            clip.m_CompressedRotationCurves = broken ? null : new List<CompressedAnimationCurve>();
            clip.m_RotationCurves = new List<QuaternionCurve>();
            clip.m_ScaleCurves = new List<Vector3Curve>();
            clip.m_FloatCurves = new List<FloatCurve>();
            var position = new Vector3Curve("");
            position.curve.m_Curve.Add(new Keyframe<Vector3>(0f, new Vector3(1, 2, 3), Vector3.Zero, Vector3.Zero, Vector3.Zero));
            clip.m_PositionCurves = new List<Vector3Curve> { position };
            return clip;
        }

        // A triangle mesh: 3 vertices, the given submesh index counts, and the triangles that were read
        private static Mesh TriangleMesh(uint[] submeshIndexCounts, params uint[] indices)
        {
            var mesh = Make<Mesh>();
            mesh.m_Name = "tri";
            mesh.m_VertexCount = 3;
            mesh.m_Vertices = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
            mesh.m_SubMeshes = submeshIndexCounts.Select(count =>
            {
                var submesh = Make<SubMesh>();
                submesh.indexCount = count;
                return submesh;
            }).ToList();
            mesh.m_Indices = indices.ToList();
            return mesh;
        }

        private static ModelConverter.Options Options(bool exportAnimations = true) => new()
        {
            imageFormat = ImageFormat.Png,
            game = GameManager.GetGame(GameType.Normal),
            collectAnimations = true,
            exportAnimations = exportAnimations,
            exportMaterials = false,
            materials = new HashSet<Material>(),
            uvs = Enumerable.Range(0, 8).ToDictionary(i => $"UV{i}", i => (true, 0)),
            texs = new Dictionary<string, int>(),
        };

        [Fact]
        public void AClipThatFails_IsLeftOut_AndTheModelAndOtherClipsStay()
        {
            // One bad clip used to throw out of the constructor, so the whole FBX was lost
            using var log = new LogCapture();
            var model = Model(TriangleMesh(new uint[] { 3 }, 0, 1, 2), Clip("idle", 30), Clip("broken", 30, broken: true), Clip("run", 30));

            var converter = new ModelConverter(model, Options());

            Assert.Equal(new[] { "idle", "run" }, converter.AnimationList.Select(x => x.Name));
            Assert.All(converter.AnimationList, x => Assert.Single(x.TrackList));
            Assert.Single(converter.MeshList);
            Assert.Contains(log.Of(LoggerEvent.Warning), x => x.Contains("\"broken\""));
        }

        [Fact]
        public void AnimationExportOff_ListsTheClipsWithoutConvertingThem()
        {
            // Names and sample rates stay (the FBX's frame rate comes from the first clip); no clip is decoded,
            // so the broken one costs nothing either
            using var log = new LogCapture();
            var model = Model(TriangleMesh(new uint[] { 3 }, 0, 1, 2), Clip("fast", 60), Clip("broken", 30, broken: true), Clip("fast", 30));

            var converter = new ModelConverter(model, Options(exportAnimations: false));

            Assert.Equal(new[] { "fast", "broken", "fast_1" }, converter.AnimationList.Select(x => x.Name));
            Assert.Equal(new[] { 60f, 30f, 30f }, converter.AnimationList.Select(x => x.SampleRate));
            Assert.All(converter.AnimationList, x => Assert.Empty(x.TrackList));
            Assert.Empty(log.Of(LoggerEvent.Warning));
        }

        [Fact]
        public void AnimationExportOn_ConvertsTheSameClipsWithTheirTracks()
        {
            using var log = new LogCapture();
            var model = Model(TriangleMesh(new uint[] { 3 }, 0, 1, 2), Clip("fast", 60), Clip("fast", 30));

            var converter = new ModelConverter(model, Options());

            Assert.Equal(new[] { "fast", "fast_1" }, converter.AnimationList.Select(x => x.Name));
            Assert.Equal(new[] { 60f, 30f }, converter.AnimationList.Select(x => x.SampleRate));
            var track = Assert.Single(converter.AnimationList[0].TrackList);
            var key = Assert.Single(track.Translations);
            Assert.Equal(new Vector3(-1, 2, 3), key.value);
        }

        [Fact]
        public void SubmeshesCountingMoreFacesThanWereRead_KeepTheFacesThatWere()
        {
            // A mesh whose triangles were not all read (one submesh's worth here) used to throw
            // ArgumentOutOfRange in the faces loop
            using var log = new LogCapture();
            var model = Model(TriangleMesh(new uint[] { 3, 3 }, 0, 1, 2));

            var converter = new ModelConverter(model, Options());

            var mesh = Assert.Single(converter.MeshList);
            Assert.Equal(2, mesh.SubmeshList.Count);
            var face = Assert.Single(mesh.SubmeshList[0].FaceList);
            Assert.Equal(new[] { 2, 1, 0 }, face.VertexIndices);
            Assert.Empty(mesh.SubmeshList[1].FaceList);
            Assert.Contains(log.Of(LoggerEvent.Warning), x => x.Contains("\"tri\"") && x.Contains("submesh 1"));
        }
    }
}
