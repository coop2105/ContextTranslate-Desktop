using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;

namespace ContextTranslateDesktop
{
    public partial class PopupWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        private readonly ContextStore _store;
        private string _lastSource = "";
        private string _lastTranslated = "";
        private List<string> _lastSynonyms = new();
        private POINT _lastCursorPoint;
        private bool _hasCursorPoint;
        private bool _allowDeactivateHide = true;

        public event Action? OnOpenSettingsRequested;
        public event Action? OnOpenMainRequested;

        public PopupWindow(ContextStore store)
        {
            InitializeComponent();
            _store = store;
            ApplyVisualSettings();

            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Hide();
                }
            };

            Deactivated += (_, _) =>
            {
                if (_allowDeactivateHide && IsVisible)
                    Hide();
            };
        }

        public void ApplyVisualSettings()
        {
            try
            {
                TranslatedTextBlock.FontFamily = _store.GetSelectedFontFamily();
                TranslatedTextBlock.FontSize = Math.Clamp(_store.Settings.FontSize, 10, 26);
            }
            catch { }
            HeaderTextBlock.Text = $"ContextTranslate ({_store.Settings.GetHotkeyDisplay()})";
        }

        public void ShowLoading(string source)
        {
            _lastSource = source;
            _lastTranslated = "";
            _lastSynonyms.Clear();
            SourceTextBlock.Text = source;
            TranslatedTextBlock.Text = "Đang dịch...";
            SynonymsPanel.Visibility = Visibility.Collapsed;
            SynonymsWrapPanel.Children.Clear();
            MetaTextBlock.Text = "";
            AnkiBtn.Content = "+ Anki";
            AnkiBtn.IsEnabled = false;
            PositionNearCursorAndShow();
        }

        public void ShowMessage(string title, string message)
        {
            SourceTextBlock.Text = title;
            TranslatedTextBlock.Text = message;
            SynonymsPanel.Visibility = Visibility.Collapsed;
            MetaTextBlock.Text = "";
            AnkiBtn.IsEnabled = false;
            PositionNearCursorAndShow();
        }

        public void ShowResult(TranslationResult res)
        {
            _lastTranslated = res.Translation;
            _lastSynonyms = res.Synonyms;
            TranslatedTextBlock.Text = res.Translation;
            MetaTextBlock.Text = res.FromCache ? $"{res.ModelUsed} · cache" : res.ModelUsed;
            RenderSynonyms(res.Synonyms);
            AnkiBtn.IsEnabled = true;
            Dispatcher.BeginInvoke(ClampToCurrentMonitor, DispatcherPriority.Loaded);
        }

        public void ShowError(string message)
        {
            TranslatedTextBlock.Text = $"Lỗi: {message}";
            MetaTextBlock.Text = "";
            AnkiBtn.IsEnabled = false;
            Dispatcher.BeginInvoke(ClampToCurrentMonitor, DispatcherPriority.Loaded);
        }

        private void RenderSynonyms(List<string> synonyms)
        {
            SynonymsWrapPanel.Children.Clear();
            if (synonyms == null || synonyms.Count == 0)
            {
                SynonymsPanel.Visibility = Visibility.Collapsed;
                return;
            }
            foreach (var syn in synonyms)
            {
                var chip = new System.Windows.Controls.Button
                {
                    Content = syn,
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 5, 5),
                    Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF4, 0xFF)),
                    Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0x47, 0xAB)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE1)),
                    BorderThickness = new Thickness(1),
                    FontSize = 11,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Bấm để sao chép từ đồng nghĩa này"
                };
                chip.Click += (_, _) =>
                {
                    try
                    {
                        System.Windows.Clipboard.SetText(syn);
                        MetaTextBlock.Text = $"Đã copy: {syn}";
                    }
                    catch { }
                };
                SynonymsWrapPanel.Children.Add(chip);
            }
            SynonymsPanel.Visibility = Visibility.Visible;
        }

        private void PositionNearCursorAndShow()
        {
            if (GetCursorPos(out POINT p))
            {
                _lastCursorPoint = p;
                _hasCursorPoint = true;

                var (dpiX, dpiY) = GetDpiScale();
                Left = (p.X / dpiX) + 12;
                Top = (p.Y / dpiY) + 12;
                ClampToCurrentMonitor();
            }

            _allowDeactivateHide = false;
            Show();
            Activate();
            Dispatcher.BeginInvoke(() => _allowDeactivateHide = true, DispatcherPriority.ApplicationIdle);
        }

        private (double dpiX, double dpiY) GetDpiScale()
        {
            var source = PresentationSource.FromVisual(this);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            return (dpiX > 0 ? dpiX : 1.0, dpiY > 0 ? dpiY : 1.0);
        }

        private void ClampToCurrentMonitor()
        {
            var (dpiX, dpiY) = GetDpiScale();
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : 220;

            System.Drawing.Rectangle waPx;
            if (_hasCursorPoint)
            {
                var screen = Screen.FromPoint(new System.Drawing.Point(_lastCursorPoint.X, _lastCursorPoint.Y));
                waPx = screen.WorkingArea;
            }
            else
            {
                var wa = SystemParameters.WorkArea;
                Left = Math.Max(wa.Left + 8, Math.Min(Left, wa.Right - w - 8));
                Top = Math.Max(wa.Top + 8, Math.Min(Top, wa.Bottom - h - 8));
                return;
            }

            double waLeft = waPx.Left / dpiX;
            double waTop = waPx.Top / dpiY;
            double waRight = waPx.Right / dpiX;
            double waBottom = waPx.Bottom / dpiY;

            Left = Math.Max(waLeft + 8, Math.Min(Left, waRight - w - 8));
            Top = Math.Max(waTop + 8, Math.Min(Top, waBottom - h - 8));
        }

        private void AnkiBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_lastSource) || string.IsNullOrWhiteSpace(_lastTranslated)) return;
            _store.AppendAnkiCard(_lastSource, _lastTranslated, _lastSynonyms);
            AnkiBtn.Content = "Đã lưu ✓";
            AnkiBtn.IsEnabled = false;
        }

        private void CopyBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_lastTranslated))
            {
                try
                {
                    System.Windows.Clipboard.SetText(_lastTranslated);
                    MetaTextBlock.Text = "Đã sao chép";
                }
                catch { }
            }
        }

        private void ClosePopup_Click(object sender, RoutedEventArgs e) => Hide();
        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            OnOpenSettingsRequested?.Invoke();
        }
        private void OpenMain_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            OnOpenMainRequested?.Invoke();
        }
    }
}
