using OverlayApp.Models;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;

namespace OverlayApp
{
    public partial class ShortcutDialog : Window
    {
        private readonly Func<HotkeyBinding, HotkeyBinding, HotkeyBinding, string?> _save;
        private HotkeyBinding _toggle;
        private HotkeyBinding _redraw;
        private HotkeyBinding _freeze;
        private int _recording;

        public ShortcutDialog(HotkeyBinding toggle, HotkeyBinding redraw, HotkeyBinding freeze,
            Func<HotkeyBinding, HotkeyBinding, HotkeyBinding, string?> save, string? warning = null)
        {
            _toggle = toggle;
            _redraw = redraw;
            _freeze = freeze;
            _save = save;
            InitializeComponent();
            UpdateKeys();
            if (warning != null) Hint.Text = warning;
        }

        internal static string Describe(HotkeyBinding binding)
        {
            var parts = new List<string>();
            if ((binding.Modifiers & 2) != 0) parts.Add("Ctrl");
            if ((binding.Modifiers & 1) != 0) parts.Add("Alt");
            if ((binding.Modifiers & 4) != 0) parts.Add("Shift");
            parts.Add(KeyInterop.KeyFromVirtualKey((int)binding.Key).ToString());
            return string.Join("+", parts);
        }

        private void Toggle_Click(object sender, RoutedEventArgs e) => StartRecording(1);
        private void Redraw_Click(object sender, RoutedEventArgs e) => StartRecording(2);
        private void Freeze_Click(object sender, RoutedEventArgs e) => StartRecording(3);

        private void StartRecording(int slot)
        {
            _recording = slot;
            UpdateKeys();
            Hint.Text = "Press Ctrl, Alt, or Shift with a letter, number, or function key. Esc cancels recording.";
        }

        private void UpdateKeys()
        {
            ToggleKey.Content = _recording == 1 ? "Press shortcut…" : Describe(_toggle);
            RedrawKey.Content = _recording == 2 ? "Press shortcut…" : Describe(_redraw);
            FreezeKey.Content = _recording == 3 ? "Press shortcut…" : Describe(_freeze);
        }

        private void RecordKey(object sender, KeyEventArgs e)
        {
            if (_recording == 0) return;
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape)
            {
                _recording = 0;
                UpdateKeys();
                Hint.Text = "Recording cancelled.";
                return;
            }
            if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift) return;
            var mods = Keyboard.Modifiers;
            uint modifiers = (uint)(mods & (ModifierKeys.Alt | ModifierKeys.Control | ModifierKeys.Shift));
            bool supported = key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.F1 and <= Key.F24;
            if (!supported || modifiers == 0 || (mods & ModifierKeys.Windows) != 0)
            {
                Hint.Text = "Choose a letter, number, or function key with Ctrl, Alt, or Shift.";
                return;
            }
            var binding = new HotkeyBinding(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
            if (_recording == 1) _toggle = binding;
            else if (_recording == 2) _redraw = binding;
            else _freeze = binding;
            _recording = 0;
            UpdateKeys();
            Hint.Text = "Save to apply your shortcuts.";
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_recording != 0) return;
            string? error = _save(_toggle, _redraw, _freeze);
            if (error == null) DialogResult = true;
            else Hint.Text = error;
        }
    }
}
