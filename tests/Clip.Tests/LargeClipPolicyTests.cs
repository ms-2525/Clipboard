using System.Linq;
using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    public sealed class LargeClipPolicyTests
    {
        [Fact]
        public void TakeTopRows_StopsAt500Lines()
        {
            var text = string.Join("\n", Enumerable.Range(1, 1000).Select(i => $"r{i}\tc{i}")) + "\n";
            var head = LargeClipPolicy.TakeTopRows(text, 500);
            Assert.Equal(500, LargeClipPolicy.Shape(head).rows);
            Assert.StartsWith("r1\tc1", head);
            Assert.Contains("r500\tc500", head);
            Assert.DoesNotContain("r501", head);
        }

        [Fact]
        public void Shape_CountsRowsAndCols()
        {
            var (rows, cols) = LargeClipPolicy.Shape("a\tb\tc\n1\t2\t3\n");
            Assert.Equal(2, rows);
            Assert.Equal(3, cols);
        }

        [Fact]
        public void TooLarge_UsesUtf16Budget()
        {
            Assert.True(LargeClipPolicy.IsTooLarge(new string('a', 6_000_000), 10_000_000));
            Assert.False(LargeClipPolicy.IsTooLarge(new string('a', 1000), 10_000_000));
        }
    }
}
