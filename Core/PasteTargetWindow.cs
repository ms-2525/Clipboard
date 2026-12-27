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

        /// <summary>
        /// A popup paste may take focus only while Clip's own shell still owns the foreground (or the
        /// target already does). If the user moved to another app while the paste was getting ready,
        /// dragging the old target forward and typing there would paste into the wrong place.
        /// </summary>
        internal static bool MayTakeFocusForPaste(bool foregroundIsClip, bool foregroundIsTarget) =>
            foregroundIsClip || foregroundIsTarget;
    }
}
