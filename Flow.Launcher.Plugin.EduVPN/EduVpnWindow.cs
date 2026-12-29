using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace Flow.Launcher.Plugin.EduVPN
{
    /// <summary>
    /// Operates the eduVPN window through Windows UI Automation, because the client has no command line.
    /// Elements are found by automation id or type, never by caption, since captions are translated.
    /// </summary>
    public class EduVpnWindow
    {
        private const uint WM_CLOSE = 0x0010;
        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;
        private const int VK_RETURN = 0x0D;
        private const int VK_HOME = 0x24;
        private const int VK_DOWN = 0x28;
        private const uint WM_ACTIVATE = 0x0006;
        private const uint WM_SYSCOMMAND = 0x0112;
        private const int SC_RESTORE = 0xF120;

        private readonly IntPtr handle;
        private readonly AutomationElement root;

        private EduVpnWindow(IntPtr handle)
        {
            this.handle = handle;
            root = AutomationElement.FromHandle(handle);
        }

        /// <summary>
        /// Path of the client or null if it is not installed.
        /// </summary>
        public static string ClientPath
        {
            get
            {
                var path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "eduVPN", "Core", "eduVPN.Client.exe");
                return File.Exists(path) ? path : null;
            }
        }

        /// <summary>
        /// Returns the visible window or null if the client is not running or hidden in the tray.
        /// </summary>
        public static EduVpnWindow Find()
        {
            foreach (var process in Process.GetProcessesByName("eduVPN.Client"))
            {
                using (process)
                {
                    if (process.MainWindowHandle != IntPtr.Zero)
                        return new EduVpnWindow(process.MainWindowHandle);
                }
            }
            return null;
        }

        /// <summary>
        /// Starts the client, or brings its window up if it is already running. A concealed window is
        /// outside the screen; it has to be open because eduVPN only creates its controls then.
        /// </summary>
        public static EduVpnWindow Open(TimeSpan timeout, bool conceal = false)
        {
            var previous = GetForegroundWindow();
            if (conceal)
                ConcealMainWindow();
            Launch();

            var watch = Stopwatch.StartNew();
            var nextLaunch = TimeSpan.FromSeconds(3);
            while (watch.Elapsed < timeout)
            {
                // Check often enough to catch the window of a client that is just starting.
                Thread.Sleep(conceal ? 20 : 200);
                if (conceal)
                    ConcealMainWindow();

                var window = Find();
                if (window != null && !IsIconic(window.handle))
                {
                    // Keep typing in the previous program possible.
                    if (conceal)
                        SetForegroundWindow(previous);
                    return window;
                }

                if (window != null)
                {
                    PostMessage(window.handle, WM_SYSCOMMAND, (IntPtr)SC_RESTORE, IntPtr.Zero);
                }
                else if (watch.Elapsed > nextLaunch)
                {
                    // The client ignores the request if it wrongly believes that its hidden window is active.
                    // Showing the window from outside does not help, it would stay empty.
                    var hidden = FindMainWindow();
                    if (hidden != IntPtr.Zero)
                        PostMessage(hidden, WM_ACTIVATE, IntPtr.Zero, IntPtr.Zero);
                    Launch();
                    nextLaunch += TimeSpan.FromSeconds(3);
                }
            }

            RevealMainWindow();
            throw new TimeoutException("The eduVPN window did not open");
        }

        private static void ConcealMainWindow()
        {
            var window = FindMainWindow();
            if (window != IntPtr.Zero)
                OffscreenWindow.Move(window);
        }

        /// <summary>
        /// Makes sure the window is not left outside the screen.
        /// </summary>
        public static void RevealMainWindow()
        {
            var window = FindMainWindow();
            if (window != IntPtr.Zero)
                OffscreenWindow.Restore(window);
        }

        /// <summary>
        /// Shows a concealed window to the user, for example after an error.
        /// </summary>
        public void Show()
        {
            OffscreenWindow.Restore(handle);
            Launch();
        }

        private static void Launch() =>
            Process.Start(new ProcessStartInfo(ClientPath) { UseShellExecute = true })?.Dispose();

        /// <summary>
        /// Returns the client's main window even if it is hidden, or zero. It is the only one with this title.
        /// </summary>
        private static IntPtr FindMainWindow()
        {
            var processes = Process.GetProcessesByName("eduVPN.Client");
            var ids = processes.Select(p => (uint)p.Id).ToHashSet();
            foreach (var process in processes)
                process.Dispose();

            var result = IntPtr.Zero;
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out var id);
                var title = new StringBuilder(64);
                if (ids.Contains(id) && GetWindowText(window, title, title.Capacity) > 0 && title.ToString() == "eduVPN")
                    result = window;
                return result == IntPtr.Zero;
            }, IntPtr.Zero);
            return result;
        }

        /// <summary>
        /// Hides the window in the tray. The client treats closing the window as hiding, the tunnel stays up.
        /// </summary>
        public void Hide()
        {
            if (IsWindowVisible(handle))
                PostMessage(handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

            // Only move it back once it is gone.
            for (var attempt = 0; attempt < 100 && IsWindowVisible(handle); attempt++)
                Thread.Sleep(20);
            OffscreenWindow.Restore(handle);
        }

        /// <summary>
        /// Returns the connection switch, or null if another page is open. Its info button is a toggle as
        /// well, but has an automation id.
        /// </summary>
        public AutomationElement FindSwitch()
        {
            return root.FindAll(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.IsTogglePatternAvailableProperty, true),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "")))
                .Cast<AutomationElement>()
                .FirstOrDefault(e => !e.Current.IsOffscreen);
        }

        /// <summary>
        /// Flips the connection switch if it is not in the wanted position yet. Returns false if it can't be used now.
        /// </summary>
        public bool TrySwitch(bool on)
        {
            var element = FindSwitch();
            if (element == null || !element.Current.IsEnabled)
                return false;

            var toggle = (TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern);
            if (toggle.Current.ToggleState == ToggleState.On != on)
                toggle.Toggle();
            return true;
        }

        public bool ShowsText(IEnumerable<string> texts)
        {
            return texts.Any(text => root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                new PropertyCondition(AutomationElement.NameProperty, text))) != null);
        }

        /// <summary>
        /// Selects a profile in the drop-down of the connection page. Returns false if it is not listed. Uses the
        /// arrow keys, because opening the list would show it on the screen.
        /// </summary>
        public bool TrySelectProfile(IReadOnlyList<string> names)
        {
            var box = FindById("Profiles");
            if (box == null)
                return false;
            if (names.Contains(GetSelection(box)))
                return true;

            box.SetFocus();
            WaitFor(() => box.Current.HasKeyboardFocus);
            PressKey(VK_HOME);
            Thread.Sleep(100);

            while (true)
            {
                var selected = GetSelection(box);
                if (names.Contains(selected))
                    return true;

                PressKey(VK_DOWN);
                if (!WaitFor(() => GetSelection(box) != selected))
                    return false; // End of the list.
            }
        }

        private static string GetSelection(AutomationElement box) =>
            ((SelectionPattern)box.GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection()
                .FirstOrDefault()?.Current.Name;

        private static bool WaitFor(Func<bool> condition)
        {
            for (var attempt = 0; attempt < 25; attempt++)
            {
                if (condition())
                    return true;
                Thread.Sleep(20);
            }
            return false;
        }

        /// <summary>
        /// Sends a key to this window only, not to whatever has the focus.
        /// </summary>
        private void PressKey(int key)
        {
            PostMessage(handle, WM_KEYDOWN, (IntPtr)key, (IntPtr)1);
            PostMessage(handle, WM_KEYUP, (IntPtr)key, unchecked((IntPtr)(int)0xC0000001));
        }

        /// <summary>
        /// Opens a server on the start page. Returns false if the start page is not open or does not list it.
        /// </summary>
        public bool TryOpenServer(IReadOnlyList<string> names)
        {
            foreach (var id in new[] { "InstituteAccessServers", "SecureInternetServers", "OwnServers" })
            {
                var list = FindById(id);
                var item = list == null ? null : FindListItem(list, names);
                if (item == null)
                    continue;

                // The page only reacts to click or Enter.
                ((SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                item.SetFocus();
                PressKey(VK_RETURN);
                return true;
            }
            return false;
        }

        private AutomationElement FindById(string id) =>
            root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

        private static AutomationElement FindListItem(AutomationElement parent, IReadOnlyList<string> names)
        {
            return parent.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem))
                .Cast<AutomationElement>()
                .FirstOrDefault(e => names.Contains(e.Current.Name));
        }

        private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, StringBuilder text, int size);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    }
}
