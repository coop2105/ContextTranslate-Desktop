using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace ContextTranslateDesktop
{
    public sealed record TranslatedLineOverlayItem(string OriginalText, string TranslatedText, Rect Bounds);

    public sealed class OcrResultOverlay : Window
    {
        private readonly string _fullTranslation;
        private readonly Window _toolbarWindow;
        private bool _closingToolbar;

        public OcrResultOverlay(
            Rect captureDipBounds,
            double scaleX,
            double scaleY,
            IReadOnlyList<TranslatedLineOverlayItem> items,
            string fullTranslation)
        {
            _fullTranslation = fullTranslation ?? string.Empty;

            if (scaleX <= 0.01) scaleX = 1.0;
            if (scaleY <= 0.01) scaleY = 1.0;

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = true;

            Left = captureDipBounds.Left;
            Top = captureDipBounds.Top;
            Width = Math.Max(80, captureDipBounds.Width);
            Height = Math.Max(40, captureDipBounds.Height);

            var rootCanvas = new Canvas
            {
                Width = Width,
                Height = Height,
                Background = Brushes.Transparent,
                ClipToBounds = false
            };

            // Lớp nền bắt click chuột phải để đóng nhanh, giữ trong suốt để thấy nguyên ảnh gốc
            var hitBackdrop = new Border
            {
                Width = Width,
                Height = Height,
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0))
            };
            hitBackdrop.MouseRightButtonUp += (_, _) => Close();
            rootCanvas.Children.Add(hitBackdrop);

            // Vẽ riêng từng ô dịch đè đúng lên từng bóng thoại / cụm chữ (có thể kéo thả để chỉnh lại vị trí)
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.TranslatedText)) continue;

                double x = item.Bounds.Left / scaleX;
                double y = item.Bounds.Top / scaleY;
                double w = item.Bounds.Width / scaleX;
                double h = item.Bounds.Height / scaleY;

                // Mở rộng vùng che để phủ kín cả nét chữ gốc bị nghiêng hoặc lệch mép
                double padX = Math.Clamp(w * 0.1, 8, 16);
                double padY = Math.Clamp(h * 0.1, 6, 12);

                x = Math.Max(0, x - padX);
                y = Math.Max(0, y - padY);
                w = Math.Max(40, Math.Min(Width - x, w + padX * 2));
                h = Math.Max(24, Math.Min(Height - y, h + padY * 2));

                double fittedFontSize = ComputeBestFontSize(
                    item.TranslatedText,
                    Math.Max(20, w - 12),
                    Math.Max(14, h - 8),
                    maxFont: 20,
                    minFont: 6.5);

                var tb = new TextBlock
                {
                    Text = item.TranslatedText,
                    Foreground = new SolidColorBrush(Color.FromRgb(18, 22, 30)),
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = fittedFontSize,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    LineHeight = fittedFontSize * 1.15,
                    LineStackingStrategy = LineStackingStrategy.BlockLineHeight
                };

                var bubble = new Border
                {
                    Width = w,
                    MinHeight = h,
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromArgb(65, 0, 0, 0)),
                    BorderThickness = new Thickness(0.6),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(5, 3, 5, 3),
                    Child = tb,
                    Cursor = Cursors.SizeAll,
                    ToolTip = $"Gốc: {item.OriginalText}\n\n(Kéo để di chuyển · Bấm để copy câu này · Chuột phải/ESC để đóng)"
                };

                AttachDragOrCopy(bubble, item.TranslatedText);

                Canvas.SetLeft(bubble, x);
                Canvas.SetTop(bubble, y);
                rootCanvas.Children.Add(bubble);
            }

            Content = rootCanvas;
            KeyDown += OnOverlayKeyDown;

            // Tách thanh công cụ thành cửa sổ nổi riêng bên ngoài vùng quét để không bao giờ bị cắt mất nút ✕
            _toolbarWindow = CreateFloatingToolbarWindow(captureDipBounds);
            Loaded += (_, _) => _toolbarWindow.Show();
            Closed += (_, _) =>
            {
                if (_closingToolbar) return;
                _closingToolbar = true;
                try { _toolbarWindow.Close(); } catch { }
            };
        }

        private void AttachDragOrCopy(Border bubble, string textToCopy)
        {
            bool isPressed = false;
            bool isDragging = false;
            Point startMouse = default;
            double startLeft = 0;
            double startTop = 0;

            bubble.MouseLeftButtonDown += (_, e) =>
            {
                isPressed = true;
                isDragging = false;
                startMouse = e.GetPosition(this);
                startLeft = Canvas.GetLeft(bubble);
                startTop = Canvas.GetTop(bubble);
                if (double.IsNaN(startLeft)) startLeft = 0;
                if (double.IsNaN(startTop)) startTop = 0;
                bubble.CaptureMouse();
                e.Handled = true;
            };

            bubble.MouseMove += (_, e) =>
            {
                if (!isPressed) return;
                Point current = e.GetPosition(this);
                double dx = current.X - startMouse.X;
                double dy = current.Y - startMouse.Y;

                if (!isDragging && (Math.Abs(dx) > 3 || Math.Abs(dy) > 3))
                    isDragging = true;

                if (isDragging)
                {
                    double newLeft = Math.Max(0, Math.Min(Math.Max(0, Width - bubble.Width), startLeft + dx));
                    double newTop = Math.Max(0, Math.Min(Math.Max(0, Height - 24), startTop + dy));
                    Canvas.SetLeft(bubble, newLeft);
                    Canvas.SetTop(bubble, newTop);
                }
            };

            bubble.MouseLeftButtonUp += (_, e) =>
            {
                if (!isPressed) return;
                isPressed = false;
                bubble.ReleaseMouseCapture();

                if (!isDragging)
                {
                    try { System.Windows.Clipboard.SetText(textToCopy); } catch { }
                }
                e.Handled = true;
            };

            bubble.MouseRightButtonUp += (_, e) =>
            {
                Close();
                e.Handled = true;
            };
        }

        private Window CreateFloatingToolbarWindow(Rect captureDipBounds)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };

            var copyAllBtn = new Button
            {
                Content = "Copy tất cả",
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(0, 0, 4, 0),
                Background = new SolidColorBrush(Color.FromRgb(0, 71, 171)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            copyAllBtn.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(_fullTranslation))
                {
                    try
                    {
                        System.Windows.Clipboard.SetText(_fullTranslation);
                        copyAllBtn.Content = "Đã copy ✓";
                    }
                    catch { }
                }
            };

            var closeBtn = new Button
            {
                Content = "✕ Đóng (Esc)",
                Padding = new Thickness(9, 4, 9, 4),
                Background = new SolidColorBrush(Color.FromRgb(45, 52, 64)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                FontSize = 11.5,
                Cursor = Cursors.Hand
            };
            closeBtn.Click += (_, _) => Close();

            panel.Children.Add(copyAllBtn);
            panel.Children.Add(closeBtn);

            var toolbarBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)),
                BorderThickness = new Thickness(0.8),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4),
                Child = panel
            };

            double toolbarEstWidth = 195;
            double toolbarEstHeight = 36;
            double tbLeft = Math.Max(8, captureDipBounds.Right - toolbarEstWidth);
            double tbTop = captureDipBounds.Top >= toolbarEstHeight + 4
                ? captureDipBounds.Top - toolbarEstHeight - 2
                : Math.Min(SystemParameters.VirtualScreenHeight - toolbarEstHeight - 8, captureDipBounds.Bottom + 6);

            // Nếu vùng quét quá sát mép trên & dưới, đặt lùi vào góc trên phải
            if (tbTop < 4) tbTop = Math.Max(6, captureDipBounds.Top + 6);

            var win = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                Left = tbLeft,
                Top = tbTop,
                Content = toolbarBorder
            };

            win.KeyDown += OnOverlayKeyDown;
            return win;
        }

        private static double ComputeBestFontSize(string text, double maxWidth, double maxHeight, double maxFont, double minFont)
        {
            var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            double lo = minFont;
            double hi = maxFont;
            double best = minFont;

            for (int iter = 0; iter < 12; iter++)
            {
                double mid = (lo + hi) * 0.5;
                var ft = new FormattedText(
                    text,
                    CultureInfo.CurrentUICulture,
                    System.Windows.FlowDirection.LeftToRight,
                    typeface,
                    mid,
                    Brushes.Black,
                    1.0)
                {
                    MaxTextWidth = Math.Max(10, maxWidth),
                    LineHeight = mid * 1.15
                };

                if (ft.Height <= maxHeight)
                {
                    best = mid;
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            return Math.Round(best, 1);
        }

        private void OnOverlayKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }
    }
}
