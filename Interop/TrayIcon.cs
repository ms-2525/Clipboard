using System;
using System.Drawing;
using System.Reflection;

namespace Clip.Interop
{
    /// <summary>
    /// The notification-area mark. Assets\clip.ico already holds a frame per size; Windows picks one.
    /// The exe's file icon is the same file, used only when the embedded copy cannot be read.
    /// </summary>
    internal static class TrayIcon
    {
        public static Icon Create()
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("clip.icon");
            if (stream != null)
            {
                using var loaded = new Icon(stream);
                return (Icon)loaded.Clone();
            }

            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path))
            {
                var associated = Icon.ExtractAssociatedIcon(path);
                if (associated != null) return associated;
            }
            return SystemIcons.Application;
        }
    }
}
