using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class GestureTrail : IDisposable
{
    private readonly List<Point> points = new List<Point>();
    private readonly Timer timer = new Timer { Interval = 20 };
    private readonly TrailWindow overlay = new TrailWindow();
    private Settings settings;
    private IntPtr target;
    private bool dirty;
    private bool recognized;

    internal GestureTrail()
    {
        timer.Tick += Draw;
    }

    internal void Begin(Native.Point origin, IntPtr window, Settings config)
    {
        End();
        if (!config.DrawTrail) return;
        settings = config;
        target = window;
        points.Add(new Point(origin.X, origin.Y));
    }

    internal void Add(Native.Point next, bool hasDirection, bool valid)
    {
        if (settings == null) return;
        var point = new Point(next.X, next.Y);
        if (points[points.Count - 1] != point || recognized != valid)
        {
            if (points.Count == 2048) points.RemoveRange(0, 512);
            if (points[points.Count - 1] != point) points.Add(point);
            recognized = valid;
            dirty = true;
        }
        if (hasDirection && !timer.Enabled) timer.Start();
    }

    private void Draw(object sender, EventArgs args)
    {
        if (Native.GetForegroundWindow() != target)
        {
            End();
            return;
        }
        if (!dirty) return;
        dirty = false;
        // Leave the last displayed frame in place if this one cannot be drawn.
        try
        {
            Point origin;
            using (Bitmap frame = DrawPath(points, settings.TrailWidth,
                recognized ? settings.ValidTrailColor : settings.InvalidTrailColor, out origin))
            {
                if (frame != null) overlay.Present(frame, origin);
            }
        }
        catch (ExternalException) { }
        catch (OutOfMemoryException) { }
    }

    internal static Bitmap DrawPath(List<Point> points, int width, Color color, out Point origin)
    {
        origin = Point.Empty;
        if (points.Count < 2) return null;

        Point first = points[0];
        int left = first.X, right = first.X, top = first.Y, bottom = first.Y;
        foreach (Point point in points)
        {
            left = Math.Min(left, point.X);
            right = Math.Max(right, point.X);
            top = Math.Min(top, point.Y);
            bottom = Math.Max(bottom, point.Y);
        }

        // Limit the surface size for widely separated monitors or pointer jumps.
        int margin = width + 3;
        int frameWidth = right - left + margin * 2 + 1;
        int frameHeight = bottom - top + margin * 2 + 1;
        if ((long)frameWidth * frameHeight > 16000000) return null;
        origin = new Point(left - margin, top - margin);
        var path = new Point[points.Count];
        for (int i = 0; i < path.Length; i++)
            path[i] = new Point(points[i].X - origin.X, points[i].Y - origin.Y);

        var bitmap = new Bitmap(frameWidth, frameHeight, PixelFormat.Format32bppPArgb);
        try
        {
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (var outline = new Pen(Color.FromArgb(190, 25, 25, 25), width + 2))
            using (var stroke = new Pen(color, width))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (Pen pen in new[] { outline, stroke })
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    graphics.DrawLines(pen, path);
                }
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal void End()
    {
        if (settings == null) return;
        settings = null;
        timer.Stop();
        points.Clear();
        dirty = recognized = false;
        overlay.Hide();
    }

    public void Dispose()
    {
        End();
        timer.Dispose();
        overlay.DestroyHandle();
    }
}

internal sealed class TrailWindow : NativeWindow
{
    private const int Popup = unchecked((int)0x80000000);
    private const int Layered = 0x80000, Transparent = 0x20, NoActivate = 0x08000000;
    private const int ToolWindow = 0x80, Topmost = 0x8;
    private bool visible;

    internal void Present(Bitmap bitmap, Point position)
    {
        if (Handle == IntPtr.Zero)
        {
            CreateHandle(new CreateParams
            {
                Caption = "Kurukuru Mouse Trail",
                Style = Popup,
                ExStyle = Layered | Transparent | NoActivate | ToolWindow | Topmost
            });
        }

        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return;
        IntPtr surface = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            surface = bitmap.GetHbitmap(Color.FromArgb(0));
            previous = SelectObject(dc, surface);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return;
            var size = bitmap.Size;
            var source = Point.Empty;
            var blend = new Blend { Opacity = 255, AlphaFormat = 1 };
            if (!UpdateLayeredWindow(Handle, IntPtr.Zero, ref position, ref size, dc,
                ref source, 0, ref blend, 2)) return;
            if (!visible)
            {
                ShowWindow(Handle, 8); // SW_SHOWNA
                visible = true;
            }
        }
        finally
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
            if (surface != IntPtr.Zero) DeleteObject(surface);
            DeleteDC(dc);
        }
    }

    internal void Hide()
    {
        if (!visible) return;
        ShowWindow(Handle, 0);
        visible = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blend { internal byte Operation, Flags, Opacity, AlphaFormat; }
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr destination,
        ref Point position, ref Size size, IntPtr sourceDc, ref Point source, uint key,
        ref Blend blend, uint flags);
}
