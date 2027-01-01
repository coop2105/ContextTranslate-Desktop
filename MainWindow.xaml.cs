using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;

namespace ContextTranslateDesktop
{
    public partial class MainWindow : Window
    {
        private const int HOTKEY_ID = 9000;
        private const int OCR_HOTKEY_ID = 9001;
        private const uint MOD_ALT = 0x0001;    
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const int WM_HOTKEY = 0x0312;
        private const string CURRENT_APP_VERSION = "1.1.0";
        private const string LATEST_RELEASE_API = "https://api.github.com/repos/coop2105/ContextTranslate-Desktop/releases/latest";
        private const string RELEASES_PAGE_URL = "https://github.com/coop2105/ContextTranslate-Desktop/releases/latest";
        private bool _updateCheckedOnStartup;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const byte VK_CONTROL = 0x11;
        private const byte VK_LCONTROL = 0xA2;
        private const byte VK_RCONTROL = 0xA3;
        private const byte VK_MENU = 0x12;
        private const byte VK_LMENU = 0xA4;
        private const byte VK_RMENU = 0xA5;
        private const byte VK_SHIFT = 0x10;
        private const byte VK_LSHIFT = 0xA0;
        private const byte VK_RSHIFT = 0xA1;
        private const byte VK_LWIN = 0x5B;
        private const byte VK_RWIN = 0x5C;
        private const byte VK_C = 0x43;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        private static void KeyDown(byte vk)
        {
            byte scan = (byte)MapVirtualKey(vk, 0);
            keybd_event(vk, scan, 0, UIntPtr.Zero);
        }

        private static void KeyUp(byte vk)
        {
            byte scan = (byte)MapVirtualKey(vk, 0);
            keybd_event(vk, scan, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static async Task WaitModifiersReleasedAsync(int maxWaitMs = 800)
        {
            int elapsed = 0;
            while (elapsed < maxWaitMs)
            {
                bool anyDown = IsKeyDown(VK_MENU) || IsKeyDown(VK_LMENU) || IsKeyDown(VK_RMENU) ||
                               IsKeyDown(VK_CONTROL) || IsKeyDown(VK_LCONTROL) || IsKeyDown(VK_RCONTROL) ||
                               IsKeyDown(VK_SHIFT) || IsKeyDown(VK_LSHIFT) || IsKeyDown(VK_RSHIFT) ||
                               IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN);
                if (!anyDown) break;
                await Task.Delay(20);
                elapsed += 20;
            }
        }

        private static void ForceReleaseModifiers()
        {
            KeyUp(VK_LMENU);
            KeyUp(VK_RMENU);
            KeyUp(VK_MENU);
            KeyUp(VK_LSHIFT);
            KeyUp(VK_RSHIFT);
            KeyUp(VK_SHIFT);
            KeyUp(VK_LWIN);
            KeyUp(VK_RWIN);
            KeyUp(VK_LCONTROL);
            KeyUp(VK_RCONTROL);
            KeyUp(VK_CONTROL);
        }

        private static void SendCtrlC()
        {
            ForceReleaseModifiers();
            Thread.Sleep(40); // Chờ Windows/Chrome nhả hẳn phím Alt trước khi gửi Ctrl+C

            KeyDown(VK_LCONTROL);
            Thread.Sleep(25);
            KeyDown(VK_C);
            Thread.Sleep(35);
            KeyUp(VK_C);
            Thread.Sleep(25);
            KeyUp(VK_LCONTROL);
        }

        private readonly ContextStore _store = new();
        private readonly DoubleCopyHook _doubleCopyHook = new(450);
        private readonly AiTranslator _translator;
        private readonly PopupWindow _popup;
        private readonly DispatcherTimer _autoTranslateTimer;
        private NotifyIcon? _trayIcon;
        private bool _hotkeyRegistered;
        private bool _ocrHotkeyRegistered;
        private bool _isOcrActive;
        private bool _forceExit;
        private bool _loadingLangs;
        private bool _loadingUi;
        private bool _suppressAutoTranslate;
        private int _hotkeyRequestId;
        private int _mainRequestId;
        private string _mainLastSource = "";
        private string _mainLastTranslated = "";
        private List<string> _mainLastSynonyms = new();

        public MainWindow() : this(false) { }

        public MainWindow(bool startInBackground)
        {
            InitializeComponent();
            _translator = new AiTranslator(_store);
            _translator.OnActiveModelChanged += model =>
            {
                Dispatcher.Invoke(() => UpdateTrayTooltip(model));
            };

            _autoTranslateTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(600)
            };
            _autoTranslateTimer.Tick += async (_, _) =>
            {
                _autoTranslateTimer.Stop();
                if (!string.IsNullOrWhiteSpace(MainSourceBox.Text))
                    await TranslateFromDashboardAsync();
            };

            _popup = new PopupWindow(_store);
            _popup.OnOpenSettingsRequested += OpenSettings;
            _popup.OnOpenMainRequested += BringMainToFront;

            SetupTrayIcon();

            _doubleCopyHook.OnDoubleCopy += () =>
            {
                Dispatcher.BeginInvoke(new Action(async () => await HandleDoubleCopyAsync()));
            };
            _doubleCopyHook.Start();
            LoadLanguageCombos();
            ApplyVisualSettings();

            Closing += MainWindow_Closing;
            Closed += (_, _) =>
            {
                _autoTranslateTimer.Stop();
                _doubleCopyHook.Dispose();
                UnregisterCurrentHotkey();
                _popup.Close();
                _trayIcon?.Dispose();
                _translator.Dispose();
            };

            if (!startInBackground)
            {
                Loaded += MainWindow_FirstRunGuide;
            }

            if (startInBackground) Hide();
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_forceExit) return;

