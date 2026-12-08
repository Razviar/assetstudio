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

        // The GUI's key list drops a row whose key does not validate; a typo used to throw out of the dialog instead
        [Theory]
        [InlineData("6B75726F6B75726F6B75726F6B75726F", true)]
        [InlineData("6b75726f6b75726f6b75726f6b75726f", true)]
        [InlineData("6B75726F6B75726F6B75726F6B7572", false)]
        [InlineData("6B75726F6B75726F6B75726F6B75726", false)]
        [InlineData("6B75726F6B75726F6B75726F6B7572ZZ", false)]
        [InlineData("not a key", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Validate_AcceptsOnly16BytesOfHex(string key, bool valid)
        {
            Assert.Equal(valid, new UnityCN.Entry("test", key).Validate());
        }
    }
}
