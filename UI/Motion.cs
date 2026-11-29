using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media;

namespace Clip.UI
{
    /// <summary>
    /// The app's only motion vocabulary (docs\RESEARCH-motion-ui.md §2/§6). Every call site reads
    /// <see cref="On"/> at the moment of use, so the Windows "Animation effects" toggle is live.
    /// </summary>
    internal static class Motion
    {
        public static bool On => SystemParameters.ClientAreaAnimation;

        public static DoubleAnimation Linear(double to, double ms)
            => new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms));
    }
}