            string action = _store.Settings.CloseAction;
            if (action == "background")
            {
                e.Cancel = true;
                Hide();
                return;
            }
            if (action == "quit")
            {
                _forceExit = true;
                return;
            }

            var dlg = new CloseConfirmDialog { Owner = this };
            bool? res = dlg.ShowDialog();
            if (res == true)
            {
                if (dlg.RememberChoice)
                {
                    _store.Settings.CloseAction = dlg.RunInBackground ? "background" : "quit";
                    _store.SaveSettings();
                }

                if (dlg.RunInBackground)
                {
                    e.Cancel = true;
                    Hide();
                }
                else
                {
                    _forceExit = true;
                    System.Windows.Application.Current.Shutdown();
                }
            }
            else
            {
                e.Cancel = true;
            }
        }

        public void EnsureHandleAndRegisterHotkey()
        {
            var helper = new WindowInteropHelper(this);
            var hwnd = helper.EnsureHandle();
            HwndSource.FromHwnd(hwnd)?.AddHook(HwndHook);
            RegisterCurrentHotkey();
        }

        public void RegisterCurrentHotkey()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            UnregisterCurrentHotkey();

            var s = _store.Settings;
            uint mods = 0;
            if (s.HotkeyAlt) mods |= MOD_ALT;
            if (s.HotkeyCtrl) mods |= MOD_CONTROL;
            if (s.HotkeyShift) mods |= MOD_SHIFT;

            uint vk = GetVirtualKey(s.HotkeyKey);
            _hotkeyRegistered = RegisterHotKey(hwnd, HOTKEY_ID, mods, vk);
            string hk = s.GetHotkeyDisplay();
            HotkeyBadgeText.Text = $"Phím tắt: {hk}";
            UpdateTrayTooltip(_translator.ActiveModel);

            if (!_hotkeyRegistered)
            {
                _trayIcon?.ShowBalloonTip(
                    3000,
                    "ContextTranslate",
                    $"Không đăng ký được phím tắt {hk} (có thể app khác đang dùng).",
                    ToolTipIcon.Warning
                );
            }

            uint ocrMods = 0;
            if (s.OcrHotkeyAlt) ocrMods |= MOD_ALT;
            if (s.OcrHotkeyCtrl) ocrMods |= MOD_CONTROL;
            if (s.OcrHotkeyShift) ocrMods |= MOD_SHIFT;

            uint ocrVk = GetVirtualKey(s.OcrHotkeyKey);
            _ocrHotkeyRegistered = RegisterHotKey(hwnd, OCR_HOTKEY_ID, ocrMods, ocrVk);

