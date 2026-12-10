using OverlayApp.Models;
using OverlayApp.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PixelRect = System.Drawing.Rectangle;

namespace OverlayApp
{
    public partial class MainWindow
    {
        private const int ToggleGameHotkey = 1;
        private const int SelectRegionHotkey = 2;
        private const int FreezeCaptureHotkey = 3;
        private const int WmHotkey = 0x0312;
        private static readonly Brush HitBrush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        private static readonly Brush HoverBrush = new SolidColorBrush(Color.FromArgb(95, 14, 165, 233));
        private static readonly Brush[] JlptUnderlineBrushes =
        {
            Brushes.Gray, Brushes.Red, Brushes.Orange, Brushes.Yellow, Brushes.LimeGreen, Brushes.DeepSkyBlue
        };
        private readonly DispatcherTimer _gameTimer = new();
        private GameOverlayWindow? _overlay;
        private GameTextRecognizer? _gameRecognizer;
        private PixelRect _gameBounds;
        private WindowInfo? _targetGame;
        private GameProfile? _activeGameProfile;
        private IntPtr _lastProfileForeground;
        private bool _automaticGamePaused;
        private bool _gameMode;
        private bool _selectingRegion;
        private bool _ocrInProgress;
        private bool _captureFrozen;
        private bool _freezeNextCapture;
        private string? _freezeCandidate;
        private long _freezeCandidateAt;
        private int _gameRevision;
        private string? _gameFingerprint;
        private IReadOnlyList<GameLine>? _gameLines;
        private Point? _selectionStart;
        private Rectangle? _selectionBox;
        private bool _shortcutsRegistered;
        private bool _choosingShortcuts;
        private SentenceEntry? _currentOcrEntry;

        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        public IntPtr TargetGameHandle => _targetGame?.Handle ?? IntPtr.Zero;
        private Canvas GameSurface => _overlay!.Surface;

        private void InitializeGameOverlay()
        {
            _gameTimer.Tick += ScanGame;
            UpdateScanInterval();
            _gameTimer.Start();
            UpdateGameControls();
            var config = ConfigService.Current;
            if (config.ShortcutsConfigured)
                _shortcutsRegistered = RegisterShortcuts(config.ToggleOverlay, config.RedrawRegion, config.FreezeCapture) == null;

            if (!_shortcutsRegistered)
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => EditShortcuts(
                    config.ShortcutsConfigured ? "A saved shortcut is unavailable. Choose another combination." : null));
        }

        internal void UpdateScanInterval() => _gameTimer.Interval =
            TimeSpan.FromMilliseconds(Math.Clamp(ConfigService.Current.OcrIntervalMs, 180, 1000));

        internal void EditShortcuts(string? warning = null)
        {
            if (_closed || _choosingShortcuts || _windowHandle == IntPtr.Zero) return;
            _choosingShortcuts = true;
            DismissLookup();
            HideGameSurfaceForDashboard();
            // Restore the shortcuts if the dialog is dismissed without changes.
            bool wasRegistered = _shortcutsRegistered;
            UnregisterShortcuts();
            var config = ConfigService.Current;
            var dialog = new ShortcutDialog(config.ToggleOverlay, config.RedrawRegion, config.FreezeCapture, SaveShortcuts, warning) { Owner = this };
            try { dialog.ShowDialog(); }
            finally
            {
                if (!_shortcutsRegistered && wasRegistered)
                    _shortcutsRegistered = RegisterShortcuts(config.ToggleOverlay, config.RedrawRegion, config.FreezeCapture) == null;
                _choosingShortcuts = false;
                if (!_shortcutsRegistered && (_gameMode || _selectingRegion))
                    DisableGameMode(showDashboard: false);
                UpdateGameControls();
            }
        }

