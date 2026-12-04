using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // The GUI's search boxes: Scene Hierarchy search (regex or exact name) and the Asset List filter (with Exclude)
    public class TextSearchTests
    {
        private static TextSearch Create(string pattern, bool exact = false)
        {
            Assert.True(TextSearch.TryCreate(pattern, exact, out var search, out var error), error);
            return search;
        }

        [Fact]
        public void ARegex_MatchesAnywhere_AnyCase()
        {
            var search = Create("^hero_\\d+$");

            Assert.True(search.IsMatch("Hero_12"));
            Assert.False(search.IsMatch("Hero_12_lod"));
            Assert.True(Create("body").IsMatch("Hero_Body_01"));
        }

        [Fact]
        public void AnExactSearch_MatchesOnlyTheWholeName_AnyCase()
        {
            var search = Create("Body", exact: true);

            Assert.True(search.IsMatch("body"));
            Assert.True(search.IsMatch("BODY"));
            Assert.False(search.IsMatch("Body_01"));
            Assert.False(search.IsMatch("Hero_Body"));
        }

        [Fact]
        public void AnExactSearch_TakesRegexCharactersLiterally()
        {
            var search = Create("Hero (1)", exact: true);

            Assert.True(search.IsMatch("hero (1)"));
            Assert.False(search.IsMatch("Hero 1"));
            // Not a valid regex, but a valid name
            Assert.True(Create("Hero [", exact: true).IsMatch("Hero ["));
        }

        [Fact]
        public void AnInvalidRegex_IsRefused_WithItsReason()
        {
            Assert.False(TextSearch.TryCreate("Hero [", false, out var search, out var error));
            Assert.Null(search);
            Assert.False(string.IsNullOrEmpty(error));
        }

        [Fact]
        public void TheAssetListFilter_KeepsAnAssetWhenAnyColumnMatches()
        {
            var search = Create("ui/");

            // Name, container, PathID
            Assert.True(search.Keeps(false, "button", "assets/ui/button.png", "12"));
            Assert.True(search.Keeps(false, "ui/atlas", "", "13"));
            Assert.False(search.Keeps(false, "hero", "assets/chars/hero.png", "14"));
        }

        [Fact]
        public void WithExclude_TheFilterKeepsOnlyAssetsNoColumnMatches()
        {
            var search = Create("ui/");

            Assert.False(search.Keeps(true, "button", "assets/ui/button.png", "12"));
            Assert.False(search.Keeps(true, "ui/atlas", "", "13"));
            Assert.True(search.Keeps(true, "hero", "assets/chars/hero.png", "14"));
            // A match at the start of a column counts too
            Assert.False(Create("^hero").Keeps(true, "Hero", "", "15"));
        }

        [Fact]
        public void APathIDSearch_CanLeaveOutOneAsset()
        {
            var search = Create("^42$");

            Assert.False(search.Keeps(true, "a", "", "42"));
            Assert.True(search.Keeps(true, "a", "", "420"));
        }

        [Fact]
        public void NullText_IsSearchedAsEmpty()
        {
            Assert.True(Create("").IsMatch(null));
            Assert.False(Create("a").IsMatch(null));
            Assert.True(Create("", exact: true).IsMatch(null));
        }
    }
}
