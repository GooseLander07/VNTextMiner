using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning; // Needed
using System.Text;

namespace OverlayApp.Services
{
    public class WindowInfo
    {
        public IntPtr Handle { get; set; }
        public string Title { get; set; } = "";
        public string ProcessName { get; set; } = "";
        public string ExecutablePath { get; set; } = "";
        public override string ToString() => Title;
    }

    [SupportedOSPlatform("windows")] // <--- FIXES PLATFORM WARNINGS
    public static class WindowFactory
    {
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll", EntryPoint = "IsWindow")] internal static extern bool IsOpen(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        public static List<WindowInfo> GetOpenWindows()
        {
            var list = new List<WindowInfo>();
            EnumWindows((hWnd, lParam) =>
            {
                if (IsWindowVisible(hWnd) && GetWindowTextLength(hWnd) > 0)
                {
                    StringBuilder sb = new StringBuilder(256);
                    GetWindowText(hWnd, sb, 256);
                    string title = sb.ToString();

                    if (!string.IsNullOrWhiteSpace(title) && title != "Program Manager")
                    {
                        GetWindowThreadProcessId(hWnd, out uint pid);
                        if (pid == Environment.ProcessId || pid == 0) return true;
                        try
                        {
                            using var process = Process.GetProcessById((int)pid);
                            string name = process.ProcessName;
                            string path = "";
                            try { path = process.MainModule?.FileName ?? ""; }
                            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                            list.Add(new WindowInfo { Handle = hWnd, Title = title, ProcessName = name, ExecutablePath = path });
                        }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    }
                }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static Rectangle GetClientBounds(IntPtr handle)
        {
            if (handle == IntPtr.Zero || IsIconic(handle) || !IsWindowVisible(handle) ||
                !GetClientRect(handle, out var rect)) return Rectangle.Empty;
            var origin = new POINT();
            return ClientToScreen(handle, ref origin)
                ? new Rectangle(origin.X, origin.Y, rect.Right, rect.Bottom)
                : Rectangle.Empty;
        }

        public static Bitmap? CaptureWindow(IntPtr handle) => Capture(GetClientBounds(handle));

        internal static Rectangle GetWindowBounds(IntPtr handle) =>
            GetWindowRect(handle, out var rect) ? Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom) : Rectangle.Empty;

        internal static Point CursorPosition() =>
            GetCursorPos(out var point) ? new Point(point.X, point.Y) : Point.Empty;

        internal static void PositionTopmost(IntPtr handle, Rectangle bounds) =>
            SetWindowPos(handle, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010);

        public static Bitmap? Capture(Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;
            Bitmap? bitmap = null;
            try
            {
                bitmap = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                using var graphics = Graphics.FromImage(bitmap);
                graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
                return bitmap;
            }
            catch
            {
                bitmap?.Dispose();
                return null;
            }
        }
    }
}