        private string? SaveShortcuts(HotkeyBinding toggle, HotkeyBinding redraw, HotkeyBinding freeze)
        {
            if (toggle == redraw || toggle == freeze || redraw == freeze) return "Choose different shortcuts for each action.";
            string? error = RegisterShortcuts(toggle, redraw, freeze);
            if (error != null) return error;
            _shortcutsRegistered = true;
            var config = ConfigService.Current;
            config.ToggleOverlay = toggle;
            config.RedrawRegion = redraw;
            config.FreezeCapture = freeze;
            config.ShortcutsConfigured = true;
            ConfigService.Save();
            return null;
        }

        private string? RegisterShortcuts(HotkeyBinding toggle, HotkeyBinding redraw, HotkeyBinding freeze)
        {
            if (!RegisterHotKey(_windowHandle, ToggleGameHotkey, toggle.Modifiers | 0x4000, toggle.Key))
                return ShortcutDialog.Describe(toggle) + " is unavailable. Try a different safety shortcut.";
            if (!RegisterHotKey(_windowHandle, SelectRegionHotkey, redraw.Modifiers | 0x4000, redraw.Key))
            {
                UnregisterHotKey(_windowHandle, ToggleGameHotkey);
                return ShortcutDialog.Describe(redraw) + " is unavailable. Try a different redraw shortcut.";
            }
            if (RegisterHotKey(_windowHandle, FreezeCaptureHotkey, freeze.Modifiers | 0x4000, freeze.Key)) return null;
            UnregisterHotKey(_windowHandle, ToggleGameHotkey);
            UnregisterHotKey(_windowHandle, SelectRegionHotkey);
            return ShortcutDialog.Describe(freeze) + " is unavailable. Try a different OCR freeze shortcut.";
        }

        private void UnregisterShortcuts()
        {
            UnregisterHotKey(_windowHandle, ToggleGameHotkey);
            UnregisterHotKey(_windowHandle, SelectRegionHotkey);
            UnregisterHotKey(_windowHandle, FreezeCaptureHotkey);
            _shortcutsRegistered = false;
        }

        public void SetTargetWindow(WindowInfo info)
        {
            if (_targetGame?.Handle == info.Handle) return;
            if (_selectingRegion) FinishRegionSelection(saved: false, showDashboard: false);
            var config = ConfigService.Current;
            var profile = GameProfiles.Resolve(config.GameProfiles, WindowFactory.GetOpenWindows(), info, selected: true);
            if (profile == null)
            {
                profile = new GameProfile { FreezeAfterCapture = config.FreezeAfterCapture };
                config.GameProfiles.Add(profile);
            }
            SelectGameProfile(info, profile);
        }

        private void SelectGameProfile(WindowInfo info, GameProfile profile)
        {
            var config = ConfigService.Current;
            profile.Title = info.Title;
            profile.ProcessName = info.ProcessName;
            if (info.ExecutablePath.Length > 0) profile.ExecutablePath = info.ExecutablePath;
            config.GameProcess = info.ProcessName;
            config.GameExecutablePath = profile.ExecutablePath;
            config.GameTitle = info.Title;
            config.GameRegion = profile.Region;
            config.FreezeAfterCapture = profile.FreezeAfterCapture;
            _targetGame = info;
            _activeGameProfile = profile;
            _currentOcrEntry = null;
            _lastProfileForeground = IntPtr.Zero;
            ConfigService.Save();
            ResetGameFrame();
            if (config.GameRegion == null) DisableGameMode(showDashboard: false);
            UpdateGameControls();
        }

        internal void SetGameFreezePreference(bool freeze)
        {
            ConfigService.Current.FreezeAfterCapture = freeze;
            if (_activeGameProfile != null) _activeGameProfile.FreezeAfterCapture = freeze;
            ConfigService.Save();
            UpdateCaptureMode();
        }

        internal void ResolveGameWindow()
        {
            if (WindowFactory.IsOpen(TargetGameHandle)) return;
            var config = ConfigService.Current;
            var windows = WindowFactory.GetOpenWindows();
            var candidates = windows.Where(w => config.GameExecutablePath.Length > 0
                ? StringComparer.OrdinalIgnoreCase.Equals(config.GameExecutablePath, w.ExecutablePath)
                : StringComparer.OrdinalIgnoreCase.Equals(config.GameProcess, w.ProcessName)).ToArray();
            var exact = candidates.Where(w => w.Title == config.GameTitle).ToArray();
            var selected = exact.Length == 1 ? exact[0] : candidates.Length == 1 ? candidates[0] : null;
            if (selected != null) SetTargetWindow(selected);
        }

