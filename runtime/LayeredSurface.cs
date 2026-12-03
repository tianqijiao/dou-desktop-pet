using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DouDesktopPet
{
    internal sealed class LayeredSurface : IDisposable
    {
        private IntPtr dc;
        private IntPtr dib;
        private IntPtr previousObject;
        internal readonly Bitmap Bitmap;

        internal LayeredSurface(Size size)
        {
            dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero)
                throw new Win32Exception();

            try
            {
                var info = new BitmapInfoHeader
                {
                    Size = (uint)Marshal.SizeOf(typeof(BitmapInfoHeader)),
                    Width = size.Width,
                    Height = -size.Height,
                    Planes = 1,
                    BitCount = 32
                };
                IntPtr bits;
                dib = CreateDIBSection(dc, ref info, 0, out bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || bits == IntPtr.Zero)
                    throw new Win32Exception();
                previousObject = SelectObject(dc, dib);
                if (previousObject == IntPtr.Zero || previousObject == new IntPtr(-1))
                    throw new Win32Exception();

                // The DIB holds premultiplied BGRA in top-to-bottom order for UpdateLayeredWindow.
                Bitmap = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Present(IntPtr window, Point location)
        {
            var position = new NativePair(location.X, location.Y);
            var size = new NativePair(Bitmap.Width, Bitmap.Height);
            var source = new NativePair(0, 0);
            var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 };
            const uint UlwAlpha = 0x00000002;
            if (!UpdateLayeredWindow(window, IntPtr.Zero, ref position, ref size, dc, ref source,
                0, ref blend, UlwAlpha))
                throw new Win32Exception();
        }

        public void Dispose()
        {
            if (dc == IntPtr.Zero)
                return;
            if (Bitmap != null)
                Bitmap.Dispose();
            if (previousObject != IntPtr.Zero && previousObject != new IntPtr(-1))
                SelectObject(dc, previousObject);
            if (dib != IntPtr.Zero)
                DeleteObject(dib);
            DeleteDC(dc);
            dc = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            internal uint Size;
            internal int Width;
            internal int Height;
            internal ushort Planes;
            internal ushort BitCount;
            internal uint Compression;
            internal uint SizeImage;
            internal int XPelsPerMeter;
            internal int YPelsPerMeter;
            internal uint ClrUsed;
            internal uint ClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePair
        {
            internal int X;
            internal int Y;

            internal NativePair(int x, int y)
            {
                X = x;
                Y = y;
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BlendFunction
        {
            internal byte BlendOp;
            internal byte BlendFlags;
            internal byte SourceConstantAlpha;
            internal byte AlphaFormat;
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader info, uint usage,
            out IntPtr bits, IntPtr section, uint offset);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref NativePair location,
            ref NativePair size, IntPtr sourceDc, ref NativePair source, uint colorKey, ref BlendFunction blend,
            uint flags);
    }
}
