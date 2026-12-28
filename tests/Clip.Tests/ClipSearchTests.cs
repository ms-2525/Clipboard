using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// The '-' grammar of ClipSearch (AUDIT M5): a minus before a number is a negative amount to find,
    /// a minus before anything else is an exclusion. Fixture values are literals on purpose.
    /// </summary>
    public class ClipSearchTests
    {
        static bool Finds(string query, string text) =>
            ClipSearch.Matches(new ClipboardItem { Kind = "text", Text = text }, null, ClipSearch.Parse(query));

        [Fact]
        public void MinusOne_FindsNegativeAmount()
        {
            Assert.Equal(new[] { "-1" }, ClipSearch.Parse("-1").Terms);
            Assert.True(Finds("-1", "Opening balance -1"));
            Assert.False(Finds("-1", "Opening balance 2"));
        }

        [Fact]
        public void MinusFiveHundred_FindsDecimalAmount()
            => Assert.True(Finds("-500", "-500.00"));

        [Fact]
        public void MinusPointFive_IsLiteral()
            => Assert.True(Finds("-.5", "Rounding -.5"));

        [Fact]
        public void MinusWord_StillExcludes()
        {
            Assert.False(Finds("-foo", "has foo inside"));
            Assert.True(Finds("-foo", "nothing here"));
        }

        [Fact]
        public void WordAndExclusion_KeepsOnlyRowsWithoutIt()
        {
            Assert.True(Finds("bar -foo", "bar alone"));
            Assert.False(Finds("bar -foo", "bar and foo"));
            Assert.False(Finds("bar -foo", "neither"));
        }

        [Fact]
        public void MinusPhrase_StillExcludes()
        {
            Assert.False(Finds("-\"foo bar\"", "a foo bar b"));
            Assert.True(Finds("-\"foo bar\"", "foo then bar"));
        }

        [Fact]
        public void MinusTag_StillExcludesTag()
        {
            var q = ClipSearch.Parse("-tag:image");
            Assert.Equal(new[] { "image" }, q.Exclude);
            Assert.Empty(q.Terms);
        }

        [Fact]
        public void DoubleMinusNumber_ExcludesTheNegativeAmount()
        {
            Assert.False(Finds("--1", "Opening balance -1"));
            Assert.True(Finds("--1", "Opening balance 1"));
        }

        // ---- language vocabulary parity with ClipTags ----------------------------------

        [Fact]
        public void LanguageTags_AreTheCanonicalClipTagsSet()
        {
            Assert.Equal(
                new[] { "csharp", "typescript", "javascript", "python", "rust", "php", "go", "java", "shell" },
                ClipTags.LanguageTags);
        }

        [Fact]
        public void EveryClipTagsLanguage_ParsesToItsCanonicalTag_CaseInsensitively()
        {
            foreach (string language in ClipTags.LanguageTags)
            {
                Assert.True(ClipTags.IsLanguageTag(language));
                foreach (string form in new[] { language, language.ToUpperInvariant() })
                {
                    var query = ClipSearch.Parse("tag:" + form);
                    Assert.Equal(new[] { language }, query.Include);
                    Assert.Empty(query.Terms);
                    Assert.Empty(query.UnknownTags);
                    Assert.True(ClipSearch.Matches(new ClipboardItem(), new[] { language }, query));
                }
                Assert.True(ClipSearch.Matches(new ClipboardItem(), new[] { language }, ClipSearch.Parse("tag:code")));
            }
            Assert.False(ClipSearch.Matches(new ClipboardItem(), new[] { "link" }, ClipSearch.Parse("tag:code")));
        }

        [Theory]
        [InlineData("bash")]
        [InlineData("sh")]
        [InlineData("powershell")]
        [InlineData("BASH")]
        public void ShellAlias_ParsesAsCanonicalShellTag(string alias)
        {
            var query = ClipSearch.Parse("tag:" + alias);
            Assert.Equal(new[] { "shell" }, query.Include);
            Assert.Empty(query.Terms);
        }
    }
}
