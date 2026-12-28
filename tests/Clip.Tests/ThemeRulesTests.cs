using Clip.Core;
using Xunit;

namespace Clip.Tests
{
    /// <summary>
    /// The one theme polarity: an explicit choice always wins, "system" follows
    /// HKCU AppsUseLightTheme (int 0 = dark, anything else = light).
    /// </summary>
    public class ThemeRulesTests
    {
        [Theory]
        [InlineData("light", 0, "light")]
        [InlineData("light", 1, "light")]
        [InlineData("light", null, "light")]
        [InlineData("dark", 0, "dark")]
        [InlineData("dark", 1, "dark")]
        [InlineData("dark", "1", "dark")]
        [InlineData("system", 0, "dark")]
        [InlineData("system", 1, "light")]
        [InlineData("system", 2, "light")]
        [InlineData("system", -1, "light")]
        [InlineData("system", "0", "light")]
        [InlineData("system", null, "light")]
        public void Resolve_MatchesChoiceOrRegistryPolarity(string choice, object appsUseLightTheme, string expected)
        {
            Assert.Equal(expected, ThemeRules.Resolve(choice, appsUseLightTheme));
        }
    }
}
