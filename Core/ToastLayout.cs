namespace Clip.Core
{
    /// <summary>
    /// One home for the image-toast box: the toast is capped by the notification
    /// width/height settings, and the image fills everything except the header chrome.
    /// Pure functions so the unit tests pin the size — the image toast has been shrunk
    /// by drive-by edits before, and a red test is the only thing that stops that.
    /// </summary>
    public static class ToastLayout
    {
        /// <summary>
        /// Vertical DIP the toast chrome occupies around the image, measured from the XAML:
        /// root padding 16 (Padding 10,8) + header row ~20 (24px close button, -4 top margin)
        /// + image top margin 6 = ~42, plus a few DIP slack so the toast stays inside its
        /// height cap at every DPI. Raising this shrinks every image toast: don't.
        /// </summary>
        public const double ImageChromeReserve = 50;

        /// <summary>Below this the toast is a sliver: keep a recognizable thumbnail instead.</summary>
        public const double ImageMinHeight = 60;

        /// <summary>
        /// Image toasts get a bigger box than text toasts: 1.8x the configured (owner, 3 Dec 2026)
        /// width/height caps, clamped to the monitor's working area so the toast
        /// never runs off screen. The chrome reserve still applies inside
        /// <see cref="ImageBounds"/> — this only sizes the outer cap.
        /// </summary>
        public const double ImageScale = 1.8;

        /// <summary>Image-toast outer caps from the configured caps and the monitor's available DIP.</summary>
        public static (double CapW, double CapH) ImageCaps(double cfgW, double cfgH, double availW, double availH) =>
            (System.Math.Min(cfgW * ImageScale, availW), System.Math.Min(cfgH * ImageScale, availH));

        /// <summary>Image box from the width/height caps after monitor clamping.</summary>
        public static (double MaxWidth, double MaxHeight) ImageBounds(double capW, double capH) =>
            (capW, System.Math.Max(ImageMinHeight, capH - ImageChromeReserve));
    }

    /// <summary>
    /// When a toast may be swallowed or dismissed. The window applies this; the tests pin it,
    /// because a hidden toast that still counts as "on screen" swallows the next copy.
    /// </summary>
    internal static class ToastEcho
    {
        internal const int WindowSecs = 3;
        internal const int StaleMs = 3000;

        /// <summary>A dismiss tick from the previous toast must not hide the one now showing.</summary>
        internal static bool StaleDismiss(int armedGeneration, int generation) => armedGeneration != generation;

        /// <summary>
        /// Identical text while the card is actually up, inside the echo window. A hidden card always shows again.
        /// Capture echoes are swallowed; ShowMessage re-arms the dismiss timer for the new attempt.
        /// </summary>
        internal static bool Swallow(bool onScreen, string signature, string lastSignature, double elapsedSeconds) =>
            onScreen && signature == lastSignature && elapsedSeconds < WindowSecs;

        /// <summary>A toast queued behind a frozen UI thread arrives late and startling; after this age it is dropped.</summary>
        internal static bool IsStale(double waitedMs) => waitedMs >= StaleMs;

        /// <summary>
        /// Identity of a capture toast for burst-echo suppression: an image by its stored SHA-256 (never a byte
        /// length, which collides between distinct pictures), text/messages by length + hash so a multi-MB body
        /// is never copied just to compare it.
        /// </summary>
        internal static string Signature(ClipboardItem item)
        {
            if (item == null) return "null";
            if (item.Kind == "image")
            {
                if (!string.IsNullOrEmpty(item.ImageHash)) return "i:" + item.ImageHash;
                if (item.Image != null && item.Image.Length > 0) return "i:n:" + item.Image.Length;
                return "i:t:" + (item.Thumb?.Length ?? 0);
            }
            string text = item.Text ?? "";
            return "t:" + text.Length + ":" + text.GetHashCode().ToString("x8");
        }

        internal static string MessageSignature(string message)
        {
            string text = message ?? "";
            return "m:" + text.Length + ":" + text.GetHashCode().ToString("x8");
        }
    }
}
