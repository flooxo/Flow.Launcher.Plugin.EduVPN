using System;
using System.Runtime.InteropServices;

namespace Flow.Launcher.Plugin.EduVPN
{
    /// <summary>
    /// Moves a window next to the visible screen area and back. eduVPN resets transparency when it shows its
    /// window, but keeps the position.
    /// </summary>
    public static class OffscreenWindow
    {
        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;
        private const int Gap = 100;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private static IntPtr movedWindow;
        private static RECT original;

        private static int Right => GetSystemMetrics(SM_XVIRTUALSCREEN) + GetSystemMetrics(SM_CXVIRTUALSCREEN);
        private static int Bottom => GetSystemMetrics(SM_YVIRTUALSCREEN) + GetSystemMetrics(SM_CYVIRTUALSCREEN);

        public static bool IsOffscreen(IntPtr window) =>
            GetWindowRect(window, out var rect) && (rect.Left >= Right || rect.Top >= Bottom);

        public static void Move(IntPtr window)
        {
            // A minimized window reports a placeholder position. It is moved once it is restored.
            if (IsIconic(window) || IsOffscreen(window) || !GetWindowRect(window, out var rect))
                return;
            if (movedWindow != window)
            {
                original = rect;
                movedWindow = window;
            }
            SetWindowPos(window, IntPtr.Zero, Right + Gap, rect.Top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }

        /// <summary>
        /// Puts the window back to where it was. Without a known position, for example after a restart of
        /// Flow Launcher, it goes to the top left of the main screen.
        /// </summary>
        public static void Restore(IntPtr window)
        {
            if (!IsIconic(window) && IsOffscreen(window))
            {
                if (movedWindow == window)
                    SetWindowPos(window, IntPtr.Zero, original.Left, original.Top, original.Right - original.Left,
                        original.Bottom - original.Top, SWP_NOZORDER | SWP_NOACTIVATE);
                else
                    SetWindowPos(window, IntPtr.Zero, Gap, Gap, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            }
            movedWindow = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
