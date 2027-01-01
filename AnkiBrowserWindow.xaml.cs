using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;

namespace ContextTranslateDesktop
{
    public partial class AnkiBrowserWindow : Window
    {
        private readonly ContextStore _store;
        private readonly List<AnkiCardItem> _allCards;
        private string _selectedLang = "Tất cả";

        public AnkiBrowserWindow(ContextStore store)
        {
            InitializeComponent();
            _store = store;
            _allCards = _store.ReadAnkiCards();
            RenderAll();
        }

        private void RenderAll()
        {
            RenderLangChips();
            RenderCards();
        }

        private void RenderLangChips()
        {
            LangChipsPanel.Children.Clear();
            var langs = new List<string> { "Tất cả" };
            langs.AddRange(_allCards.Select(c => c.Language).Distinct());
            if (!langs.Contains(_selectedLang)) _selectedLang = "Tất cả";

            foreach (var lang in langs)
            {
                int count = lang == "Tất cả" ? _allCards.Count : _allCards.Count(c => c.Language == lang);
                bool active = lang == _selectedLang;
                var btn = new System.Windows.Controls.Button
                {
                    Content = $"{lang} ({count})",
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 6, 6),
                    Background = new SolidColorBrush(active ? Color.FromRgb(0x00, 0x47, 0xAB) : Color.FromRgb(0xEE, 0xF4, 0xFF)),
                    Foreground = new SolidColorBrush(active ? Colors.White : Color.FromRgb(0x00, 0x47, 0xAB)),
                    BorderThickness = new Thickness(0),
                    FontSize = 11.5,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                btn.Click += (_, _) =>
                {
                    _selectedLang = lang;
                    RenderAll();
                };
                LangChipsPanel.Children.Add(btn);
            }
        }

        private void RenderCards()
        {
            CardsPanel.Children.Clear();
            string q = SearchBox.Text.Trim().ToLowerInvariant();
            var filtered = _allCards
                .Where(c => _selectedLang == "Tất cả" || c.Language == _selectedLang)
                .Where(c => string.IsNullOrEmpty(q) ||
                            c.Word.ToLowerInvariant().Contains(q) ||
                            c.Sentence.ToLowerInvariant().Contains(q) ||
                            c.BackPlain.ToLowerInvariant().Contains(q))
                .ToList();

            CountText.Text = $"{filtered.Count} thẻ";

            if (filtered.Count == 0)
            {
                CardsPanel.Children.Add(new TextBlock
                {
                    Text = "Chưa có thẻ Anki nào khớp.",
                    Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    Margin = new Thickness(0, 28, 0, 0)
                });
                return;
            }

            foreach (var card in filtered)
            {
                var border = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 6, 8),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                var dock = new DockPanel();
                var delBtn = new System.Windows.Controls.Button
                {
                    Content = "✕",
                    Width = 28,
                    Height = 28,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C)),
                    FontWeight = FontWeights.Bold,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                delBtn.Click += (_, _) =>
                {
                    _allCards.Remove(card);
                    _store.RewriteAnkiCards(_allCards);
                    RenderAll();
                };
                DockPanel.SetDock(delBtn, Dock.Right);
                dock.Children.Add(delBtn);

                var stack = new StackPanel();
                stack.Children.Add(new TextBlock
                {
                    Text = card.Word,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0x47, 0xAB)),
                    FontWeight = FontWeights.Bold,
                    FontSize = 13.5,
                    TextWrapping = TextWrapping.Wrap
                });
                stack.Children.Add(new TextBlock
                {
                    Text = card.BackPlain,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55)),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
                dock.Children.Add(stack);

                border.Child = dock;
                CardsPanel.Children.Add(border);
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RenderCards();

        private void ClearAll_Click(object sender, RoutedEventArgs e)
        {
            if (_allCards.Count == 0) return;
            var res = System.Windows.MessageBox.Show("Xóa toàn bộ thẻ Anki đã lưu?", "Xác nhận", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res == MessageBoxResult.Yes)
            {
                _allCards.Clear();
                _store.RewriteAnkiCards(_allCards);
                RenderAll();
            }
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            var exportItems = _allCards
                .Where(c => _selectedLang == "Tất cả" || c.Language == _selectedLang)
                .ToList();

            if (exportItems.Count == 0)
            {
                System.Windows.MessageBox.Show("Không có thẻ nào để xuất.");
                return;
            }

            _store.RewriteAnkiCards(_allCards);

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Anki TSV (*.tsv)|*.tsv",
                FileName = $"ContextTranslate_Anki_{DateTime.Now:yyyyMMdd_HHmm}.tsv"
            };
            if (dlg.ShowDialog() == true)
            {
                _store.WriteAnkiFile(dlg.FileName, exportItems);
                System.Windows.MessageBox.Show($"Đã xuất {exportItems.Count} thẻ Anki thành công!");
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
