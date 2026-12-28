using System.Collections.Generic;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// SearchService.Filter is the plain list filter: same parser and matcher as ClipSearch, but the
    /// list carries no tag data, so include tags cannot match and exclude tags never remove a row.
    /// Fixture values are literals on purpose and ordering must match the input list.
    /// </summary>
    public class SearchServiceTests
    {
        static ClipboardItem Item(long id, string text, string app = null, string title = null, string uris = null) =>
            new ClipboardItem
            {
                Id = id,
                Kind = "text",
                Text = text,
                AppName = app,
                WindowTitle = title,
                Uris = uris
            };

        static long[] Ids(List<ClipboardItem> hits) => hits.ConvertAll(item => item.Id).ToArray();

        static List<ClipboardItem> Sample() => new List<ClipboardItem>
        {
            Item(1, "Budget report 2026", "Excel"),
            Item(2, "Invoice 104", "Tally"),
            Item(3, "budget notes", "Word")
        };

        // ---- empty query and ordering ---------------------------------------------------

        [Fact]
        public void EmptyOrWhitespaceQuery_ReturnsSameListInOrder()
        {
            var items = Sample();
            Assert.Same(items, SearchService.Filter(items, null));
            Assert.Same(items, SearchService.Filter(items, ""));
            Assert.Same(items, SearchService.Filter(items, "  \t "));
        }

        [Fact]
        public void PlainTerm_MatchesCaseInsensitiveSubstringInOrder()
        {
            var items = Sample();
            Assert.Equal(new long[] { 1, 3 }, Ids(SearchService.Filter(items, "budget")));
            Assert.Equal(new long[] { 1, 3 }, Ids(SearchService.Filter(items, "BUDGET")));
        }

        [Fact]
        public void PlainTerm_AlsoSearchesAppName()
        {
            Assert.Equal(new long[] { 2 }, Ids(SearchService.Filter(Sample(), "tally")));
        }

        [Fact]
        public void TextlessItem_FallsBackToWindowTitleAndUris()
        {
            var items = new List<ClipboardItem>
            {
                Item(1, null, title: "Holiday snapshot", uris: @"C:\pics\beach.png"),
                Item(2, null, title: "Other window", uris: @"C:\pics\cat.png")
            };
            Assert.Equal(new long[] { 1 }, Ids(SearchService.Filter(items, "holiday")));
            Assert.Equal(new long[] { 1 }, Ids(SearchService.Filter(items, "beach")));
        }

        [Fact]
        public void MultipleTerms_AreAnded()
        {
            Assert.Equal(new long[] { 1 }, Ids(SearchService.Filter(Sample(), "report budget")));
        }

        [Fact]
        public void QuotedPhrase_MatchesContiguousSubstring()
        {
            var items = new List<ClipboardItem> { Item(1, "foo bar"), Item(2, "foo then bar") };
            Assert.Equal(new long[] { 1 }, Ids(SearchService.Filter(items, "\"foo bar\"")));
        }

        // ---- exclusions and tags --------------------------------------------------------

        [Fact]
        public void NegatedTerm_ExcludesMatches()
        {
            var items = new List<ClipboardItem>
            {
                Item(1, "budget draft"),
                Item(2, "budget final"),
                Item(3, "invoice")
            };
            Assert.Equal(new long[] { 2 }, Ids(SearchService.Filter(items, "budget -draft")));
        }

        [Fact]
        public void NegativeNumber_IsLiteralTextNotExclusion()
        {
            var items = new List<ClipboardItem> { Item(1, "Balance -1"), Item(2, "Balance 2") };
            Assert.Equal(new long[] { 1 }, Ids(SearchService.Filter(items, "-1")));
        }

        [Fact]
        public void IncludeTag_CannotMatchWithoutTagData()
        {
            Assert.Empty(SearchService.Filter(Sample(), "tag:image"));
            Assert.Empty(SearchService.Filter(Sample(), "tag:excel"));
            Assert.Empty(SearchService.Filter(Sample(), "budget tag:image"));
        }

        [Fact]
        public void ExcludeTag_DoesNotRemoveAnyRowWithoutTagData()
        {
            var items = Sample();
            Assert.Equal(new long[] { 1, 2, 3 }, Ids(SearchService.Filter(items, "-tag:image")));
            Assert.Equal(new long[] { 1, 3 }, Ids(SearchService.Filter(items, "budget -tag:image")));
        }

        [Fact]
        public void UnknownTag_FallsBackToTextTerm()
        {
            var items = new List<ClipboardItem>
            {
                Item(1, "text says tag:nope"),
                Item(2, "text says nope")
            };
            Assert.Equal(new long[] { 1 }, Ids(SearchService.Filter(items, "tag:nope")));
        }

        [Fact]
        public void NoMatch_ReturnsEmptyList()
        {
            var hits = SearchService.Filter(Sample(), "nothing-like-this");
            Assert.NotNull(hits);
            Assert.Empty(hits);
        }
    }
}