            if (!_ocrHotkeyRegistered)
            {
                string ocrHk = s.GetOcrHotkeyDisplay();
                _trayIcon?.ShowBalloonTip(
                    3000,
                    "ContextTranslate",
                    $"Không đăng ký được phím tắt OCR {ocrHk} (có thể app khác đang dùng).",
                    ToolTipIcon.Warning
                );
            }
        }

        private void UnregisterCurrentHotkey()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (_hotkeyRegistered)
            {
                if (hwnd != IntPtr.Zero) UnregisterHotKey(hwnd, HOTKEY_ID);
                _hotkeyRegistered = false;
            }
            if (_ocrHotkeyRegistered)
            {
                if (hwnd != IntPtr.Zero) UnregisterHotKey(hwnd, OCR_HOTKEY_ID);
                _ocrHotkeyRegistered = false;
            }
        }

        private static uint GetVirtualKey(string keyStr)
        {
            if (Enum.TryParse<Key>(keyStr, true, out var key))
                return (uint)KeyInterop.VirtualKeyFromKey(key);
            return 0x58; // 'X'
        }

        private void SetupTrayIcon()
        {
            _trayIcon = new NotifyIcon
            {
                Icon = System.Drawing.SystemIcons.Application,
                Visible = true,
                Text = $"ContextTranslate ({_store.Settings.GetHotkeyDisplay()})"
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add("Mở ContextTranslate", null, (_, _) => BringMainToFront());
            menu.Items.Add("Cài đặt & Thuật ngữ...", null, (_, _) => OpenSettings());
            menu.Items.Add("Duyệt & Xuất thẻ Anki (.tsv)...", null, (_, _) => OpenAnkiBrowser());
            menu.Items.Add("Mở thư mục dữ liệu", null, (_, _) => Process.Start("explorer.exe", _store.DataDir));
            menu.Items.Add("Hướng dẫn sử dụng", null, (_, _) =>
            {
                BringMainToFront();
                ShowFirstRunGuideIfNeeded(forceShow: true);
            });
            menu.Items.Add("Kiểm tra cập nhật", null, async (_, _) =>
            {
                await CheckForUpdatesAsync(showUpToDateMessage: true);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Thoát hẳn", null, (_, _) =>
            {
                _forceExit = true;
                System.Windows.Application.Current.Shutdown();
            });
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += (_, _) => BringMainToFront();
        }

        private void BringMainToFront()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        private void UpdateTrayTooltip(string model)
        {
            if (_trayIcon == null) return;
            string hk = _store.Settings.GetHotkeyDisplay();
            string text = string.IsNullOrEmpty(model)
                ? $"ContextTranslate ({hk})"
                : $"ContextTranslate ({model})";
            _trayIcon.Text = text.Length > 63 ? text[..63] : text;
        }

        private void UpdateEngineToggleUi()
        {
            var s = _store.Settings;
            bool hasKey = !string.IsNullOrWhiteSpace(s.ApiKey);
            if (!hasKey)
            {
                EngineToggleBtn.Content = "Chế độ: Miễn phí";
                EngineToggleBtn.ToolTip = "Chưa nhập API key — đang dùng Google Translate miễn phí. Bấm để mở Cài đặt nhập key.";
            }
            else if (s.UseFreeTranslation)
            {
                EngineToggleBtn.Content = "Chế độ: Miễn phí ⇄";
                EngineToggleBtn.ToolTip = "Đang chọn Google Translate miễn phí. Bấm để chuyển sang dịch AI.";
            }
            else
            {
                var p = AiTranslator.ResolveProvider(s.Provider, s.ApiKey);
                EngineToggleBtn.Content = $"Chế độ: AI ({p}) ⇄";
                EngineToggleBtn.ToolTip = "Đang dùng AI (tự chuyển sang miễn phí nếu hết quota). Bấm để chuyển sang dịch miễn phí.";
            }
        }

        private void EngineToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_store.Settings.ApiKey))
            {
                OpenSettings();
                return;
            }

            _store.Settings.UseFreeTranslation = !_store.Settings.UseFreeTranslation;
            _store.SaveSettings();
            UpdateEngineToggleUi();
            StatusText.Text = _store.Settings.UseFreeTranslation
                ? "Đã chuyển sang Google Translate miễn phí."
                : "Đã chuyển sang chế độ dịch AI (tự dự phòng miễn phí nếu hết quota).";
        }

        private void LoadLanguageCombos()
        {
            _loadingLangs = true;
            SourceLangCombo.ItemsSource = ContextStore.Languages;
            TargetLangCombo.ItemsSource = ContextStore.Languages;
            SourceLangCombo.SelectedItem = _store.Settings.SourceLang;
            TargetLangCombo.SelectedItem = _store.Settings.TargetLang;
            _loadingLangs = false;
        }

        private void ApplyVisualSettings()
        {
            _loadingUi = true;
            try
            {
                var ff = _store.GetSelectedFontFamily();
                double fs = Math.Clamp(_store.Settings.FontSize, 12, 22);
                MainOutputBox.FontFamily = ff;
                MainOutputBox.FontSize = fs;
                MainSourceBox.FontFamily = ff;
                MainSourceBox.FontSize = fs;
            }
            catch { }
            AutoTranslateCheck.IsChecked = _store.Settings.AutoTranslate;
            _popup.ApplyVisualSettings();
            LoadLanguageCombos();
            UpdateEngineToggleUi();
            string hk = _store.Settings.GetHotkeyDisplay();
            HotkeyBadgeText.Text = $"Phím tắt: {hk}";
            _loadingUi = false;
        }

        private void AutoTranslateCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingUi) return;
            _store.Settings.AutoTranslate = AutoTranslateCheck.IsChecked == true;
            _store.SaveSettings();
            if (!_store.Settings.AutoTranslate)
                _autoTranslateTimer.Stop();
        }

        private void MainSourceBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateSourceCounter(MainSourceBox.Text);
            if (_suppressAutoTranslate || !_store.Settings.AutoTranslate) return;
            _autoTranslateTimer.Stop();
            if (string.IsNullOrWhiteSpace(MainSourceBox.Text)) return;
            _autoTranslateTimer.Start();
        }

        private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == HOTKEY_ID)
                {
                    _ = HandleHotkeyAsync();
                    handled = true;
                }
                else if (id == OCR_HOTKEY_ID)
                {
                    OcrCaptureBtn_Click(this, new RoutedEventArgs());
                    handled = true;
                }
            }
            return IntPtr.Zero;
        }

        private static string TryReadClipboardText()
        {
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    if (System.Windows.Clipboard.ContainsText())
                        return System.Windows.Clipboard.GetText().Trim();
                    return "";
                }
                catch
                {
                    // Chrome/app khác đang giữ khóa clipboard tạm thời
                    Thread.Sleep(30);
                }
            }
            return "";
        }

        private async Task<string> CaptureSelectedTextAsync()
        {
            uint seqBefore = GetClipboardSequenceNumber();

            // Chờ người dùng nhả hẳn phím Alt / Ctrl / Shift / Win
            await WaitModifiersReleasedAsync(1000);
            await Task.Delay(80);

            for (int attempt = 0; attempt < 3; attempt++)
            {
                SendCtrlC();

                for (int i = 0; i < 10; i++)
                {
                    await Task.Delay(40);
                    if (GetClipboardSequenceNumber() != seqBefore)
                    {
                        string text = TryReadClipboardText();
                        if (!string.IsNullOrWhiteSpace(text))
                            return text;
                    }
                }

                await Task.Delay(80);
            }

            // Dự phòng: nếu vừa copy đúng đoạn đó nên sequence không đổi
            return TryReadClipboardText();
        }

        private async Task HandleDoubleCopyAsync()
        {
            if (!_store.Settings.EnableDoubleCopy) return;
            int reqId = Interlocked.Increment(ref _hotkeyRequestId);

            // Chờ nhẹ để app đích hoàn tất lệnh Ctrl+C thứ 2 vào Clipboard
            await Task.Delay(50);

            string selected = TryReadClipboardText();
            if (reqId != _hotkeyRequestId) return;

            if (string.IsNullOrWhiteSpace(selected))
            {
                _popup.ShowMessage("Chưa lấy được chữ", "Hãy bôi đen chữ rồi nhấn Ctrl + C hai lần nhanh.");
                return;
            }

            _popup.ShowLoading(selected);
            try
            {
                var res = await _translator.TranslateAsync(selected);
                if (reqId != _hotkeyRequestId) return;
                _popup.ShowResult(res);
            }
            catch (Exception ex)
            {
                if (reqId != _hotkeyRequestId) return;
                _popup.ShowError(ex.Message);
            }
        }

        private async Task HandleHotkeyAsync()
        {
            int reqId = Interlocked.Increment(ref _hotkeyRequestId);

            string? oldClip = null;
            try
            {
                if (System.Windows.Clipboard.ContainsText())
                    oldClip = System.Windows.Clipboard.GetText();
            }
            catch { }

            string selected = await CaptureSelectedTextAsync();

            if (!string.IsNullOrEmpty(oldClip))
            {
                try { System.Windows.Clipboard.SetText(oldClip); } catch { }
            }

            if (reqId != _hotkeyRequestId) return;

            if (string.IsNullOrWhiteSpace(selected))
            {
                _popup.ShowMessage("Chưa lấy được chữ", $"Thử bôi đen lại rồi bấm {_store.Settings.GetHotkeyDisplay()}.");
                return;
            }

            _popup.ShowLoading(selected);
            try
            {
                var res = await _translator.TranslateAsync(selected);
                if (reqId != _hotkeyRequestId) return;
                _popup.ShowResult(res);
            }
            catch (Exception ex)
            {
                if (reqId != _hotkeyRequestId) return;
                _popup.ShowError(ex.Message);
            }
        }

        private async void TranslateBtn_Click(object sender, RoutedEventArgs e)
        {
            _autoTranslateTimer.Stop();
            await TranslateFromDashboardAsync();
        }

        private async void MainSourceBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                _autoTranslateTimer.Stop();
                await TranslateFromDashboardAsync();
            }
        }

        private async Task TranslateFromDashboardAsync()
        {
            string src = MainSourceBox.Text.Trim();
            if (string.IsNullOrEmpty(src)) return;

            int reqId = Interlocked.Increment(ref _mainRequestId);
            _mainLastSource = src;
            _mainLastTranslated = "";
            _mainLastSynonyms.Clear();
            MainOutputBox.Text = "Đang dịch...";
            MainSynonymsPanel.Visibility = Visibility.Collapsed;
            MainMetaText.Text = "";
            MainAnkiBtn.Content = "+ Anki";
            MainAnkiBtn.IsEnabled = false;
            TranslateBtn.IsEnabled = false;
            StatusText.Text = _store.Settings.IsUsingFreeEffective()
                ? "Đang dịch bằng Google Translate miễn phí..."
                : "Đang gọi AI...";

            try
            {
                var res = await _translator.TranslateAsync(src);
                if (reqId != _mainRequestId) return;
                _mainLastTranslated = res.Translation;
                _mainLastSynonyms = res.Synonyms;
                MainOutputBox.Text = res.Translation;
                MainMetaText.Text = res.FromCache ? $"{res.ModelUsed} · cache" : res.ModelUsed;
                StatusText.Text = res.FromCache ? "Lấy từ cache tức thì." : $"Hoàn tất ({res.ModelUsed}).";
                RenderMainSynonyms(res.Synonyms);
                MainAnkiBtn.IsEnabled = true;
            }
            catch (Exception ex)
            {
                if (reqId != _mainRequestId) return;
                MainOutputBox.Text = $"Lỗi: {ex.Message}";
                StatusText.Text = "Dịch thất bại.";
            }
            finally
            {
                if (reqId == _mainRequestId)
                    TranslateBtn.IsEnabled = true;
            }
        }

        private void RenderMainSynonyms(List<string> synonyms)
        {
            MainSynonymsWrap.Children.Clear();
            if (synonyms == null || synonyms.Count == 0)
            {
                MainSynonymsPanel.Visibility = Visibility.Collapsed;
                return;
            }
            foreach (var syn in synonyms)
            {
                var chip = new System.Windows.Controls.Button
                {
                    Content = syn,
                    Padding = new Thickness(9, 4, 9, 4),
                    Margin = new Thickness(0, 0, 6, 6),
                    Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF4, 0xFF)),
                    Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0x47, 0xAB)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE1)),
                    BorderThickness = new Thickness(1),
                    FontSize = 12,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                chip.Click += (_, _) =>
                {
                    try
                    {
                        System.Windows.Clipboard.SetText(syn);
                        StatusText.Text = $"Đã copy từ đồng nghĩa: {syn}";
                    }
                    catch { }
                };
                MainSynonymsWrap.Children.Add(chip);
            }
            MainSynonymsPanel.Visibility = Visibility.Visible;
        }

        private void LangCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingLangs) return;
            _store.Settings.SourceLang = SourceLangCombo.SelectedItem?.ToString() ?? "Tiếng Anh";
            _store.Settings.TargetLang = TargetLangCombo.SelectedItem?.ToString() ?? "Tiếng Việt";
            _store.SaveSettings();
        }

        private void SwapLang_Click(object sender, RoutedEventArgs e)
        {
            string s = _store.Settings.SourceLang;
            string t = _store.Settings.TargetLang;
            _store.Settings.SourceLang = t;
            _store.Settings.TargetLang = s;
            _store.SaveSettings();
            LoadLanguageCombos();
            if (!string.IsNullOrWhiteSpace(MainOutputBox.Text) && !MainOutputBox.Text.StartsWith("Lỗi:"))
            {
                _suppressAutoTranslate = true;
                (MainSourceBox.Text, MainOutputBox.Text) = (MainOutputBox.Text, MainSourceBox.Text);
                _suppressAutoTranslate = false;
                UpdateSourceCounter(MainSourceBox.Text);
                (_mainLastSource, _mainLastTranslated) = (_mainLastTranslated, _mainLastSource);
                _mainLastSynonyms.Clear();
                MainSynonymsPanel.Visibility = Visibility.Collapsed;
                MainAnkiBtn.Content = "+ Anki";
            }
        }

        private void ClearSource_Click(object sender, RoutedEventArgs e)
        {
            _autoTranslateTimer.Stop();
            _suppressAutoTranslate = true;
            MainSourceBox.Text = "";
            _suppressAutoTranslate = false;
            UpdateSourceCounter("");
            MainOutputBox.Text = "";
            MainSynonymsPanel.Visibility = Visibility.Collapsed;
            MainMetaText.Text = "";
        }

        private void CopyMainOutput_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(MainOutputBox.Text))
            {
                try
                {
                    System.Windows.Clipboard.SetText(MainOutputBox.Text);
                    StatusText.Text = "Đã sao chép bản dịch.";
                }
                catch { }
            }
        }

        private void MainAnkiBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_mainLastSource) || string.IsNullOrWhiteSpace(_mainLastTranslated)) return;
            _store.AppendAnkiCard(_mainLastSource, _mainLastTranslated, _mainLastSynonyms);
            MainAnkiBtn.Content = "Đã lưu ✓";
            MainAnkiBtn.IsEnabled = false;
            StatusText.Text = "Đã thêm vào danh sách thẻ Anki.";
        }

        private void TabTranslate_Click(object sender, RoutedEventArgs e)
        {
            TranslateView.Visibility = Visibility.Visible;
            HistoryView.Visibility = Visibility.Collapsed;
            TabTranslateBtn.Style = (Style)FindResource("ActiveTabButtonStyle");
            TabHistoryBtn.Style = (Style)FindResource("TabButtonStyle");
        }

        private void TabHistory_Click(object sender, RoutedEventArgs e)
        {
            TranslateView.Visibility = Visibility.Collapsed;
            HistoryView.Visibility = Visibility.Visible;
            TabHistoryBtn.Style = (Style)FindResource("ActiveTabButtonStyle");
            TabTranslateBtn.Style = (Style)FindResource("TabButtonStyle");
            RenderHistoryList();
        }

        private void RenderHistoryList()
        {
            HistoryListPanel.Children.Clear();
            if (_store.History.Count == 0)
            {
                HistoryListPanel.Children.Add(new TextBlock
                {
                    Text = "Chưa có lịch sử dịch nào.",
                    Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x70, 0x7D)),
                    Margin = new Thickness(0, 20, 0, 0)
                });
                return;
            }
            foreach (var h in _store.History.AsEnumerable().Reverse())
            {
                var card = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE1)),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(6, 12, 6, 12),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = h.Source,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x70, 0x7D)),
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap
                });
                sp.Children.Add(new TextBlock
                {
                    Text = h.Translated,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x33)),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
                card.Child = sp;
                card.MouseLeftButtonUp += (_, _) =>
                {
                    _suppressAutoTranslate = true;
                    MainSourceBox.Text = h.Source;
                    _suppressAutoTranslate = false;
                    UpdateSourceCounter(h.Source);
                    MainOutputBox.Text = h.Translated;
                    _mainLastSource = h.Source;
                    _mainLastTranslated = h.Translated;
                    MainAnkiBtn.Content = "+ Anki";
                    MainAnkiBtn.IsEnabled = true;
                    TabTranslate_Click(this, new RoutedEventArgs());
                };
                HistoryListPanel.Children.Add(card);
            }
        }

        private void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            _store.ClearHistory();
            RenderHistoryList();
        }

        private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();
        private void OpenAnki_Click(object sender, RoutedEventArgs e) => OpenAnkiBrowser();

        private void OpenSettings()
        {
            var win = new SettingsWindow(_store);
            win.OnSettingsSaved += () =>
            {
                _translator.ClearCache();
                ApplyVisualSettings();
                RegisterCurrentHotkey();
            };
            win.Show();
            win.Activate();
        }

        private void OpenAnkiBrowser()
        {
            var win = new AnkiBrowserWindow(_store);
            win.Show();
            win.Activate();
        }

        private void UpdateSourceCounter(string? text)
        {
            if (SourceCountText == null) return;

            string clean = (text ?? string.Empty).Trim();
            int chars = clean.Length;
            int words = string.IsNullOrEmpty(clean)
                ? 0
                : clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

            if (chars > 4500)
            {
                SourceCountText.Text = $"{chars:N0} ký tự • {words:N0} từ (quá dài, nên chia nhỏ)";
                SourceCountText.Foreground = Brushes.Crimson;
            }
            else if (chars > 1500)
            {
                SourceCountText.Text = $"{chars:N0} ký tự • {words:N0} từ (khá dài với bản miễn phí)";
                SourceCountText.Foreground = Brushes.DarkOrange;
            }
            else
            {
                SourceCountText.Text = $"{chars:N0} ký tự • {words:N0} từ";
                SourceCountText.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
            }
        }

        private async void OcrCaptureBtn_Click(object sender, RoutedEventArgs e)
        {
            // Nếu đang quét/xử lý OCR thì bỏ qua mọi lần bấm phím tắt sau
            if (_isOcrActive)
                return;

            // Nếu cửa sổ kết quả dịch OcrResultOverlay đang mở cũng bỏ qua
            if (System.Windows.Application.Current.Windows.OfType<OcrResultOverlay>().Any())
                return;

            _isOcrActive = true;

            bool wasVisible = IsVisible;
            WindowState prevState = WindowState;
            try
            {
                if (wasVisible)
                {
                    Hide();
                    await Task.Delay(25);
                }

                var overlay = new ScreenCaptureOverlay();
                bool? ok = overlay.ShowDialog();

                if (ok != true || overlay.CapturedPngBytes == null)
                {
                    if (wasVisible)
                    {
                        Show();
                        WindowState = prevState;
                        Activate();
                    }
                    StatusText.Text = "Đã hủy quét ảnh OCR.";
                    return;
                }

                // Hiện nhãn trạng thái nhỏ ngay cạnh vùng vừa quét để có phản hồi tức thì
                var loadingBadge = CreateOcrLoadingBadge(overlay.CapturedDipBounds);
                loadingBadge.Show();

                try
                {
                List<TranslatedLineOverlayItem>? visionItems = null;
                string visionSource = "";
                string visionTranslation = "";

                if (_store.Settings.UseGeminiVisionOcr &&
                    !string.IsNullOrWhiteSpace(_store.Settings.ApiKey) &&
                    AiTranslator.ResolveProvider(_store.Settings.Provider, _store.Settings.ApiKey) == AiProvider.Gemini)
                {
                    try
                    {
                        StatusText.Text = "Đang đọc & dịch bằng Gemini Vision...";
                        var vBlocks = await OcrService.RecognizeAndTranslateWithGeminiAsync(
                            overlay.CapturedPngBytes,
                            _store.Settings.ApiKey,
                            _store.Settings.TargetLang,
                            _store.BuildContextPrompt());

                        if (vBlocks.Count > 0)
                        {
                            visionItems = vBlocks
                                .Select(b => new TranslatedLineOverlayItem(b.OriginalText, b.TranslatedText, b.Bounds))
                                .ToList();
                            visionSource = string.Join("\n\n", vBlocks.Select(b => b.OriginalText).Where(s => !string.IsNullOrWhiteSpace(s)));
                            visionTranslation = string.Join("\n\n", vBlocks.Select(b => b.TranslatedText).Where(s => !string.IsNullOrWhiteSpace(s)));
                        }
                    }
                    catch
                    {
                        // Tự dự phòng về Windows OCR nếu Gemini Vision lỗi hoặc hết quota
                        StatusText.Text = "Gemini Vision lỗi — đang chuyển về Windows OCR...";
                    }
                }

                if (visionItems != null)
                {
                    _autoTranslateTimer.Stop();
                    _suppressAutoTranslate = true;
                    MainSourceBox.Text = visionSource;
                    _suppressAutoTranslate = false;
                    UpdateSourceCounter(visionSource);
                    _mainLastSource = visionSource;
                    _mainLastTranslated = visionTranslation;
                    _mainLastSynonyms = new List<string>();
                    MainOutputBox.Text = visionTranslation;
                    MainMetaText.Text = "Gemini Vision";
                    RenderMainSynonyms(_mainLastSynonyms);
                    MainAnkiBtn.Content = "+ Anki";
                    MainAnkiBtn.IsEnabled = true;
                    StatusText.Text = $"Hoàn tất {visionItems.Count} cụm (Gemini Vision).";

                    loadingBadge.Close();

                    var vOverlay = new OcrResultOverlay(
                        overlay.CapturedDipBounds,
                        overlay.ScaleX,
                        overlay.ScaleY,
                        visionItems,
                        visionTranslation);
                    vOverlay.Show();
                    vOverlay.Activate();
                    return;
                }

                StatusText.Text = "Đang nhận diện chữ từ ảnh (Windows OCR 2x)...";
                var ocrLines = await OcrService.RecognizeLinesFromPngAsync(overlay.CapturedPngBytes);

                if (ocrLines.Count == 0)
                {
                    if (wasVisible)
                    {
                        Show();
                        WindowState = prevState;
                        Activate();
                    }
                    StatusText.Text = "Không tìm thấy chữ nào trong vùng đã chọn.";
                    _trayIcon?.ShowBalloonTip(2500, "ContextTranslate", "Không tìm thấy chữ nào trong vùng đã chọn.", ToolTipIcon.Info);
                    return;
                }

                // 1. Gom các dòng OCR rời rạc thành từng cụm (ô thoại / đoạn văn) theo khoảng cách tọa độ
                var blocks = GroupOcrLinesIntoBlocks(ocrLines);
                StatusText.Text = $"Đã nhận diện {blocks.Count} cụm chữ — đang dịch...";

                // 2. Dịch song song từng cụm để giữ đúng 1-đối-1 vị trí (không bị dồn thành 1 khung trắng lớn)
                string combinedSource = string.Join("\n\n", blocks.Select(b => b.Text));
                var sem = new SemaphoreSlim(4);
                var translateTasks = blocks.Select(async block =>
                {
                    await sem.WaitAsync();
                    try
                    {
                        var r = await _translator.TranslateAsync(block.Text);
                        return (Block: block, Result: r);
                    }
                    finally
                    {
                        sem.Release();
                    }
                }).ToList();

                var translatedBlocks = await Task.WhenAll(translateTasks);
                var overlayItems = new List<TranslatedLineOverlayItem>(translatedBlocks.Length);
                var combinedTransParts = new List<string>(translatedBlocks.Length);
                var allSynonyms = new List<string>();
                string modelUsed = "";
                bool allFromCache = translatedBlocks.Length > 0;

                foreach (var item in translatedBlocks)
                {
                    string trans = (item.Result.Translation ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(trans))
                        combinedTransParts.Add(trans);

                    overlayItems.Add(new TranslatedLineOverlayItem(
                        item.Block.Text,
                        string.IsNullOrEmpty(trans) ? item.Block.Text : trans,
                        item.Block.Bounds));

                    if (string.IsNullOrEmpty(modelUsed) && !string.IsNullOrEmpty(item.Result.ModelUsed))
                        modelUsed = item.Result.ModelUsed;
                    if (!item.Result.FromCache) allFromCache = false;
                    if (item.Result.Synonyms != null)
                    {
                        foreach (var syn in item.Result.Synonyms)
                        {
                            if (!allSynonyms.Contains(syn))
                                allSynonyms.Add(syn);
                        }
                    }
                }

                string combinedTranslation = string.Join("\n\n", combinedTransParts);

                // Đồng bộ ngầm vào cửa sổ chính để xem lại lịch sử / lưu Anki khi cần
                _autoTranslateTimer.Stop();
                _suppressAutoTranslate = true;
                MainSourceBox.Text = combinedSource;
                _suppressAutoTranslate = false;
                UpdateSourceCounter(combinedSource);
                _mainLastSource = combinedSource;
                _mainLastTranslated = combinedTranslation;
                _mainLastSynonyms = allSynonyms;
                MainOutputBox.Text = combinedTranslation;
                MainMetaText.Text = allFromCache ? $"{modelUsed} · cache" : modelUsed;
                RenderMainSynonyms(allSynonyms);
                MainAnkiBtn.Content = "+ Anki";
                MainAnkiBtn.IsEnabled = true;
                StatusText.Text = allFromCache
                    ? $"Lấy từ cache tức thì ({blocks.Count} cụm)."
                    : $"Hoàn tất {blocks.Count} cụm ({modelUsed}).";

                loadingBadge.Close();

                // Hiển thị bản dịch đè trực tiếp trên màn hình (kiểu Google Lens)
                var resultOverlay = new OcrResultOverlay(
                    overlay.CapturedDipBounds,
                    overlay.ScaleX,
                    overlay.ScaleY,
                    overlayItems,
                    combinedTranslation);
                resultOverlay.Show();
                resultOverlay.Activate();
                }
                finally
                {
                    if (loadingBadge.IsVisible) loadingBadge.Close();
                }
            }
            catch (Exception ex)
            {
                if (wasVisible)
                {
                    Show();
                    WindowState = prevState;
                }
                StatusText.Text = $"Lỗi OCR: {ex.Message}";
                _trayIcon?.ShowBalloonTip(3000, "ContextTranslate", $"Lỗi OCR: {ex.Message}", ToolTipIcon.Warning);
            }
            finally
            {
                // Đảm bảo luôn mở khóa lại dù chụp xong, nhấn Esc hủy hay xảy ra lỗi
                _isOcrActive = false;
            }
        }


        private sealed record OcrBlock(string Text, System.Windows.Rect Bounds);

        private static bool IsNoiseOcrLine(OcrLineItem line)
        {
            string t = (line.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(t)) return true;

            // Bỏ qua hộp quá nhỏ (nét vẽ chấm, bụi mực, viền khung)
            if (line.Bounds.Width < 10 && line.Bounds.Height < 10) return true;

            // Loại bỏ chuỗi chỉ chứa dấu câu / ký hiệu (ví dụ ".", "..", "...", "—", "|")
            string alnum = System.Text.RegularExpressions.Regex.Replace(t, @"[^\p{L}\p{N}]", "");
            if (alnum.Length == 0) return true;

            // Loại bỏ rác 1 ký tự kèm dấu câu (ví dụ "O.", "o.", "I,", "'1", "l.")
            // Trừ đại từ tiếng Anh hợp lệ đứng một mình như "I" hoặc "A" không kèm dấu chấm rác
            if (alnum.Length == 1)
            {
                bool isValidSingleWord = alnum == "I" || alnum == "A" || alnum == "a";
                bool hasTrailingJunkPunct = t.Contains('.') || t.Contains(',') || t.Contains('`') || t.Contains('~') || t.Contains('|');
                if (!isValidSingleWord || hasTrailingJunkPunct)
                    return true;
            }

            // Loại bỏ cụm ngắn dạng 2 ký tự toàn số/ký tự nhiễu kiểu "0.", "1)", "||"
            if (t.Length <= 2 && !t.Any(char.IsLetter)) return true;

            return false;
        }

        private static bool ShouldMergeRects(System.Windows.Rect a, System.Windows.Rect b, double refH)
        {
            double verticalGap = Math.Max(0, Math.Max(a.Top - b.Bottom, b.Top - a.Bottom));
            double horizOverlap = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
            double horizGap = Math.Max(0, -horizOverlap);

            double aCenterX = (a.Left + a.Right) * 0.5;
            double bCenterX = (b.Left + b.Right) * 0.5;
            double centerDiffX = Math.Abs(aCenterX - bCenterX);
            double minW = Math.Min(a.Width, b.Width);

            // Cùng khung thoại / bóng thoại dọc: khoảng cách dọc <= 1.8x chiều cao dòng
            // và chồng lấn ngang hoặc căn giữa gần nhau
            bool sameBubbleVertical =
                verticalGap <= refH * 1.8 &&
                (horizOverlap >= minW * 0.15 || centerDiffX <= refH * 4.0);

            // Hai mảnh nằm cùng một dòng ngang (bị OCR ngắt giữa chừng)
            bool sameLineHorizontal =
                verticalGap <= refH * 0.35 && horizGap <= refH * 1.4;

            return sameBubbleVertical || sameLineHorizontal;
        }

        private static List<OcrBlock> GroupOcrLinesIntoBlocks(List<OcrLineItem> lines)
        {
            if (lines == null || lines.Count == 0)
                return new List<OcrBlock>();

            // 1. Lọc bỏ các ô rác trước khi gom cụm
            var cleaned = lines
                .Where(l => !string.IsNullOrWhiteSpace(l.Text) && l.Bounds.Width > 0 && l.Bounds.Height > 0)
                .Where(l => !IsNoiseOcrLine(l))
                .OrderBy(l => l.Bounds.Top)
                .ThenBy(l => l.Bounds.Left)
                .ToList();

            if (cleaned.Count == 0)
                return new List<OcrBlock>();

            // 2. Mỗi dòng bắt đầu là 1 cụm riêng, sau đó gộp lặp (iterative merge) cho đến khi không còn cụm nào gần nhau
            var clusters = cleaned.Select(l => new List<OcrLineItem> { l }).ToList();

            bool mergedAny = true;
            while (mergedAny)
            {
                mergedAny = false;
                for (int i = 0; i < clusters.Count; i++)
                {
                    for (int j = i + 1; j < clusters.Count; j++)
                    {
                        var rectA = UnionRects(clusters[i]);
                        var rectB = UnionRects(clusters[j]);
                        double avgHA = clusters[i].Average(x => x.Bounds.Height);
                        double avgHB = clusters[j].Average(x => x.Bounds.Height);
                        double refH = Math.Max(10, Math.Max(avgHA, avgHB));

                        if (ShouldMergeRects(rectA, rectB, refH))
                        {
                            clusters[i].AddRange(clusters[j]);
                            clusters.RemoveAt(j);
                            mergedAny = true;
                            break;
                        }
                    }
                    if (mergedAny) break;
                }
            }

            // 3. Chuyển mỗi cụm thành 1 khối OcrBlock duy nhất và lọc lần cuối nếu cả khối chỉ là rác ngắn
            var result = new List<OcrBlock>(clusters.Count);
            foreach (var c in clusters)
            {
                var ordered = c.OrderBy(x => x.Bounds.Top).ThenBy(x => x.Bounds.Left).ToList();
                string joinedText = string.Join(" ", ordered.Select(x => x.Text.Trim()));
                joinedText = System.Text.RegularExpressions.Regex.Replace(joinedText, @"\s+", " ").Trim();

                // Bỏ qua khối kết quả chỉ có 1 ký tự đơn lẻ hoặc dấu câu
                string alnum = System.Text.RegularExpressions.Regex.Replace(joinedText, @"[^\p{L}\p{N}]", "");
                if (alnum.Length <= 1 && joinedText != "I" && joinedText != "A")
                    continue;

                result.Add(new OcrBlock(joinedText, UnionRects(ordered)));
            }

            return result.OrderBy(b => b.Bounds.Top).ThenBy(b => b.Bounds.Left).ToList();
        }

        private static System.Windows.Rect UnionRects(List<OcrLineItem> items)
        {
            double minX = items.Min(x => x.Bounds.Left);
            double minY = items.Min(x => x.Bounds.Top);
            double maxX = items.Max(x => x.Bounds.Right);
            double maxY = items.Max(x => x.Bounds.Bottom);
            return new System.Windows.Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
        }

        private static Window CreateOcrLoadingBadge(System.Windows.Rect bounds)
        {
            double top = bounds.Top >= 38 ? bounds.Top - 36 : bounds.Bottom + 6;
            return new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                Left = Math.Max(8, bounds.Left),
                Top = Math.Max(8, top),
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(230, 18, 28, 45)),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 6, 12, 6),
                    Child = new TextBlock
                    {
                        Text = "Đang nhận diện & dịch...",
                        Foreground = Brushes.White,
                        FontSize = 12.5
                    }
                }
            };
        }

        private async void MainWindow_FirstRunGuide(object sender, RoutedEventArgs e)
        {
            Loaded -= MainWindow_FirstRunGuide;
            ShowFirstRunGuideIfNeeded();

            if (!_updateCheckedOnStartup)
            {
                _updateCheckedOnStartup = true;
                await CheckForUpdatesAsync(showUpToDateMessage: false);
            }
        }

        private async Task CheckForUpdatesAsync(bool showUpToDateMessage)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("ContextTranslate-Desktop");

                string json = await http.GetStringAsync(LATEST_RELEASE_API);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (!root.TryGetProperty("tag_name", out var tagProp))
                    return;

                string tagName = (tagProp.GetString() ?? "").Trim();
                string cleanRemoteVer = tagName.TrimStart('v', 'V');

                if (!Version.TryParse(cleanRemoteVer, out var remoteVersion) ||
                    !Version.TryParse(CURRENT_APP_VERSION, out var currentVersion))
                    return;

                if (remoteVersion > currentVersion)
                {
                    string downloadUrl = RELEASES_PAGE_URL;
                    if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var asset in assets.EnumerateArray())
                        {
                            string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                            string url = asset.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "") : "";
                            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(url))
                            {
                                downloadUrl = url;
                                break;
                            }
                        }
                    }

                    string notes = root.TryGetProperty("body", out var bodyProp)
                        ? (bodyProp.GetString() ?? "").Trim()
                        : "";
                    if (notes.Length > 350)
                        notes = notes[..350] + "...";

                    string message = $"Đã có phiên bản mới: {tagName} (hiện tại: v{CURRENT_APP_VERSION}).";
                    if (!string.IsNullOrWhiteSpace(notes))
                        message += $"\n\nThay đổi:\n{notes}";
                    message += "\n\nBạn có muốn mở trình duyệt để tải bộ cài mới không?";

                    var result = System.Windows.MessageBox.Show(
                        message,
                        "Cập nhật ContextTranslate",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);

                    if (result == MessageBoxResult.Yes)
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = downloadUrl,
                            UseShellExecute = true
                        });
                    }
                }
                else if (showUpToDateMessage)
                {
                    System.Windows.MessageBox.Show(
                        $"Bạn đang dùng phiên bản mới nhất (v{CURRENT_APP_VERSION}).",
                        "Kiểm tra cập nhật",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                // Khi tự kiểm tra lúc mở app mà mất mạng thì bỏ qua im lặng
                if (showUpToDateMessage)
                {
                    System.Windows.MessageBox.Show(
                        $"Không kiểm tra được bản cập nhật:\n{ex.Message}",
                        "Kiểm tra cập nhật",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
        }

        private void ShowFirstRunGuideIfNeeded(bool forceShow = false)
        {
            string markerPath = System.IO.Path.Combine(_store.DataDir, ".onboarding_seen");
            if (!forceShow && System.IO.File.Exists(markerPath))
                return;

            try
            {
                System.IO.Directory.CreateDirectory(_store.DataDir);
                System.IO.File.WriteAllText(markerPath, DateTime.UtcNow.ToString("O"));
            }
            catch { }

            var guide = new OnboardingWindow(
                _store.Settings.GetHotkeyDisplay(),
                _store.Settings.GetOcrHotkeyDisplay())
            {
                Owner = this
            };
            guide.ShowDialog();

            if (guide.OpenSettingsAfterClose)
                OpenSettings();
        }

    }
}
