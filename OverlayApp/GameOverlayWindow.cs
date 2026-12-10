using OverlayApp.Services;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PixelRect = System.Drawing.Rectangle;

namespace OverlayApp
{
    internal sealed class GameOverlayWindow : Window
    {
        private const int ExtendedStyle = -20;
        private const int NoActivate = 0x08000000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr handle, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr handle, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr handle, uint affinity);

        internal Canvas Surface { get; } = new() { ClipToBounds = true };
        internal IntPtr Handle { get; private set; }
        internal event Action? CancelRequested;
        private bool _allowClose;

        internal GameOverlayWindow()
        {
            Title = "VNTextMiner dialogue area";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Content = Surface;
            SourceInitialized += (_, _) =>
            {
                Handle = new WindowInteropHelper(this).Handle;
                SetWindowDisplayAffinity(Handle, 0x11);
                HwndSource.FromHwnd(Handle)?.AddHook(MouseActivation);
            };
            Closing += (_, e) =>
            {
                if (_allowClose) return;
                e.Cancel = true;
                _ = Dispatcher.BeginInvoke(() => CancelRequested?.Invoke());
            };
        }

        internal void ClosePermanently()
        {
            _allowClose = true;
            Close();
        }

        internal bool IsEditing { get; set; }

        internal void Position(PixelRect bounds)
        {
            new WindowInteropHelper(this).EnsureHandle();
            int style = GetWindowLong(Handle, ExtendedStyle);
            SetWindowLong(Handle, ExtendedStyle, IsEditing ? style & ~NoActivate : style | NoActivate);
            WindowFactory.PositionTopmost(Handle, bounds);
            if (!IsVisible) Show();
            WindowFactory.PositionTopmost(Handle, bounds);
        }

        private IntPtr MouseActivation(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != 0x0021 || IsEditing) return IntPtr.Zero;
            handled = true;
            return new IntPtr(3);
        }
    }
}
