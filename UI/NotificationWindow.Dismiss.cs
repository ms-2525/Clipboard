using System;
using System.Windows.Interop;
using Clip.Core;
using Clip.Interop;
using WF = System.Windows.Forms;

namespace Clip.UI
{
    public partial class NotificationWindow
    {
        /// <summary>Starts the dismiss clock only while <paramref name="generation"/> is still the current toast.</summary>
        bool ArmDismiss(int generation, int durationMs)
        {
            if (generation != _generation) return false;
            _timer.Stop();
            _timer.Interval = TimeSpan.FromMilliseconds(durationMs);
            _armedGeneration = generation;
            _timer.Start();
            return true;
        }

        void OnDismissTick(object sender, EventArgs e)
        {
            if (ToastEcho.StaleDismiss(_armedGeneration, _generation))
            {
                _timer.Stop(); // a stale tick must not keep firing; the pending presentation re-arms it after rendering
                DiagLog.Write("toast", $"ignored stale dismiss tick for {_showLabel} (armed gen {_armedGeneration}, current {_generation})");
                return;
            }
            DismissNow();
        }

        void StartHoverPoll(int generation)
        {
            if (generation != _generation) return;
            _hoverGeneration = generation;
            _hoverPaused = false;
            _hoverPoll.Stop();
            _hoverPoll.Start();
            UpdateHover();
        }

        void StopHoverPoll()
        {
            _hoverPoll.Stop();
            _hoverPaused = false;
        }

        void OnHoverPollTick(object sender, EventArgs e)
        {
            if (!_onScreen || _hoverGeneration != _generation)
            {
                _hoverPoll.Stop();
                return;
            }
            UpdateHover();
        }

        void UpdateHover()
        {
            bool inside = CursorOverToast();
            if (inside == _hoverPaused) return;
            if (inside)
            {
                _timer.Stop();
                _hoverPaused = true;
                DiagLog.Write("toast", $"auto-dismiss paused: cursor over {_showLabel}");
                return;
            }
            _hoverPaused = false;
            if (!ArmDismiss(_hoverGeneration, _durationMs))
            {
                _hoverPoll.Stop();
                return;
            }
            DiagLog.Write("toast", $"auto-dismiss resumed for {_showLabel}");
        }

        bool CursorOverToast()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var rect)) return false;
            var cursor = WF.Cursor.Position;
            return cursor.X >= rect.Left && cursor.X < rect.Right &&
                   cursor.Y >= rect.Top && cursor.Y < rect.Bottom;
        }

        const int SwShowNoActivate = 4;
        const int SwHide = 0;

        void HideAndReset()
        {
            _onScreen = false;
            StopHoverPoll();
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            // Cloak keeps the HWND WS_VISIBLE, so WPF keeps composing and the next toast reveals in one flip.
            if (_dwmCloakOk && WindowChrome.SetCloaked(this, true))
            {
                _rawHidden = false;
                return;
            }
            _dwmCloakOk = false;
            NativeMethods.ShowWindow(hwnd, SwHide);
            _rawHidden = !NativeMethods.IsWindowVisible(hwnd);
        }

        /// <summary>Re-asserts the toast above the topmost shell (and every other topmost window) while it is on screen.</summary>
        internal void RaiseIfOnScreen()
        {
            if (_onScreen) WindowChrome.Raise(this);
        }

        public void DismissNow()
        {
            _timer.Stop();
            _generation++; // a pending frame-gated show or queued tick must not resurrect the window
            HideAndReset();
        }
    }
}
