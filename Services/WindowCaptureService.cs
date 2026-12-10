using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace VectorStudioLite.Services
{
    public record CapturableWindowInfo(
        IntPtr Handle,
        string Title,
        string ProcessName,
        int X,
        int Y,
        int Width,
        int Height)
    {
        public string DisplayLabel => $"[{ProcessName}] {Title} ({Width}×{Height})";
    }

    public static class WindowCaptureService
    {
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int DWMWA_CLOAKED = 14;
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        public static List<CapturableWindowInfo> GetOpenWindows(IntPtr excludeSelfHandle)
        {
            var results = new List<CapturableWindowInfo>();
            int ownPid = Environment.ProcessId;

            EnumWindows((hWnd, _) =>
            {
                if (hWnd == excludeSelfHandle || !IsWindowVisible(hWnd)) return true;

                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                long exStyle = GetWindowLongPtr(hWnd, GWL_EXSTYLE).ToInt64();
                if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

                int textLen = GetWindowTextLength(hWnd);
                if (textLen <= 0) return true;

                var sb = new StringBuilder(textLen + 1);
                GetWindowText(hWnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (string.IsNullOrWhiteSpace(title) || title == "Program Manager") return true;

                GetWindowThreadProcessId(hWnd, out uint pid);
                if ((int)pid == ownPid) return true;

                string procName = "App";
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    procName = p.ProcessName;
                }
                catch { }

                if (TryGetWindowPhysicalRect(hWnd, out Int32Rect rect, out bool isMinimized))
                {
                    if (isMinimized)
                    {
                        results.Add(new CapturableWindowInfo(hWnd, $"{title} [Minimized]", procName, 0, 0, 0, 0));
                    }
                    else if (rect.Width >= 120 && rect.Height >= 100)
                    {
                        results.Add(new CapturableWindowInfo(hWnd, title, procName, rect.X, rect.Y, rect.Width, rect.Height));
                    }
                }

                return true;
            }, IntPtr.Zero);

            return results.OrderBy(w => w.ProcessName).ThenBy(w => w.Title).ToList();
        }

        public static bool TryGetWindowPhysicalRect(IntPtr hWnd, out Int32Rect rect, out bool isMinimized)
        {
            rect = Int32Rect.Empty;
            isMinimized = false;

            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return false;
            if (IsIconic(hWnd))
            {
                isMinimized = true;
                return true;
            }

            RECT raw;
            int hr = DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out raw, Marshal.SizeOf<RECT>());
            if (hr != 0)
            {
                if (!GetWindowRect(hWnd, out raw)) return false;
            }

            int w = raw.Right - raw.Left;
            int h = raw.Bottom - raw.Top;
            if (w <= 0 || h <= 0) return false;

            w -= w % 2;
            h -= h % 2;
            rect = new Int32Rect(raw.Left, raw.Top, Math.Max(0, w), Math.Max(0, h));
            return true;
        }
    }
}
