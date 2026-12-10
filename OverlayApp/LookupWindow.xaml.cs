using OverlayApp.Models;
using OverlayApp.Services;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PixelPoint = System.Drawing.Point;
using PixelRect = System.Drawing.Rectangle;

namespace OverlayApp
{
    public partial class LookupWindow : Window
    {
        private readonly MouseHook _mouseCallback;
        private IntPtr _mouseHook;
        private IntPtr _handle;
        private int _presentation;
        private string _context = "";
        private bool _dismissing;
        private bool _allowClose;

        internal event Action<Button>? MineRequested;
        internal event Action<DictionaryEntry>? RetryAnkiRequested;
        internal event Action<DictionaryEntry, Token>? SubWordRequested;
        internal event Action? Dismissed;
        internal bool IsGameLookup { get; private set; }
        internal IntPtr ActiveHandle => IsVisible ? _handle : IntPtr.Zero;

        private delegate IntPtr MouseHook(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int id, MouseHook callback, IntPtr module, uint threadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

        public LookupWindow()
        {
            _mouseCallback = ObserveMouse;
            InitializeComponent();
            ApplyAppearance();
            Deactivated += (_, _) => Dismiss();
            Closing += (_, e) =>
            {
                if (_allowClose) return;
                e.Cancel = true;
                _ = Dispatcher.BeginInvoke(Dismiss);
            };
            Closed += (_, _) => StopWatching();
        }

        internal void ClosePermanently()
        {
            _allowClose = true;
            Close();
        }

        internal void Present(string context, string message, IReadOnlyList<DictionaryEntry> entries, PixelPoint anchor,
            bool inGame, bool keepPosition = false)
        {
            ++_presentation;
            IsGameLookup = inGame;
            ApplyAppearance();
            SetResults(context, message, entries);
            if (!keepPosition || !IsVisible)
            {
                var layout = (FrameworkElement)Content;
                layout.Measure(new Size(Width, 680));
                Height = Math.Clamp(layout.DesiredSize.Height + 16, entries.Count == 0 ? 145 : 400, 680);
            }

            if (!IsVisible)
            {
                Opacity = 0;
                _handle = new WindowInteropHelper(this).EnsureHandle();
                Show();
                Position(anchor);
                Opacity = 1;
                StartWatching();
            }
            else if (!keepPosition) Position(anchor);
        }

        private void SetResults(string context, string message, IReadOnlyList<DictionaryEntry> entries)
        {
            var config = ConfigService.Current;
            _context = context;
            ContextPanel.IsExpanded = false;
            ContextPanel.Visibility = entries.Count > 0 && config.ShowLookupContext && !string.IsNullOrWhiteSpace(context)
                ? Visibility.Visible : Visibility.Collapsed;
            EmptyResult.Text = message;
            EmptyResult.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var color = (Brush)Resources["PopupInk"];
            double fontSize = Math.Clamp(config.LookupFontSize, 12, 24);
            foreach (var entry in entries)
                entry.DefinitionDocument = JitendexParser.ParseToFlowDocument(entry.RawDefinition, null, color,
                    fontSize, config.ShowExamples);
            ShowContext(entries.Count > 0 ? entries[0].Context : null);
            ResultEntries.ItemsSource = entries;
            ResultCount.Text = entries.Count switch
            {
                0 => "",
                1 => "1 result",
                _ => $"{entries.Count} results"
            };
            ResultScroll.ScrollToTop();
        }

        private void Position(PixelPoint anchor)
        {
            var work = System.Windows.Forms.Screen.FromPoint(anchor).WorkingArea;
            // Move to the destination monitor first so WPF can update its per-monitor DPI.
            var current = WindowFactory.GetWindowBounds(_handle);
            if (!System.Windows.Forms.Screen.FromRectangle(current).WorkingArea.Equals(work))
                WindowFactory.PositionTopmost(_handle, new PixelRect(anchor.X, anchor.Y, Math.Max(1, current.Width), Math.Max(1, current.Height)));

            var dpi = VisualTreeHelper.GetDpi(this);
            int width = Math.Min(work.Width - 12, (int)Math.Ceiling(Width * dpi.DpiScaleX));
            int height = Math.Min(work.Height - 12, (int)Math.Ceiling(Height * dpi.DpiScaleY));
            int left = anchor.X + 12;
            int top = anchor.Y + 16;
            if (left + width > work.Right) left = anchor.X - width - 10;
            if (top + height > work.Bottom) top = anchor.Y - height - 10;
            left = Math.Clamp(left, work.Left + 6, work.Right - width - 6);
            top = Math.Clamp(top, work.Top + 6, work.Bottom - height - 6);
            WindowFactory.PositionTopmost(_handle, new PixelRect(left, top, width, height));
        }

        private void ApplyAppearance()
        {
            bool light = ConfigService.Current.LightLookup;
            Width = Math.Clamp(ConfigService.Current.LookupWidth, 540, 880);
            SetBrush("PopupPaper", light ? "#FFFAFCFF" : "#FF172030");
            SetBrush("PopupPanel", light ? "#FFE9EFF8" : "#FF253348");
            SetBrush("PopupBorder", light ? "#FFC8D4E6" : "#FF405474");
            SetBrush("PopupInk", light ? "#FF192A43" : "#FFF2F6FC");
            SetBrush("PopupMuted", light ? "#FF47607F" : "#FFB6C7E1");
            SetBrush("PopupAccent", light ? "#FF174F9E" : "#FF9FC8FF");
            SetBrush("PopupKnown", light ? "#FF216442" : "#FF8DE0AE");
            SetBrush("PopupAction", light ? "#FFDBE9FF" : "#FFC0D8FF");
            SetBrush("PopupActionInk", "#FF173868");
        }

        private void SetBrush(string name, string value) =>
            Resources[name] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));

