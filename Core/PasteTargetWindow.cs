namespace Clip.Core
{
    /// <summary>Windows that hold the foreground for a moment and are never a paste target.</summary>
    internal static class PasteTargetWindow
    {
        internal static bool IsTaskbarOrOverflow(string className) =>
            className is "Shell_TrayWnd"
                or "Shell_SecondaryTrayWnd"
                or "NotifyIconOverflowWindow"
                or "TopLevelWindowForOverflowXamlIsland";
    }
}
