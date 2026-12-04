using System.Linq;
using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // Keys.json: the GUI and --key_index pick a key by its position, so new keys go at the end
    public class UnityCNKeysTests
    {
        [Fact]
        public void EveryKeyIs16Bytes()
        {
            var entries = UnityCNManager.GetEntries();

            Assert.NotEmpty(entries);
            Assert.All(entries, e => Assert.True(e.Validate(), e.ToString()));
        }

        [Fact]
        public void PunishingGrayRavenGlobal_HasTheOldKeyFirst_AndTheCurrentClientsKey()
        {
            var entries = UnityCNManager.GetEntries();

            // Older clients still need it, and index 0 is the default
            Assert.Equal("6B75726F6B75726F6B75726F6B75726F", entries[0].Key);
            // Client 4.8 (AssetStudioMod issue 163)
            Assert.Contains(entries, e => e.Key == "587865636F6472506547616B61326536" && e.Name.StartsWith("PGR GLB/KR"));
            Assert.Equal(entries.Length, entries.Select(e => e.Name).Distinct().Count());
        }
    }
}
