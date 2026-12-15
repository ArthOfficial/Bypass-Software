using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace BypassSoftware
{
    internal sealed class ScreenCapture : IDisposable
    {
        private readonly Rectangle area;
        private readonly Bitmap desktop;
        private readonly Bitmap resized;
        private readonly Graphics desktopGraphics;
        private readonly Graphics resizeGraphics;
        private readonly MemoryStream buffer = new MemoryStream(256 * 1024);
        private readonly EncoderParameters jpegSettings = new EncoderParameters(1);
        private readonly ImageCodecInfo jpegEncoder;

        public ScreenCapture(Rectangle area)
        {
            this.area = area;
            try
            {
                desktop = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
                desktopGraphics = Graphics.FromImage(desktop);
                Size output = Fit(area.Size, new Size(1920, 1080));
                if (output != area.Size)
                {
                    resized = new Bitmap(output.Width, output.Height, PixelFormat.Format32bppRgb);
                    resizeGraphics = Graphics.FromImage(resized);
                    resizeGraphics.CompositingMode = CompositingMode.SourceCopy;
                    resizeGraphics.InterpolationMode = InterpolationMode.Bilinear;
                    resizeGraphics.PixelOffsetMode = PixelOffsetMode.Half;
                }

                jpegEncoder = Array.Find(ImageCodecInfo.GetImageEncoders(), codec => codec.FormatID == ImageFormat.Jpeg.Guid);
                jpegSettings.Param[0] = new EncoderParameter(Encoder.Quality, 72L);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public byte[] NextFrame()
        {
            IntPtr display = GetDC(IntPtr.Zero);
            if (display == IntPtr.Zero) throw new Win32Exception();
            try
            {
                IntPtr destination = desktopGraphics.GetHdc();
                try
                {
                    const uint copyWithLayeredWindows = 0x40CC0020;
                    if (!BitBlt(destination, 0, 0, area.Width, area.Height, display, area.X, area.Y, copyWithLayeredWindows))
                        throw new Win32Exception();
                    DrawCursor(destination);
                }
                finally { desktopGraphics.ReleaseHdc(destination); }
            }
            finally { ReleaseDC(IntPtr.Zero, display); }

            if (resized != null) resizeGraphics.DrawImage(desktop, 0, 0, resized.Width, resized.Height);
            buffer.SetLength(0);
            (resized ?? desktop).Save(buffer, jpegEncoder, jpegSettings);
            return buffer.ToArray();
        }

        private void DrawCursor(IntPtr destination)
        {
            var cursor = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
            if (!GetCursorInfo(ref cursor) || (cursor.Flags & 1) == 0 || !area.Contains(cursor.Position)) return;

            IconInfo icon;
            if (!GetIconInfo(cursor.Handle, out icon)) return;
            try
            {
                DrawIconEx(destination, cursor.Position.X - area.X - (int)icon.HotspotX,
                    cursor.Position.Y - area.Y - (int)icon.HotspotY, cursor.Handle, 0, 0, 0, IntPtr.Zero, 3);
            }
            finally
            {
                if (icon.Mask != IntPtr.Zero) DeleteObject(icon.Mask);
                if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);
            }
        }

        public static Size Fit(Size source, Size limit)
        {
            double scale = Math.Min((double)limit.Width / source.Width, (double)limit.Height / source.Height);
            scale = Math.Min(1, scale);
            return new Size(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)));
        }

        public void Dispose()
        {
            if (resizeGraphics != null) resizeGraphics.Dispose();
            if (resized != null) resized.Dispose();
            if (desktopGraphics != null) desktopGraphics.Dispose();
            if (desktop != null) desktop.Dispose();
            jpegSettings.Dispose();
            buffer.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo
        {
            public int Size;
            public uint Flags;
            public IntPtr Handle;
            public Point Position;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IconInfo
        {
            public int IsIcon;
            public uint HotspotX;
            public uint HotspotY;
            public IntPtr Mask;
            public IntPtr Color;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height,
            IntPtr source, int sourceX, int sourceY, uint operation);
        [DllImport("user32.dll")]
        private static extern bool GetCursorInfo(ref CursorInfo cursor);
        [DllImport("user32.dll")]
        private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
        [DllImport("user32.dll")]
        private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height,
            uint step, IntPtr brush, uint flags);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);
    }
}
