namespace Clip.Core
{
    /// <summary>
    /// The one theme polarity: the saved choice ("light"/"dark"/"system"), with "system" resolved
    /// from HKCU AppsUseLightTheme (0 = dark, anything else light).
    /// </summary>
    public static class ThemeRules
    {
        public static string Resolve(string choice, object appsUseLightTheme)
        {
            if (choice != "system") return choice == "light" ? "light" : "dark";
            return appsUseLightTheme is int i && i == 0 ? "dark" : "light";
        }
    }
}