        private void RestoreForegroundProfile(IntPtr foreground)
        {
            if (_selectingRegion || _automaticGamePaused || !_shortcutsRegistered || foreground == IntPtr.Zero ||
                foreground == _windowHandle || foreground == _lookup?.ActiveHandle || _lastProfileForeground == foreground)
                return;
            _lastProfileForeground = foreground;
            if (foreground == TargetGameHandle && ConfigService.Current.GameRegion != null)
            {
                if (!_gameMode) EnableGameMode(automatic: true);
                return;
            }
            var config = ConfigService.Current;
            if (!config.GameProfiles.Any(profile => profile.Region != null)) return;
            var windows = WindowFactory.GetOpenWindows();
            var window = windows.FirstOrDefault(item => item.Handle == foreground);
            if (window == null) return;
            var profile = GameProfiles.Resolve(config.GameProfiles, windows, window, selected: false);
            if (profile?.Region == null)
            {
                if (profile == null && config.GameProfiles.Any(item => item.Region != null &&
                    GameProfiles.SameExecutable(item, window)))
                    GameStatus.Text = "Select the game window in Settings to restore its dialogue area.";
                return;
            }
            SelectGameProfile(window, profile);
            _lastProfileForeground = foreground;
            EnableGameMode(automatic: true);
        }

        private void Play_Click(object sender, RoutedEventArgs e) => ToggleGameMode();
        private void Redraw_Click(object sender, RoutedEventArgs e) => StartRegionSelection();

        private void ToggleGameMode()
        {
            if (_selectingRegion || _gameMode)
            {
                _automaticGamePaused = true;
                DisableGameMode(showDashboard: true);
                return;
            }
            _automaticGamePaused = false;
            if (ConfigService.Current.GameRegion == null)
                StartRegionSelection();
            else
                EnableGameMode();
        }

        private void ToggleCaptureFreeze()
        {
            if (!_gameMode || _selectingRegion) return;
            var foreground = WindowFactory.GetForegroundWindow();
            if (foreground != TargetGameHandle &&
                !(_lookup?.IsGameLookup == true && foreground == _lookup.ActiveHandle)) return;

            if (_captureFrozen || _freezeNextCapture)
            {
                UpdateCaptureMode();
                return;
            }
            if (ConfigService.Current.FreezeAfterCapture && !HasClickableWords(_gameLines)) return;
            _gameRevision++;
            _captureFrozen = HasClickableWords(_gameLines);
            _freezeNextCapture = !_captureFrozen;
            _gameFingerprint = null;
            UpdateGameControls();
        }

        internal void UpdateCaptureMode()
        {
            _captureFrozen = false;
            _freezeNextCapture = false;
            _freezeCandidate = null;
            _gameRevision++;
            _gameFingerprint = null;
            bool wasInLookup = _lookup?.IsGameLookup == true;
            DismissGameLookup();
            if (wasInLookup) WindowFactory.SetForegroundWindow(TargetGameHandle);
            UpdateGameControls();
            if (_gameMode) ScanGame(null, EventArgs.Empty);
        }

        private static bool HasClickableWords(IReadOnlyList<GameLine>? lines)
        {
            if (lines == null) return false;
            foreach (var line in lines)
                for (int i = 0; i < line.WordBounds.Count; i++)
                    if (line.Sentence.Tokens[i].IsWord && line.WordBounds[i] is { Width: >= 1, Height: >= 1 })
                        return true;
            return false;
        }

