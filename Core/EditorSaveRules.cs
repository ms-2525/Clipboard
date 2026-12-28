using System;

namespace Clip.Core
{
    /// <summary>
    /// Pure guard rules for the F2 editor's save (Host/ClipHost.Settings.cs SaveEditor):
    /// empty bodies, the formatted-text ceiling, script carriers, trailing newlines and
    /// when an edited body counts as a spreadsheet grid.
    /// </summary>
    public static class EditorSaveRules
    {
        // Same ceiling the F2 editor refuses to load; a page that sends more is not describing a clip.
        public const int MaxEditorHtml = 2_000_000;

        public static bool HtmlEmpty(string html) => string.IsNullOrWhiteSpace(html);
        public static bool TextEmpty(string text) => string.IsNullOrWhiteSpace(text);
        public static bool TooBig(string html) => html.Length > MaxEditorHtml;
        public static bool HasScript(string html) =>
            html.IndexOf("<script", StringComparison.OrdinalIgnoreCase) >= 0;
        public static string TrimText(string text) => (text ?? "").TrimEnd('\r', '\n');

        /// <summary>A grid needs a real table plus a body that is one: a tab, or a row already tagged a sheet.</summary>
        public static bool IsGrid(string text, string html, bool wasSheet) =>
            html.IndexOf("<table", StringComparison.OrdinalIgnoreCase) >= 0
            && (text.IndexOf('\t') >= 0 || wasSheet);
    }
}
