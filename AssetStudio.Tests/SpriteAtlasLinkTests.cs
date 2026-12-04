using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using AssetStudio;
using Xunit;
using static AssetStudio.Tests.SyntheticUnityFiles;

namespace AssetStudio.Tests
{
    // After loading, each SpriteAtlas points the sprites it packs at itself. A sprite whose own atlas is not loaded
    // threw a NullReferenceException there, which ended the whole load (and the CLI's run).
    public class SpriteAtlasLinkTests
    {
        private readonly AssetsManager manager = new AssetsManager { Game = GameManager.GetGame(GameType.Normal) };
        private readonly AssetStudio.SerializedFile file;

        public SpriteAtlasLinkTests()
        {
            var bytes = AssetsFile("6000.0.58f2");
            file = new AssetStudio.SerializedFile(new FileReader("CAB-atlas", new MemoryStream(bytes)), manager);
            manager.assetsFileList.Add(file);
        }

        // The readers need a real object; these tests only need the fields the linking looks at
        private SpriteAtlas NewAtlas(long pathID, bool isVariant, params Sprite[] packed)
        {
            var atlas = (SpriteAtlas)RuntimeHelpers.GetUninitializedObject(typeof(SpriteAtlas));
            atlas.assetsFile = file;
            atlas.m_PathID = pathID;
            atlas.m_Name = "atlas" + pathID;
            atlas.m_IsVariant = isVariant;
            atlas.m_PackedSprites = new List<PPtr<Sprite>>();
            foreach (var sprite in packed)
                atlas.m_PackedSprites.Add(new PPtr<Sprite>(0, sprite.m_PathID, file));
            atlas.m_RenderDataMap = new Dictionary<KeyValuePair<Guid, long>, SpriteAtlasData> { [new(Guid.NewGuid(), 1)] = null };
            file.AddObject(atlas);
            return atlas;
        }

        private Sprite NewSprite(long pathID, long atlasPathID)
        {
            var sprite = (Sprite)RuntimeHelpers.GetUninitializedObject(typeof(Sprite));
            sprite.assetsFile = file;
            sprite.m_PathID = pathID;
            sprite.m_Name = "sprite" + pathID;
            sprite.m_SpriteAtlas = new PPtr<SpriteAtlas>(0, atlasPathID, file);
            file.AddObject(sprite);
            return sprite;
        }

        private static long AtlasOf(Sprite sprite) => sprite.m_SpriteAtlas.TryGet(out var atlas) ? atlas.m_PathID : 0;

        [Fact]
        public void ASpriteWhoseAtlasIsNotLoaded_GetsTheAtlasThatPacksIt()
        {
            var sprite = NewSprite(10, atlasPathID: 999); // 999 is in no loaded file
            var atlas = NewAtlas(20, false, sprite);

            AssetsManager.LinkPackedSprites(atlas);

            Assert.Equal(20, AtlasOf(sprite));
            Assert.Equal(0, sprite.m_SpriteAtlas.m_FileID);
        }

        [Fact]
        public void ASpriteWithoutAnAtlas_GetsTheAtlasThatPacksIt()
        {
            var sprite = NewSprite(10, atlasPathID: 0);
            var atlas = NewAtlas(20, false, sprite);

            AssetsManager.LinkPackedSprites(atlas);

            Assert.Equal(20, AtlasOf(sprite));
        }

        [Fact]
        public void ASpriteOfAVariant_MovesToTheMasterAtlas_AndOneOfAnotherAtlasStays()
        {
            var variant = NewAtlas(30, true);
            var other = NewAtlas(40, false);
            var ofVariant = NewSprite(10, atlasPathID: 30);
            var ofOther = NewSprite(11, atlasPathID: 40);
            var master = NewAtlas(20, false, ofVariant, ofOther);

            AssetsManager.LinkPackedSprites(master);

            Assert.Equal(20, AtlasOf(ofVariant));
            Assert.Equal(40, AtlasOf(ofOther));
        }
    }
}