        private void FreezeStableDialogue(string text, IReadOnlyList<GameLine>? lines)
        {
            if (!_freezeNextCapture && !ConfigService.Current.FreezeAfterCapture) return;
            if (!HasClickableWords(lines))
            {
                _freezeCandidate = null;
                return;
            }
            long now = Environment.TickCount64;
            if (_freezeCandidate != text)
            {
                _freezeCandidate = text;
                _freezeCandidateAt = now;
                return;
            }
            // Wait for a stable reading so typewriter effects can finish revealing the line.
            if (now - _freezeCandidateAt < 350) return;
            _captureFrozen = true;
            _freezeNextCapture = false;
            UpdateGameControls();
        }

        private bool HasGameWindow()
        {
            ResolveGameWindow();
            if (!WindowFactory.GetClientBounds(TargetGameHandle).IsEmpty) return true;
            ShowDashboard();
            MainTabs.SelectedItem = SettingsTab;
            MessageBox.Show(this, "Open the game and select its window in Settings.", "In-game lookup");
            return false;
        }

        private bool HasShortcuts()
        {
            if (!_shortcutsRegistered)
            {
                ShowDashboard();
                EditShortcuts();
            }
            return _shortcutsRegistered;
        }

        private bool EnableGameMode(bool automatic = false)
        {
            if (!HasShortcuts() || !HasGameWindow()) return false;
            try { _gameRecognizer ??= new GameTextRecognizer(); }
            catch (Exception ex)
            {
                DisableGameMode(showDashboard: true);
                MessageBox.Show(this, ex.Message, "Japanese OCR unavailable");
                return false;
            }

            _gameMode = true;
            DismissLookup();
            _gameTimer.Start();
            if (!automatic) WindowFactory.SetForegroundWindow(TargetGameHandle);
            UpdateGameControls();
            if (!automatic) ScanGame(null, EventArgs.Empty);
            return true;
        }

        public bool StartRegionSelection()
        {
            if (!HasShortcuts() || !HasGameWindow()) return false;
            if (_selectingRegion) FinishRegionSelection(saved: false, showDashboard: false);
            EnsureOverlay();
            _selectingRegion = true;
            ResetGameFrame();
            var config = ConfigService.Current;
            _overlay!.IsEditing = true;
            GameSurface.Background = new SolidColorBrush(Color.FromArgb(78, 5, 14, 29));
            GameSurface.Cursor = Cursors.Cross;
            var instructions = new StackPanel { Orientation = Orientation.Horizontal, Background = new SolidColorBrush(Color.FromRgb(23, 32, 48)) };
            instructions.Children.Add(new TextBlock
            {
                Text = "Drag around the dialogue",
                Foreground = Brushes.White,
                FontSize = 16,
                Padding = new Thickness(14, 8, 14, 8)
            });
            var cancel = new Button
            {
                Content = "Cancel",
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(0, 4, 6, 4),
                ToolTip = "Cancel (Esc or " + ShortcutDialog.Describe(config.ToggleOverlay) + ")"
            };
            cancel.Click += (_, _) => FinishRegionSelection(saved: false);
            instructions.Children.Add(cancel);
            GameSurface.Children.Add(instructions);
            WindowFactory.SetForegroundWindow(TargetGameHandle);
            PositionGameSurface(WindowFactory.GetClientBounds(TargetGameHandle));
            _overlay.Activate();
            UpdateGameControls();
            _gameTimer.Start();
            return true;
        }

        private void EnsureOverlay()
        {
            if (_overlay != null) return;
            _overlay = new GameOverlayWindow();
            _overlay.CancelRequested += () => DisableGameMode(showDashboard: true);
            GameSurface.MouseLeftButtonDown += SelectionDown;
            GameSurface.MouseMove += SelectionMove;
            GameSurface.MouseLeftButtonUp += SelectionUp;
            _overlay.PreviewKeyDown += (_, e) =>
            {
                if (!_selectingRegion || e.Key != Key.Escape) return;
                e.Handled = true;
                FinishRegionSelection(saved: false);
            };
        }

        private void FinishRegionSelection(bool saved, bool showDashboard = true)
        {
            EndSelection();
            ResetGameFrame();
            _overlay?.Hide();
            if (saved)
            {
                if (EnableGameMode()) return;
                DisableGameMode(showDashboard: true);
            }
            else
            {
                if (showDashboard) ShowDashboard();
            }
            UpdateGameControls();
        }

