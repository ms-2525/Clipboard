namespace Clip.Core
{
    /// <summary>
    /// One home for the toast box: configured width/height are hard maximums for every toast kind
    /// (text, table, message, image), clamped to the monitor and floored to whole physical pixels.
    /// Pure functions so the unit tests pin the size — the toast has been shrunk or enlarged by
    /// drive-by edits before, and a red test is the only thing that stops that.
    /// </summary>
    public static class ToastLayout
    {
        /// <summary>
        /// Vertical DIP the toast chrome occupies around the image, measured from the XAML:
        /// root border 2 + padding 16 (Padding 10,8) + header row 16 (18px close button, -2 top margin)
        /// + image top margin 6 = 40, plus 2 DIP slack so whole-pixel snapping stays inside the cap.
        /// Raising this shrinks every image toast: don't.
        /// </summary>
        public const double ImageChromeReserve = 42;

        /// <summary>
        /// Usable max width/height in DIP: configured caps clamped to the monitor's available DIP
        /// and floored to whole physical pixels, so no toast renders past what the user set.
        /// </summary>
        public static (double CapW, double CapH) Caps(double cfgW, double cfgH, double availW, double availH, double scale)
        {
            if (!(scale > 0)) scale = 1;
            return (CapToPixel(System.Math.Min(cfgW, availW), scale),
                    CapToPixel(System.Math.Min(cfgH, availH), scale));
        }

        /// <summary>
        /// Rounds a DIP size up to a whole physical pixel, never past the pixel-aligned cap:
        /// a fractional edge softens the hairline and corners, while crossing the cap breaks the setting.
        /// </summary>
        public static double SnapWithinCap(double dip, double cap, double scale)
        {
            if (!(scale > 0)) scale = 1;
            double snapped = System.Math.Ceiling(dip * scale - 1e-9) / scale;
            return System.Math.Min(snapped, cap);
        }

        /// <summary>
        /// Image box inside the same caps: width uses the full cap, height keeps the chrome reserve
        /// inside it (shrinking on a tiny height cap instead of pushing the toast past the setting).
        /// </summary>
        public static (double MaxWidth, double MaxHeight) ImageBounds(double capW, double capH) =>
            (capW, System.Math.Max(0, capH - ImageChromeReserve));

        static double CapToPixel(double cap, double scale) => System.Math.Floor(cap * scale + 1e-9) / scale;
    }

    /// <summary>
    /// When a toast may be swallowed or dismissed. The window applies this; the tests pin it,
    /// because a hidden toast that still counts as "on screen" swallows the next copy.
    /// </summary>
    internal static class ToastEcho
    {
        internal const int WindowSecs = 3;
        internal const int StaleMs = 3000;

        /// <summary>Echo window for a configured toast duration: the card stays up this long, so it suppresses echoes this long.</summary>
        internal static double WindowSeconds(int durationMs) => durationMs <= 0 ? 0 : durationMs / 1000.0;

        /// <summary>Elapsed seconds since a <c>Stopwatch.GetTimestamp()</c> mark (monotonic, unlike wall clock).</summary>
        internal static double SecondsSince(long sinceTimestamp) =>
            (System.Diagnostics.Stopwatch.GetTimestamp() - sinceTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;

        /// <summary>A dismiss tick from the previous toast must not hide the one now showing.</summary>
        internal static bool StaleDismiss(int armedGeneration, int generation) => armedGeneration != generation;

        /// <summary>
        /// Identical text while the card is actually up, inside the echo window. A hidden card always shows again.
        /// Capture echoes are swallowed; ShowMessage re-arms the dismiss timer for the new attempt.
        /// </summary>
        internal static bool Swallow(bool onScreen, string signature, string lastSignature, double elapsedSeconds) =>
            Swallow(onScreen, signature, lastSignature, elapsedSeconds, WindowSecs);

        internal static bool Swallow(bool onScreen, string signature, string lastSignature, double elapsedSeconds, double windowSeconds) =>
            onScreen && signature == lastSignature && elapsedSeconds >= 0 && elapsedSeconds < windowSeconds;

        /// <summary>Echo check against a monotonic show timestamp and the configured toast duration.</summary>
        internal static bool SwallowSince(bool onScreen, string signature, string lastSignature, long shownAtTimestamp, int durationMs) =>
            Swallow(onScreen, signature, lastSignature, SecondsSince(shownAtTimestamp), WindowSeconds(durationMs));

        /// <summary>A toast queued behind a frozen UI thread arrives late and startling; after this age it is dropped.</summary>
        internal static bool IsStale(double waitedMs) => waitedMs >= StaleMs;

        static long _unknownImageSeq;

        /// <summary>
        /// Identity of a capture toast for burst-echo suppression: an image by its stored SHA-256 (never a byte
        /// length, which collides between distinct pictures), text/messages by length + stable content hash
        /// (the cached <c>ClipboardItem.CachedTextHash()</c>), so a multi-MB body is never copied to compare it.
        /// </summary>
        internal static string Signature(ClipboardItem item)
        {
            if (item == null) return "null";
            if (item.Kind == "image")
            {
                if (!string.IsNullOrEmpty(item.ImageHash)) return "i:" + item.ImageHash;
                // Identity unknown: a unique token never matches, so two distinct pictures of equal length are never swallowed.
                return "i:u:" + System.Threading.Interlocked.Increment(ref _unknownImageSeq).ToString("x");
            }
            string text = item.Text ?? "";
            return "t:" + text.Length + ":" + item.CachedTextHash();
        }

        internal static string MessageSignature(string message)
        {
            string text = message ?? "";
            return "m:" + text.Length + ":" + ClipboardItem.HashUtf8(text);
        }
    }
}
