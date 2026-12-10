using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace VectorStudioLite.Services
{
    public record MonitorDisplayInfo(
        int OutputIndex,
        string DeviceName,
        string FriendlyLabel,
        bool IsPrimary,
        int X,
        int Y,
        int Width,
        int Height,
        int RefreshHz,
        List<string> SupportedResolutions);

    public static class DisplayService
    {
        private const int ENUM_CURRENT_SETTINGS = -1;
        private const uint DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;
        private const uint DISPLAY_DEVICE_PRIMARY_DEVICE = 0x4;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public uint StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINTL
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public POINTL dmPosition;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        public static List<MonitorDisplayInfo> GetConnectedMonitors()
        {
            var monitors = new List<MonitorDisplayInfo>();
            uint devNum = 0;

            while (true)
            {
                var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevices(null, devNum, ref dd, 0)) break;
                devNum++;

                if ((dd.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;

                bool isPrimary = (dd.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0;

                var currentMode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                if (!EnumDisplaySettings(dd.DeviceName, ENUM_CURRENT_SETTINGS, ref currentMode)) continue;

                var resSet = new HashSet<(int W, int H)>();
                int modeIdx = 0;
                while (true)
                {
                    var mode = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                    if (!EnumDisplaySettings(dd.DeviceName, modeIdx++, ref mode)) break;
                    if (mode.dmPelsWidth >= 640 && mode.dmPelsHeight >= 480)
                    {
                        int evenW = mode.dmPelsWidth - (mode.dmPelsWidth % 2);
                        int evenH = mode.dmPelsHeight - (mode.dmPelsHeight % 2);
                        resSet.Add((evenW, evenH));
                    }
                }

                int curW = currentMode.dmPelsWidth - (currentMode.dmPelsWidth % 2);
                int curH = currentMode.dmPelsHeight - (currentMode.dmPelsHeight % 2);
                resSet.Add((curW, curH));

                var orderedRes = resSet
                    .OrderByDescending(r => r.W * r.H)
                    .ThenByDescending(r => r.W)
                    .Select(r => $"{r.W}x{r.H}")
                    .ToList();

                int idx = monitors.Count;
                string tag = isPrimary ? "Primary" : $"Display {idx + 1}";
                string label = $"Monitor {idx + 1} ({tag}) — {curW}×{curH} @ {currentMode.dmDisplayFrequency}Hz";

                monitors.Add(new MonitorDisplayInfo(
                    idx,
                    dd.DeviceName,
                    label,
                    isPrimary,
                    currentMode.dmPosition.x,
                    currentMode.dmPosition.y,
                    curW,
                    curH,
                    currentMode.dmDisplayFrequency,
                    orderedRes));
            }

            monitors = monitors
                .OrderByDescending(m => m.IsPrimary)
                .ThenBy(m => m.X)
                .Select((m, i) => m with
                {
                    OutputIndex = i,
                    FriendlyLabel = $"Monitor {i + 1} ({(m.IsPrimary ? "Primary" : "Secondary")}) — {m.Width}×{m.Height} @ {m.RefreshHz}Hz"
                })
                .ToList();

            if (monitors.Count == 0)
            {
                monitors.Add(new MonitorDisplayInfo(
                    0, "DISPLAY1", "Monitor 1 (Primary) — 1920×1080 @ 60Hz", true,
                    0, 0, 1920, 1080, 60,
                    new List<string> { "1920x1080", "1600x900", "1366x768", "1280x720" }));
            }

            return monitors;
        }

        public static Int32Rect GetVirtualDesktopPhysicalBounds(List<MonitorDisplayInfo> monitors)
        {
            if (monitors.Count == 0) return new Int32Rect(0, 0, 1920, 1080);

            int minX = monitors.Min(m => m.X);
            int minY = monitors.Min(m => m.Y);
            int maxX = monitors.Max(m => m.X + m.Width);
            int maxY = monitors.Max(m => m.Y + m.Height);

            int w = maxX - minX;
            int h = maxY - minY;
            w -= w % 2;
            h -= h % 2;

            return new Int32Rect(minX, minY, w, h);
        }
    }
}
