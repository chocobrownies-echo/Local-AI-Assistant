using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace UnityLocalAssistant
{
    /// <summary>
    /// Reads a screenshot off the Windows clipboard and returns it as PNG bytes.
    ///
    /// Windows stores pasted screenshots (Win+Shift+S, most in-game captures,
    /// "copy" from an image viewer) as a <c>CF_BITMAP</c> device-dependent
    /// bitmap. We pull its raw 32-bit pixels through a memory DC with
    /// <c>GetDIBits</c>, flip the bottom-up BGR rows into Unity's top-down
    /// RGBA, and <c>EncodeToPNG</c> them. Editor-only and Windows-only; on any
    /// OS/format failure this returns null plus a human-readable
    /// <paramref name="error"/> so the chat composer can show a note instead
    /// of throwing into the send loop.
    /// </summary>
    internal static class ClipboardImage
    {
        private const uint CfBitmap = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct Bitmap
        {
            public int bmType;
            public int bmWidth;
            public int bmHeight;   // negative when top-down
            public int bmWidthBytes;
            public short bmPlanes;
            public short bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression; // 0 = BI_RGB
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfo
        {
            public BitmapInfoHeader bmiHeader;
            // 32-bit BI_RGB has no palette, so nothing follows the header.
        }

        [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
        [DllImport("user32.dll")] private static extern bool CloseClipboard();
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint uFormat);
        [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int c, out Bitmap pv);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint count, IntPtr buffer, ref BitmapInfo info, uint usage);

        public static byte[] GetPng(out string error)
        {
            error = null;
            if (!OpenClipboard(IntPtr.Zero))
            {
                error = "could not open the clipboard.";
                return null;
            }

            IntPtr hBitmap = IntPtr.Zero;
            try
            {
                hBitmap = GetClipboardData(CfBitmap);
                if (hBitmap == IntPtr.Zero)
                {
                    error = "no image on the clipboard — copy a screenshot (e.g. Win+Shift+S) first.";
                    return null;
                }

                if (GetObject(hBitmap, Marshal.SizeOf<Bitmap>(), out Bitmap bmp) <= 0)
                {
                    error = "could not read the clipboard bitmap header.";
                    return null;
                }

                int width = bmp.bmWidth;
                int height = Math.Abs(bmp.bmHeight);
                if (width <= 0 || height <= 0)
                {
                    error = "the clipboard bitmap is empty.";
                    return null;
                }
                if (bmp.bmBitsPixel != 32)
                {
                    error = "the clipboard bitmap is " + bmp.bmBitsPixel +
                            "-bit (32-bit screenshots are supported — try Win+Shift+S).";
                    return null;
                }

                IntPtr hdc = CreateCompatibleDC(IntPtr.Zero);
                IntPtr selected = SelectObject(hdc, hBitmap);
                try
                {
                    var info = new BitmapInfo();
                    info.bmiHeader.biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>();
                    info.bmiHeader.biWidth = width;
                    info.bmiHeader.biHeight = -height; // negative = top-down rows
                    info.bmiHeader.biPlanes = 1;
                    info.bmiHeader.biBitCount = 32;
                    info.bmiHeader.biCompression = 0;

                    int stride = ((width * 32 + 31) / 32) * 4;
                    IntPtr buffer = Marshal.AllocHGlobal(stride * height);
                    try
                    {
                        if (GetDIBits(hdc, hBitmap, 0, (uint)height, buffer, ref info, 0) == 0)
                        {
                            error = "could not read the clipboard bitmap pixels (GetDIBits).";
                            return null;
                        }

                        // GetDIBits wrote top-down BGRA rows; Unity wants top-down
                        // RGBA (little-endian R,G,B,A) — a per-pixel channel swap.
                        byte[] src = new byte[stride * height];
                        Marshal.Copy(buffer, src, 0, stride * height);
                        byte[] rgba = new byte[width * height * 4];
                        for (int y = 0; y < height; y++)
                        {
                            int rowSrc = y * stride;
                            int rowDst = y * width * 4;
                            for (int x = 0; x < width; x++)
                            {
                                int s = rowSrc + x * 4;
                                int d = rowDst + x * 4;
                                rgba[d + 0] = src[s + 2]; // R <- B
                                rgba[d + 1] = src[s + 1]; // G <- G
                                rgba[d + 2] = src[s + 0]; // B <- R
                                rgba[d + 3] = src[s + 3]; // A <- A
                            }
                        }

                        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
                        texture.SetPixelData(rgba, 0);
                        byte[] png = texture.EncodeToPNG();
                        UnityEngine.Object.DestroyImmediate(texture);
                        return png;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
                finally
                {
                    SelectObject(hdc, selected);
                    DeleteDC(hdc);
                    // hBitmap is owned by the clipboard — never deleted here.
                }
            }
            finally
            {
                CloseClipboard();
            }
        }
    }
}
