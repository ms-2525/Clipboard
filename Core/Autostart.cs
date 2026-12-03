using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Clip.Interop;
using Microsoft.Win32;

namespace Clip.Core
{
    /// <summary>
    /// "Start on login" is one shortcut in the user's own Startup folder, named after the product.
    /// A visible file the owner can find, inspect and delete by hand — a registry Run value cannot be.
    /// </summary>
    public static class Autostart
    {
        // Where the previous release kept the entry; removed once so nobody starts twice.
        const string LegacyRunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

        static string Product => Assembly.GetEntryAssembly()?.GetName().Name ?? "Clip";

        /// <summary>The one shortcut this app owns: <c>%APPDATA%\...\Startup\&lt;product&gt;.lnk</c>.</summary>
        public static string ShortcutPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup), Product + ".lnk");

        /// <summary>Every shortcut read and write in the process goes through this one serialized queue.</summary>
        public static readonly AutostartLane Lane = new AutostartLane(ReadShortcut, WriteShortcut);

        /// <summary>The last value seen by any read or write (null before the first); instant, safe on the UI thread.</summary>
        public static bool? Known => Lane.Known;

        /// <summary>Blocking read (0.5 s+ on a slow shell). Never call on the UI thread: use <see cref="ReadAsync"/>.</summary>
        public static bool IsEnabled() => Lane.Read();

        /// <summary>Blocking write (seconds on a slow shell). Never call on the UI thread: use <see cref="WriteAsync"/>.</summary>
        public static bool Set(bool enable) => Lane.Write(enable);

        public static Task<bool> ReadAsync() => Lane.ReadAsync();

        public static Task<bool> WriteAsync(bool enable) => Lane.WriteAsync(enable);

        /// <summary>
        /// App start, off the UI thread: moves the old registry entry, writes the shortcut once on a fresh install
        /// (so the tray tick and the Settings switch agree from the first right-click) and otherwise just fills <see cref="Known"/>.
        /// </summary>
        public static Task<bool> StartupAsync(bool freshInstall) => Lane.Run(() =>
        {
            MigrateLegacyRunEntry();
            if (freshInstall) Set(true);
            return Known ?? IsEnabled();
        });

        /// <summary>
        /// True only when the shortcut exists AND launches this exact exe. Read fresh every time, so the
        /// tray tick and the Settings switch show what Windows will really do; a shortcut left pointing at
        /// an older copy of the exe reads as off, because at login it would start that other copy.
        /// </summary>
        static bool ReadShortcut()
        {
            try
            {
                string target = ShortcutLink.TargetOf(ShortcutPath);
                string exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(target)) return false;
                if (string.IsNullOrEmpty(exe)) return true; // a shortcut exists; nothing to compare it with
                return string.Equals(target, exe, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false; // a settings tick must never throw; treat unreadable as off
            }
        }

        /// <summary>
        /// A settings save touches the Startup folder only when the request differs from what is on disk:
        /// antivirus inspects every write there, which froze each save for seconds. The disk is read fresh
        /// each save, so a shortcut deleted by hand is still rewritten when the switch says on.
        /// </summary>
        public static bool NeedsWrite(bool? requested, bool onDisk) => requested.HasValue && requested.Value != onDisk;

        /// <summary>Creates or deletes the shortcut; false when it could not. A toggle must never crash the app.</summary>
        static bool WriteShortcut(bool enable)
        {
            try
            {
                // ProcessPath is the launchable .exe; Assembly.Location is empty in a
                // single-file build, so there is no useful fallback.
                string exe = Environment.ProcessPath;
                if (enable)
                {
                    if (string.IsNullOrEmpty(exe)) return false;
                    Directory.CreateDirectory(Path.GetDirectoryName(ShortcutPath));
                    ShortcutLink.Create(ShortcutPath, exe);
                }
                else
                {
                    ShortcutLink.Delete(ShortcutPath);
                }
                return true;
            }
            catch (Exception)
            {
                return false; // a settings toggle must never crash the app; leave the folder as it was
            }
        }

        /// <summary>
        /// One-way move off the old registry entry: if it exists it was the user's "on", so the shortcut is
        /// written first and the value deleted second — at no point is neither in place. Idempotent: with no
        /// value left it does nothing (a user who turned it off stays off).
        /// </summary>
        public static void MigrateLegacyRunEntry()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey, true))
                {
                    if (key?.GetValue(Product) == null) return;

                    // Only claim "on" when a usable exe path exists to point the shortcut at.
                    if (!string.IsNullOrEmpty(Environment.ProcessPath)) Set(true);
                    key.DeleteValue(Product, false);
                }
            }
            catch (Exception)
            {
                // Locked registry or no write access: the old value stays and the app still starts.
                // The next launch retries; nothing here justifies blocking startup.
            }
        }
    }
}