        private void DisableGameMode(bool showDashboard)
        {
            _gameMode = false;
            EndSelection();
            ResetGameFrame();
            _overlay?.Hide();
            UpdateGameControls();
            if (showDashboard) ShowDashboard();
        }

        private void ShowDashboard()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!IsVisible) Show();
            if (!Activate() && _windowHandle != IntPtr.Zero)
                WindowFactory.SetForegroundWindow(_windowHandle);
        }

        private void UpdateGameControls()
        {
            var config = ConfigService.Current;
            OverlayToggle.Content = _gameMode || _selectingRegion ? "Turn overlay off" : "Enable in-game lookup";
            var target = _targetGame?.Title ?? config.GameTitle;
            var area = config.GameRegion != null ? "Dialogue area saved" : "Dialogue area needed";
            string status = _selectingRegion ? "Drawing dialogue area" : _gameMode ? "Overlay on" : "Overlay off";
            if (_captureFrozen) status = "OCR frozen";
            else if (_automaticGamePaused && !_gameMode) status = "Overlay paused";
            else if (_freezeNextCapture || _gameMode && config.FreezeAfterCapture) status = "Waiting for dialogue to freeze";
            GameStatus.Text = string.IsNullOrEmpty(target) ? status + " · Select a game in Settings" : status + " · " + target + " · " + area;
            _settingsPanel?.UpdateShortcuts();
            _settingsPanel?.UpdateGameProfile();
        }

        private void EndSelection()
        {
            _selectingRegion = false;
            _selectionStart = null;
            _selectionBox = null;
            if (_overlay == null) return;
            _overlay.IsEditing = false;
            GameSurface.ReleaseMouseCapture();
            GameSurface.Background = null;
            GameSurface.Cursor = null;
        }

        private void SelectionDown(object sender, MouseButtonEventArgs e)
        {
            if (!_selectingRegion) return;
            _selectionStart = e.GetPosition(GameSurface);
            GameSurface.CaptureMouse();
            _selectionBox = new Rectangle { Stroke = Brushes.DeepSkyBlue, StrokeThickness = 2, IsHitTestVisible = false };
            GameSurface.Children.Add(_selectionBox);
            e.Handled = true;
        }

        private Rect SelectedBounds(MouseEventArgs e)
        {
            var pt = e.GetPosition(GameSurface);
            return new Rect(_selectionStart!.Value, new Point(Math.Clamp(pt.X, 0, GameSurface.ActualWidth),
                Math.Clamp(pt.Y, 0, GameSurface.ActualHeight)));
        }

        private void SelectionMove(object sender, MouseEventArgs e)
        {
            if (_selectionStart == null || _selectionBox == null) return;
            Place(_selectionBox, SelectedBounds(e));
        }

        private void SelectionUp(object sender, MouseButtonEventArgs e)
        {
            if (_selectionStart == null || _selectionBox == null) return;
            var selection = SelectedBounds(e);
            GameSurface.ReleaseMouseCapture();
            _selectionStart = null;
            GameSurface.Children.Remove(_selectionBox);
            _selectionBox = null;
            e.Handled = true;
            if (selection.Width < 20 || selection.Height < 12) return;

            ConfigService.Current.GameRegion = new DialogueRegion(
                selection.X / GameSurface.ActualWidth, selection.Y / GameSurface.ActualHeight,
                selection.Width / GameSurface.ActualWidth, selection.Height / GameSurface.ActualHeight);
            if (_activeGameProfile != null) _activeGameProfile.Region = ConfigService.Current.GameRegion;
            _automaticGamePaused = false;
            ConfigService.Save();
            FinishRegionSelection(saved: true);
        }

        private static void Place(FrameworkElement element, Rect bounds)
        {
            Canvas.SetLeft(element, bounds.Left);
            Canvas.SetTop(element, bounds.Top);
            element.Width = bounds.Width;
            element.Height = bounds.Height;
        }


        private void PositionGameSurface(PixelRect bounds)
        {
            if (bounds.Width < 1 || bounds.Height < 1) return;
            EnsureOverlay();
            _gameBounds = bounds;
            _overlay!.Position(bounds);
        }

        private void ResetGameFrame()
        {
            _gameRevision++;
            _gameBounds = PixelRect.Empty;
            _gameFingerprint = null;
            _gameLines = null;
            bool wasFrozen = _captureFrozen || _freezeNextCapture;
            _captureFrozen = false;
            _freezeNextCapture = false;
            _freezeCandidate = null;
            _overlay?.Surface.Children.Clear();
            if (wasFrozen) UpdateGameControls();
            DismissGameLookup();
        }

        private void DismissGameLookup()
        {
            if (_gameLookupPending || _lookup?.IsGameLookup == true)
            {
                _lookupVersion++;
                _lookupInProgress = false;
                _gameLookupPending = false;
                DismissLookup();
            }
        }

        private async void ScanGame(object? sender, EventArgs e)
        {
            if (_choosingShortcuts) return;
            var foreground = WindowFactory.GetForegroundWindow();
            RestoreForegroundProfile(foreground);
            if (!_gameMode && !_selectingRegion) return;
            var client = WindowFactory.GetClientBounds(TargetGameHandle);
            bool focused = foreground != IntPtr.Zero && (foreground == TargetGameHandle ||
                (_selectingRegion && foreground == _overlay?.Handle) ||
                (_lookup?.IsGameLookup == true && foreground == _lookup.ActiveHandle));
            if (!WindowFactory.IsOpen(TargetGameHandle))
            {
                DisableGameMode(showDashboard: false);
                GameStatus.Text = "Game window closed";
                return;
            }
            if (client.IsEmpty || !focused)
            {
                if (_selectingRegion)
                    FinishRegionSelection(saved: false, showDashboard: false);
                else if (_overlay?.IsVisible == true || !_captureFrozen && !_gameBounds.IsEmpty)
                {
                    if (_captureFrozen) DismissGameLookup();
                    else ResetGameFrame();
                    _overlay?.Hide();
                }
                return;
            }

            if (_selectingRegion)
            {
                if (client != _gameBounds) PositionGameSurface(client);
                return;
            }

            var region = ConfigService.Current.GameRegion;
            if (region == null) return;
            var bounds = PixelRect.Intersect(client, new PixelRect(
                client.X + (int)(client.Width * region.X), client.Y + (int)(client.Height * region.Y),
                (int)(client.Width * region.Width), (int)(client.Height * region.Height)));
            var visibleGame = PixelRect.Intersect(client, System.Windows.Forms.SystemInformation.VirtualScreen);
            bounds = PixelRect.Intersect(bounds, visibleGame);
            if (bounds.Width < 1 || bounds.Height < 1)
            {
                ResetGameFrame();
                _overlay?.Hide();
                return;
            }
            if (_gameBounds != bounds)
            {
                if (!_captureFrozen || _gameBounds.Size != bounds.Size) ResetGameFrame();
                PositionGameSurface(bounds);
                if (_captureFrozen) RefreshGameWords();
            }
            else if (_overlay?.IsVisible != true)
            {
                PositionGameSurface(bounds);
                RefreshGameWords();
            }
            if (_captureFrozen) return;
            if (_ocrInProgress || _gameLookupPending || _gameRecognizer == null) return;
            if (_lookup?.IsVisible == true && WindowFactory.GetWindowBounds(_lookup.ActiveHandle).IntersectsWith(bounds)) return;

            int revision = _gameRevision;
            string? fingerprint = _gameFingerprint;
            string? previousText = _currentOcrEntry?.Text;
            var recognizer = _gameRecognizer;
            var analyzer = _analyzer;
            var lookup = _japaneseLookup;
            bool watchForNewDialogue = !_freezeNextCapture && !ConfigService.Current.FreezeAfterCapture;
            _ocrInProgress = true;
            try
            {
                var frame = await Task.Run(async () =>
                {
                    var recognized = await recognizer.ReadAsync(bounds, visibleGame, fingerprint, previousText, analyzer, lookup,
                        watchForNewDialogue);
                    if (lookup != null && recognized?.Lines != null)
                        foreach (var line in recognized.Lines) lookup.RateTokens(line.Sentence);
                    return recognized;
                });
                if (revision != _gameRevision) return;
                if (frame == null)
                {
                    _freezeCandidate = null;
                    _gameFingerprint = null;
                    _gameLines = null;
                    GameSurface.Children.Clear();
                    return;
                }
                _gameFingerprint = frame.Fingerprint;
                if (frame.Lines == null)
                {
                    if (_freezeCandidate != null) FreezeStableDialogue(_freezeCandidate, _gameLines);
                    return;
                }
                SaveOcrFrame(frame);
                FreezeStableDialogue(frame.Text, frame.Lines);
                if (SameGameText(frame.Lines)) return;
                RecordGameSeen(frame.Lines);
                _gameLines = frame.Lines;
                RenderGameWords(frame.Lines);
            }
            catch (Exception ex)
            {
                if (revision != _gameRevision) return;
                DisableGameMode(showDashboard: false);
                GameStatus.Text = "OCR stopped. " + ex.Message;
            }
            finally
            {
                _ocrInProgress = false;
                if (_closed) _gameRecognizer?.Dispose();
            }
        }

        internal void RefreshGameWords()
        {
            if (_overlay?.IsVisible == true && !_selectingRegion && _gameLines != null)
                RenderGameWords(_gameLines);
        }

        private bool SameGameText(IReadOnlyList<GameLine> lines)
        {
            if (_gameLines == null || _gameLines.Count != lines.Count) return false;
            for (int i = 0; i < lines.Count; i++)
            {
                if (_gameLines[i].Sentence.Text != lines[i].Sentence.Text ||
                    _gameLines[i].IsVertical != lines[i].IsVertical ||
                    Math.Abs(_gameLines[i].RuleEdge - lines[i].RuleEdge) > 2 ||
                    !SameWordBounds(_gameLines[i].WordBounds, lines[i].WordBounds) ||
                    !_gameLines[i].Sentence.Tokens.Select(token => (token.Start, token.Surface, token.JlptLevel, token.KatakanaRun))
                        .SequenceEqual(lines[i].Sentence.Tokens.Select(token => (token.Start, token.Surface, token.JlptLevel, token.KatakanaRun)))) return false;
            }
            return true;
        }

        private static bool SameWordBounds(IReadOnlyList<Rect> current, IReadOnlyList<Rect> next)
        {
            if (current.Count != next.Count) return false;
            const double tolerance = 2;
            for (int i = 0; i < current.Count; i++)
            {
                var a = current[i];
                var b = next[i];
                if (a == b) continue;
                if (a.IsEmpty || b.IsEmpty || Math.Abs(a.Left - b.Left) > tolerance ||
                    Math.Abs(a.Top - b.Top) > tolerance || Math.Abs(a.Right - b.Right) > tolerance ||
                    Math.Abs(a.Bottom - b.Bottom) > tolerance) return false;
            }
            return true;
        }

        private void RecordGameSeen(IReadOnlyList<GameLine> lines)
        {
            var previous = (_gameLines ?? Array.Empty<GameLine>()).Select(x => x.Sentence)
                .ToLookup(s => s.Text, StringComparer.Ordinal);
            var newLines = new List<SentenceEntry>();
            foreach (var line in lines)
            {
                var sentence = line.Sentence;
                var old = previous[sentence.Text].FirstOrDefault(s => s.Tokens.Count == sentence.Tokens.Count);
                if (old == null)
                    newLines.Add(sentence);
                else
                    for (int i = 0; i < sentence.Tokens.Count; i++) sentence.Tokens[i].WasSeen = old.Tokens[i].WasSeen;
            }
            RecordSeen(newLines);
        }

        private void RenderGameWords(IReadOnlyList<GameLine> lines)
        {
            GameSurface.Children.Clear();
            var fromPixels = (PresentationSource.FromVisual(_overlay!)?.CompositionTarget?.TransformFromDevice) ?? Matrix.Identity;
            bool always = ConfigService.Current.AlwaysUnderlineJlpt;
            bool onHover = ConfigService.Current.UnderlineHover;
            foreach (var line in lines)
            {
                for (int i = 0; i < line.WordBounds.Count; i++)
                {
                    var pixels = line.WordBounds[i];
                    if (!line.Sentence.Tokens[i].IsWord || pixels.IsEmpty || pixels.Width < 1 || pixels.Height < 1) continue;
                    var hit = new Border { Background = HitBrush, Cursor = Cursors.Hand, CornerRadius = new CornerRadius(2) };
                    var level = line.Sentence.Tokens[i].JlptLevel;
                    var hitBounds = new Rect(fromPixels.Transform(pixels.TopLeft), fromPixels.Transform(pixels.BottomRight));
                    Place(hit, hitBounds);
                    Rectangle? underline = null;
                    if (always || onHover)
                    {
                        double edge = line.RuleEdge + line.RuleGap;
                        var origin = fromPixels.Transform(line.IsVertical
                            ? new Point(edge, pixels.Top) : new Point(pixels.Left, edge));
                        var rule = new Rect(origin, line.IsVertical
                            ? new Size(2, hitBounds.Height) : new Size(hitBounds.Width, 2));
                        underline = new Rectangle
                        {
                            Fill = JlptUnderlineBrushes[level is >= 1 and <= 5 ? level : 0],
                            IsHitTestVisible = false,
                            Visibility = always ? Visibility.Visible : Visibility.Collapsed
                        };
                        Place(underline, rule);
                        GameSurface.Children.Add(underline);
                    }
                    int index = i;
                    hit.MouseEnter += (_, _) =>
                    {
                        if (always || underline == null)
                            hit.Background = HoverBrush;
                        else
                            underline.Visibility = Visibility.Visible;
                    };
                    hit.MouseLeave += (_, _) =>
                    {
                        if (!always && underline != null) underline.Visibility = Visibility.Collapsed;
                        hit.Background = HitBrush;
                    };
                    hit.MouseLeftButtonDown += (_, e) =>
                    {
                        hit.CaptureMouse();
                        e.Handled = true;
                    };
                    hit.MouseLeftButtonUp += async (sender, e) =>
                    {
                        e.Handled = true;
                        if (!hit.IsMouseCaptured) return;
                        hit.ReleaseMouseCapture();
                        if (hit.IsMouseOver && !_lookupInProgress)
                            await LookupCapturedWordAsync(lines, line, index);
                    };
                    GameSurface.Children.Add(hit);
                }
            }
        }

        private Task LookupCapturedWordAsync(IReadOnlyList<GameLine> lines, GameLine selectedLine, int localIndex)
        {
            if (_currentOcrEntry is not { } capture) return Task.CompletedTask;
            var tokens = new System.Collections.ObjectModel.ObservableCollection<Token>();
            int offset = 0;
            int index = localIndex;
            foreach (var line in lines)
            {
                if (ReferenceEquals(line, selectedLine)) index += tokens.Count;
                foreach (var token in line.Sentence.Tokens)
                {
                    tokens.Add(new Token
                    {
                        Surface = token.Surface, OriginalForm = token.OriginalForm, Reading = token.Reading,
                        PartOfSpeech = token.PartOfSpeech, IsWord = token.IsWord, Start = token.Start + offset,
                        JlptLevel = token.JlptLevel, WasSeen = token.WasSeen, Inflection = token.Inflection,
                        DictionaryFallback = token.DictionaryFallback, MayBePotential = token.MayBePotential,
                        KatakanaRun = token.KatakanaRun
                    });
                }
                offset += line.Sentence.Text.Length + 1;
            }
            var sentence = new SentenceEntry
            {
                Text = capture.Text, Tokens = tokens, Source = capture.Source, CapturedAt = capture.CapturedAt,
                Screenshot = capture.Screenshot, ScreenshotPath = capture.ScreenshotPath
            };
            return LookupWordAsync(sentence, index, inGame: true);
        }
    }
}
