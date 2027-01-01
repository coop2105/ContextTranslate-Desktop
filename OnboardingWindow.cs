using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;

namespace ContextTranslateDesktop
{
    public class OnboardingWindow : Window
    {
        public bool OpenSettingsAfterClose { get; private set; }

        public OnboardingWindow(string translateHotkey, string ocrHotkey)
        {
            Title = "Chào mừng đến với ContextTranslate";
            Width = 500;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));

            var root = new StackPanel { Margin = new Thickness(24) };

            root.Children.Add(new TextBlock
            {
                Text = "Hướng dẫn nhanh ContextTranslate Desktop",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x33)),
                Margin = new Thickness(0, 0, 0, 6)
            });

            root.Children.Add(new TextBlock
            {
                Text = "Các thao tác chính để bạn bắt đầu sử dụng ngay:",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x70, 0x7D)),
                Margin = new Thickness(0, 0, 0, 16)
            });

            var card = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE1)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 18)
            };

            var list = new StackPanel();
            list.Children.Add(CreateTipItem(
                $"1. Dịch nhanh bằng phím tắt ({translateHotkey})",
                "Bôi đen văn bản ở bất kỳ ứng dụng nào rồi nhấn phím tắt để hiện cửa sổ dịch."));
            list.Children.Add(CreateTipItem(
                "2. Dịch nhanh bằng Ctrl + C hai lần",
                "Bôi đen chữ và nhấn Ctrl + C hai lần liên tiếp để dịch tức thì từ Clipboard."));
            list.Children.Add(CreateTipItem(
                $"3. Chụp màn hình dịch OCR ({ocrHotkey})",
                "Khoanh vùng ảnh, truyện hoặc video trên màn hình để nhận diện chữ offline và dịch đè lên."));
            list.Children.Add(CreateTipItem(
                "4. Miễn phí hoặc AI (tùy chọn)",
                "Mặc định app dùng Google Translate miễn phí. Bạn có thể nhập API key trong Cài đặt để bật dịch AI."));
            list.Children.Add(CreateTipItem(
                "5. Lưu thẻ Anki & chạy ngầm",
                "Bấm + Anki để lưu từ vựng và xuất file .tsv. Khi đóng cửa sổ, app có thể thu nhỏ xuống khay hệ thống (System Tray).",
                isLast: true));

            card.Child = list;
            root.Children.Add(card);

            var btnRow = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            };

            var settingsBtn = new System.Windows.Controls.Button
            {
                Content = "Mở Cài đặt",
                Padding = new Thickness(14, 8, 14, 8),
                Margin = new Thickness(0, 0, 10, 0),
                Background = Brushes.White,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x33)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE1)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            settingsBtn.Click += (_, _) =>
            {
                OpenSettingsAfterClose = true;
                Close();
            };

            var startBtn = new System.Windows.Controls.Button
            {
                Content = "Bắt đầu sử dụng",
                Padding = new Thickness(18, 8, 18, 8),
                Background = new SolidColorBrush(Color.FromRgb(0x00, 0x47, 0xAB)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            startBtn.Click += (_, _) => Close();

            btnRow.Children.Add(settingsBtn);
            btnRow.Children.Add(startBtn);
            root.Children.Add(btnRow);

            Content = root;
        }

        private static UIElement CreateTipItem(string title, string desc, bool isLast = false)
        {
            var sp = new StackPanel
            {
                Margin = new Thickness(0, 0, 0, isLast ? 0 : 12)
            };

            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x33)),
                TextWrapping = TextWrapping.Wrap
            });

            sp.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x52, 0x60, 0x6D)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });

            return sp;
        }
    }
}
