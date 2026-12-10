using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VectorStudioLite.Services
{
    public static class ScreenPreviewCapture
    {
        private const int SRCCOPY = 0x00CC0020;
        private const int COLORONCOLOR = 3;
        private const uint BI_RGB = 0;
        private const uint DIB_RGB_COLORS = 0;
        private const uint PW_RENDERFULLCONTENT = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(
            IntPtr hdc, [In] ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        private static extern int SetStretchBltMode(IntPtr hdc, int iStretchMode);

        [DllImport("gdi32.dll")]
        private static extern bool StretchBlt(
            IntPtr hdcDest, int nXOriginDest, int nYOriginDest, int nWidthDest, int nHeightDest,
            IntPtr hdcSrc, int nXOriginSrc, int nYOriginSrc, int nWidthSrc, int nHeightSrc, int dwRop);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        public static BitmapSource? CaptureScaledRegion(int srcX, int srcY, int srcW, int srcH, int maxPreviewWidth = 640)
        {
            if (srcW <= 0 || srcH <= 0) return null;

            double scale = srcW > maxPreviewWidth ? (double)maxPreviewWidth / srcW : 1.0;
            int dstW = Math.Max(32, (int)(srcW * scale));
            int dstH = Math.Max(32, (int)(srcH * scale));

            IntPtr screenDc = IntPtr.Zero;
            IntPtr memDc = IntPtr.Zero;
            IntPtr hDib = IntPtr.Zero;
            IntPtr oldObj = IntPtr.Zero;

            try
            {
                screenDc = GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero) return null;

                memDc = CreateCompatibleDC(screenDc);
                if (memDc == IntPtr.Zero) return null;

                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = dstW,
                        biHeight = -dstH,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = BI_RGB
                    }
                };

                hDib = CreateDIBSection(memDc, ref bmi, DIB_RGB_COLORS, out IntPtr bitsPtr, IntPtr.Zero, 0);
                if (hDib == IntPtr.Zero || bitsPtr == IntPtr.Zero) return null;

                oldObj = SelectObject(memDc, hDib);
                SetStretchBltMode(memDc, COLORONCOLOR);
                StretchBlt(memDc, 0, 0, dstW, dstH, screenDc, srcX, srcY, srcW, srcH, SRCCOPY);

                int stride = dstW * 4;
                int bufferSize = stride * dstH;
                byte[] pixels = new byte[bufferSize];
                Marshal.Copy(bitsPtr, pixels, 0, bufferSize);

                var bmp = BitmapSource.Create(dstW, dstH, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
                if (hDib != IntPtr.Zero) DeleteObject(hDib);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        /// <summary>
        /// Captures ONLY the target window via DWM PrintWindow(PW_RENDERFULLCONTENT),
        /// completely ignoring any other app windows or popups placed on top of it.
        /// </summary>
        public static BitmapSource? CaptureWindowIsolated(IntPtr hWnd, int maxPreviewWidth = 640)
        {
            if (hWnd == IntPtr.Zero || IsIconic(hWnd)) return null;
            if (!GetWindowRect(hWnd, out RECT r)) return null;

            int srcW = r.Right - r.Left;
            int srcH = r.Bottom - r.Top;
            if (srcW < 32 || srcH < 32) return null;

            double scale = srcW > maxPreviewWidth ? (double)maxPreviewWidth / srcW : 1.0;
            int dstW = Math.Max(32, (int)(srcW * scale));
            int dstH = Math.Max(32, (int)(srcH * scale));

            IntPtr screenDc = IntPtr.Zero;
            IntPtr srcDc = IntPtr.Zero;
            IntPtr srcBmp = IntPtr.Zero;
            IntPtr oldSrc = IntPtr.Zero;
            IntPtr dstDc = IntPtr.Zero;
            IntPtr hDib = IntPtr.Zero;
            IntPtr oldDst = IntPtr.Zero;

            try
            {
                screenDc = GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero) return null;

                srcDc = CreateCompatibleDC(screenDc);
                srcBmp = CreateCompatibleBitmap(screenDc, srcW, srcH);
                oldSrc = SelectObject(srcDc, srcBmp);

                if (!PrintWindow(hWnd, srcDc, PW_RENDERFULLCONTENT))
                    return null;

                dstDc = CreateCompatibleDC(screenDc);
                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = dstW,
                        biHeight = -dstH,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = BI_RGB
                    }
                };

                hDib = CreateDIBSection(dstDc, ref bmi, DIB_RGB_COLORS, out IntPtr bitsPtr, IntPtr.Zero, 0);
                if (hDib == IntPtr.Zero || bitsPtr == IntPtr.Zero) return null;

                oldDst = SelectObject(dstDc, hDib);
                SetStretchBltMode(dstDc, COLORONCOLOR);
                StretchBlt(dstDc, 0, 0, dstW, dstH, srcDc, 0, 0, srcW, srcH, SRCCOPY);

                int stride = dstW * 4;
                int bufferSize = stride * dstH;
                byte[] pixels = new byte[bufferSize];
                Marshal.Copy(bitsPtr, pixels, 0, bufferSize);

                var bmp = BitmapSource.Create(dstW, dstH, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (oldDst != IntPtr.Zero && dstDc != IntPtr.Zero) SelectObject(dstDc, oldDst);
                if (hDib != IntPtr.Zero) DeleteObject(hDib);
                if (dstDc != IntPtr.Zero) DeleteDC(dstDc);
                if (oldSrc != IntPtr.Zero && srcDc != IntPtr.Zero) SelectObject(srcDc, oldSrc);
                if (srcBmp != IntPtr.Zero) DeleteObject(srcBmp);
                if (srcDc != IntPtr.Zero) DeleteDC(srcDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
    }
}
