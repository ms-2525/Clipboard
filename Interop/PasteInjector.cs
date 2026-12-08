using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clip.Core;

namespace Clip.Interop
{
    internal static class PasteInjector
    {
        const uint INPUT_KEYBOARD = 1;

        /// <summary>The one refusal message; the host replies with it verbatim.</summary>
        internal const string ClipboardWriteError = "Could not put this clip on the clipboard. Try again.";

        /// <summary>SendInput was refused outright (UIPI, a locked desktop): the chord never reached the app.</summary>
        internal const string PasteBlockedError = "Windows blocked the paste into that app. Click into its text area and try again.";

        /// <summary>
        /// Puts the item on the clipboard, fully committed (raw HGLOBALs or a flushed DataObject: no delayed
        /// rendering), and returns the clipboard sequence number of that write. Images as real CF_DIB + PNG, else
        /// all original formats, else text/rich text by kind. Throws <see cref="ClipboardWriteError"/> when the
        /// write did not land. <paramref name="dib"/> is an optional pre-built CF_DIB so the decode can run off the UI thread.
        /// </summary>
        public static uint WriteClipboard(ClipboardItem item, bool plain, byte[] dib = null, bool captureBack = false)
        {
            if (plain) return Written(ClipboardFormats.WriteText(item?.Text ?? string.Empty));

            // Images first: the stored "PNG" format blob would otherwise win and Office/Paint cannot consume it.
            if (item?.Kind == "image")
            {
                // Caller is expected to have loaded the full image blob (ClipboardStore.GetImage) onto the item.
                // captureBack leaves the privacy opt-out off so Clip stores this write as a new image clip.
                if (item.Image is not { Length: > 0 }) throw new InvalidOperationException(ClipboardWriteError);
                return Written(SetImageClipboard(item.Image, dib ?? BuildDib(item.Image), !captureBack));
            }

            if (item?.Formats != null && item.Formats.Count > 0)
                return Written(ClipboardFormats.Restore(item.Formats)); // round-trips every format; per-app cases never needed

            if (item != null && (!string.IsNullOrEmpty(item.Html) || !string.IsNullOrEmpty(item.Rtf)))
            {
                var data = new System.Windows.DataObject();
                data.SetData(System.Windows.DataFormats.UnicodeText, item.Text ?? string.Empty);
                if (!string.IsNullOrEmpty(item.Rtf)) data.SetData(System.Windows.DataFormats.Rtf, item.Rtf);
                if (!string.IsNullOrEmpty(item.Html)) data.SetData(System.Windows.DataFormats.Html, item.Html);
                ClipboardFormats.MarkPrivate(data);
                return Written(ClipboardFormats.Write(() => System.Windows.Clipboard.SetDataObject(data, true),
                    System.Windows.DataFormats.UnicodeText));
            }

            return Written(ClipboardFormats.WriteText(item?.Text ?? string.Empty));
        }

        /// <summary>Refuses when the write did not land: injecting then would paste whatever the clipboard held before.</summary>
        static uint Written(bool wrote)
        {
            if (!wrote) throw new InvalidOperationException(ClipboardWriteError);
            return NativeMethods.GetClipboardSequenceNumber();
        }

        /// <summary>Global-hotkey plain paste: write the text, then the chord, in one call.</summary>
        public static uint CopyAndPastePlain(ClipboardItem item)
        {
            WriteClipboard(item, plain: true);
            return SendPaste();
        }

        /// <summary>
        /// CF_DIB first (24-bpp, bottom-up, flattened on white — what Office/Paint/Win+V consume), then the stored
        /// PNG verbatim so editors that explicitly ask for PNG still see the alpha channel.
        /// </summary>
        internal static bool SetImageClipboard(byte[] png) => SetImageClipboard(png, BuildDib(png));

        internal static bool SetImageClipboard(byte[] png, byte[] dib, bool markPrivate = true)
        {
            var data = new System.Windows.DataObject();
            if (dib != null) data.SetData(System.Windows.DataFormats.Dib, new MemoryStream(dib));
            data.SetData(ClipboardFormats.PngFormat, new MemoryStream(png));
            if (markPrivate) ClipboardFormats.MarkPrivate(data);
            return ClipboardFormats.Write(() => System.Windows.Clipboard.SetDataObject(data, true), ClipboardFormats.PngFormat);
        }

