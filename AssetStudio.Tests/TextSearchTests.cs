using AssetStudio;
using Xunit;

namespace AssetStudio.Tests
{
    // The GUI's search boxes: Scene Hierarchy search (regex or exact name)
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
        public void NullText_IsSearchedAsEmpty()
        {
            Assert.True(Create("").IsMatch(null));
            Assert.False(Create("a").IsMatch(null));
            Assert.True(Create("", exact: true).IsMatch(null));
        }
    }
}