        private void ShowContext(MiningContext? match)
        {
            ContextText.Inlines.Clear();
            if (match == null || match.Sentence.Text != _context || match.Start < 0 ||
                match.Length < 1 || match.Start + match.Length > _context.Length)
            {
                ContextText.Inlines.Add(new Run(_context));
                return;
            }
            int end = match.Start + match.Length;
            ContextText.Inlines.Add(new Run(_context[..match.Start]));
            ContextText.Inlines.Add(new Bold(new Run(_context[match.Start..end]))
                { Foreground = (Brush)Resources["PopupAccent"] });
            ContextText.Inlines.Add(new Run(_context[end..]));
        }

        internal void Dismiss()
        {
            if (!IsVisible || _dismissing) return;
            _dismissing = true;
            ++_presentation;
            StopWatching();
            Hide();
            IsGameLookup = false;
            ResultEntries.ItemsSource = null;
            _dismissing = false;
            Dismissed?.Invoke();
        }

        private void StartWatching()
        {
            if (_mouseHook == IntPtr.Zero)
                _mouseHook = SetWindowsHookEx(14, _mouseCallback, GetModuleHandle(null), 0);
        }

        private void StopWatching()
        {
            if (_mouseHook == IntPtr.Zero) return;
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        private IntPtr ObserveMouse(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0 && message.ToInt32() is 0x0201 or 0x0204 or 0x0207 or 0x020B)
            {
                // The input stays with its original destination, including the game.
                var point = new PixelPoint(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
                if (!WindowFactory.GetWindowBounds(_handle).Contains(point))
                {
                    int version = _presentation;
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                    {
                        if (version == _presentation) Dismiss();
                    });
                }
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Dismiss();

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button) MineRequested?.Invoke(button);
        }

        private void RetryAnki_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: DictionaryEntry entry })
                RetryAnkiRequested?.Invoke(entry);
        }

        private void SubWord_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: Token token, Tag: DictionaryEntry entry })
                SubWordRequested?.Invoke(entry, token);
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { Dismiss(); e.Handled = true; }
        }

        private void ResultScroll_Wheel(object sender, MouseWheelEventArgs e)
        {
            ResultScroll.ScrollToVerticalOffset(ResultScroll.VerticalOffset - e.Delta / 2.5);
            e.Handled = true;
        }
    }
}