        /// <summary>BITMAPINFOHEADER(40) + 24-bpp BGR rows, 4-byte stride, bottom-up, alpha composited over white.</summary>
        internal static byte[] BuildDib(byte[] png)
        {
            if (png == null || png.Length == 0) return null;
            BitmapSource src;
            try
            {
                var decoded = ToBitmapSource(png);
                if (decoded == null) return null;
                src = decoded.Format == PixelFormats.Bgra32
                    ? decoded
                    : new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);
                if (src.CanFreeze) src.Freeze();
            }
            catch { return null; } // unreadable PNG: nothing sensible to put on the clipboard

            int w = src.PixelWidth, h = src.PixelHeight;
            if (w <= 0 || h <= 0) return null;
            var pixels = new byte[w * h * 4];
            src.CopyPixels(pixels, w * 4, 0);

            int stride = (w * 3 + 3) / 4 * 4;
            var dib = new byte[40 + stride * h];
            WriteInt(dib, 0, 40);           // biSize
            WriteInt(dib, 4, w);            // biWidth
            WriteInt(dib, 8, h);            // biHeight: positive = bottom-up
            WriteInt(dib, 12, 1);           // biPlanes
            WriteInt(dib, 14, 24);          // biBitCount
            WriteInt(dib, 16, 0);           // biCompression = BI_RGB
            WriteInt(dib, 20, stride * h);  // biSizeImage

            for (int y = 0; y < h; y++)
            {
                int dst = 40 + (h - 1 - y) * stride; // first stored row is the image's last row
                int row = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x * 4;
                    int a = pixels[i + 3];
                    dib[dst + x * 3] = Flatten(pixels[i], a);
                    dib[dst + x * 3 + 1] = Flatten(pixels[i + 1], a);
                    dib[dst + x * 3 + 2] = Flatten(pixels[i + 2], a);
                }
            }
            return dib;
        }

        static void WriteInt(byte[] buffer, int offset, int value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);

        /// <summary>One channel composited over white: opaque keeps its colour, fully transparent becomes white.</summary>
        static byte Flatten(byte channel, int alpha) => (byte)((channel * alpha + 255 * (255 - alpha) + 127) / 255);

        /// <summary>
        /// An Alt/Win hotkey leaves its modifier logically down in the window that had focus, and that
        /// window's Alt release with no key in between reads as a bare Alt press — which opens its menu.
        /// An unassigned-key tap before the release (AutoHotkey's menu-mask trick) makes the release
        /// harmless. Called inside WM_HOTKEY, before the popup takes focus, so it reaches that window.
        /// Only modifiers that are really held get a key-up (see <see cref="KeyChords"/>).
        /// </summary>
        internal static void ReleaseHotkeyModifiers() => Send(KeyChords.HotkeyRelease(IsDown));

        /// <summary>True while Ctrl, Alt, Shift or a Win key is physically down: a Ctrl+V sent now would not be a clean Ctrl+V.</summary>
        internal static bool ModifiersHeld() => KeyChords.Held(IsDown).Count > 0;

        static bool IsDown(ushort vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        static uint Send(List<(ushort vk, uint flags)> sequence)
        {
            if (sequence.Count == 0) return 0;
            var inputs = new INPUT[sequence.Count];
            for (int i = 0; i < inputs.Length; i++) inputs[i] = Key(sequence[i].vk, sequence[i].flags);
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }

        /// <summary>Sends Ctrl+V to whatever has the keyboard; returns the clipboard sequence number afterwards.</summary>
        internal static uint SendPaste()
        {
            var sequence = KeyChords.Paste(IsDown);
            // A blocked chord reports success from SendInput's caller but delivers nothing; refusing here
            // keeps the host from claiming a paste that never happened.
            if (Send(sequence) != (uint)sequence.Count) throw new InvalidOperationException(PasteBlockedError);
            return NativeMethods.GetClipboardSequenceNumber();
        }

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(ushort vk);

        static BitmapImage ToBitmapSource(byte[] png)
        {
            if (png == null || png.Length == 0) return null;
            using var ms = new MemoryStream(png);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        static INPUT Key(ushort vk, uint flags) => new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } }
        };

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint n, INPUT[] inputs, int size);

        [StructLayout(LayoutKind.Sequential)]
        struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        // MOUSEINPUT must exist: it is the larger union member and keeps sizeof(INPUT) correct for x64.
        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }
    }
}
