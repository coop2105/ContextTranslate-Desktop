using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace ContextTranslateDesktop
{
    public partial class SettingsWindow : Window
    {
        private readonly ContextStore _store;
        private bool _keyVisible;
        private bool _loading;
        private string _editingGlossaryId = "";

        public event Action? OnSettingsSaved;

        private static readonly string[] HotkeyChoices =
            { "X", "Z", "Q", "D", "E", "R", "T", "F", "G", "S", "W", "A" };
        private static readonly string[] BuiltInFonts =
            { "Segoe UI", "Arial", "Calibri", "Times New Roman", "Consolas", "Tahoma" };

        public SettingsWindow(ContextStore store)
        {
            InitializeComponent();
            _store = store;
            LoadUi();
        }

        private void LoadUi()
        {
            _loading = true;
            var s = _store.Settings;

            StartWithWindowsCheck.IsChecked = s.StartWithWindows;
            CloseActionCombo.SelectedIndex = s.CloseAction switch
            {
                "background" => 1,
                "quit" => 2,
                _ => 0
            };

            UseFreeCheck.IsChecked = s.UseFreeTranslation;
            ProviderCombo.ItemsSource = Enum.GetValues<AiProvider>().Select(p => p.ToDisplayName()).ToList();
            ProviderCombo.SelectedIndex = (int)s.Provider;
            CustomAiPanel.Visibility = s.Provider == AiProvider.Custom ? Visibility.Visible : Visibility.Collapsed;

            ApiKeyPasswordBox.Password = s.ApiKey;
            ApiKeyTextBox.Text = s.ApiKey;
            CustomBaseUrlBox.Text = s.CustomBaseUrl;
            CustomModelBox.Text = s.CustomModel;

            SourceLangCombo.ItemsSource = ContextStore.Languages;
            TargetLangCombo.ItemsSource = ContextStore.Languages;
            SourceLangCombo.SelectedItem = s.SourceLang;
            TargetLangCombo.SelectedItem = s.TargetLang;

            ModCtrlCheck.IsChecked = s.HotkeyCtrl;
            ModAltCheck.IsChecked = s.HotkeyAlt;
            ModShiftCheck.IsChecked = s.HotkeyShift;
            HotkeyKeyCombo.ItemsSource = HotkeyChoices;
            HotkeyKeyCombo.SelectedItem = HotkeyChoices.Contains(s.HotkeyKey.ToUpperInvariant()) ? s.HotkeyKey.ToUpperInvariant() : "X";

            EnableDoubleCopyCheck.IsChecked = s.EnableDoubleCopy;
            UseGeminiVisionOcrCheck.IsChecked = s.UseGeminiVisionOcr;

            OcrCtrlCheck.IsChecked = s.OcrHotkeyCtrl;
            OcrAltCheck.IsChecked = s.OcrHotkeyAlt;
            OcrShiftCheck.IsChecked = s.OcrHotkeyShift;
            OcrKeyCombo.ItemsSource = HotkeyChoices;
            OcrKeyCombo.SelectedItem = HotkeyChoices.Contains(s.OcrHotkeyKey.ToUpperInvariant()) ? s.OcrHotkeyKey.ToUpperInvariant() : "X";

            AutoTranslateCheck.IsChecked = s.AutoTranslate;
            SynonymsCheck.IsChecked = s.EnableSynonyms;

            RefreshFontCombo(s.FontFamily);
            FontSizeSlider.Value = Math.Clamp(s.FontSize, 11, 22);
            FontSizeLabel.Text = $"Cỡ chữ: {FontSizeSlider.Value:0.#}";

            RefreshGlossaryList();
            _loading = false;
        }

        private void RefreshFontCombo(string selectedFont)
        {
            var items = new List<string>(BuiltInFonts);
            foreach (var cf in _store.Settings.CustomFonts)
            {
                if (!items.Contains(cf.DisplayName))
                    items.Add(cf.DisplayName);
            }
            FontCombo.ItemsSource = items;
            FontCombo.SelectedItem = items.Contains(selectedFont) ? selectedFont : "Segoe UI";
            UpdateRemoveFontVisibility();
        }

        private void UpdateRemoveFontVisibility()
        {
            string sel = FontCombo.SelectedItem?.ToString() ?? "";
            bool isCustom = _store.Settings.CustomFonts.Any(f => f.DisplayName == sel);
            RemoveFontBtn.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        }

        private void FontCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            UpdateRemoveFontVisibility();
        }

        private void AddFont_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new WpfOpenFileDialog
            {
                Title = "Chọn file font (.ttf hoặc .otf)",
                Filter = "Font files (*.ttf;*.otf)|*.ttf;*.otf|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var added = _store.AddCustomFont(dlg.FileName);
                _loading = true;
                RefreshFontCombo(added.DisplayName);
                _loading = false;
                _store.SaveSettings();
                System.Windows.MessageBox.Show(
                    $"Đã thêm font \"{added.FamilyName}\". Bấm \"Lưu cài đặt\" để áp dụng ngay.",
                    "ContextTranslate",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Không thể thêm font: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RemoveFont_Click(object sender, RoutedEventArgs e)
        {
            string sel = FontCombo.SelectedItem?.ToString() ?? "";
            if (string.IsNullOrEmpty(sel)) return;
            _store.RemoveCustomFont(sel);
            _loading = true;
            RefreshFontCombo("Segoe UI");
            _loading = false;
            _store.Settings.FontFamily = "Segoe UI";
            _store.SaveSettings();
        }

        private void RefreshGlossaryList()
        {
            _store.EnsureDefaultGlossary();
            GlossaryCombo.ItemsSource = _store.Glossaries.Sets.Select(g => g.Name).ToList();
            int idx = _store.Glossaries.Sets.FindIndex(g => g.Id == _store.Glossaries.ActiveId);
            if (idx < 0) idx = 0;
            GlossaryCombo.SelectedIndex = idx;
            var active = _store.Glossaries.Sets[idx];
            _editingGlossaryId = active.Id;
            GlossaryContentBox.Text = active.Content;
        }

        private void SaveCurrentGlossaryBuffer()
        {
            var set = _store.Glossaries.Sets.FirstOrDefault(g => g.Id == _editingGlossaryId);
            if (set != null) set.Content = GlossaryContentBox.Text;
        }

        private void GlossaryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || GlossaryCombo.SelectedIndex < 0) return;
            SaveCurrentGlossaryBuffer();
            var picked = _store.Glossaries.Sets[GlossaryCombo.SelectedIndex];
            _store.Glossaries.ActiveId = picked.Id;
            _editingGlossaryId = picked.Id;
            GlossaryContentBox.Text = picked.Content;
        }

        private void NewGlossary_Click(object sender, RoutedEventArgs e)
        {
            if (_store.Glossaries.Sets.Count >= ContextStore.MaxGlossarySets)
            {
                System.Windows.MessageBox.Show($"Đã đạt giới hạn {ContextStore.MaxGlossarySets} bộ thuật ngữ.");
                return;
            }
            SaveCurrentGlossaryBuffer();
            string name = $"Bộ thuật ngữ {_store.Glossaries.Sets.Count + 1}";
            var newSet = new GlossarySet
            {
                Id = $"set_{Guid.NewGuid():N}"[..12],
                Name = name,
                Content = "",
                IsDefault = false
            };
            _store.Glossaries.Sets.Add(newSet);
            _store.Glossaries.ActiveId = newSet.Id;
            _loading = true;
            RefreshGlossaryList();
            _loading = false;
        }

        private void DeleteGlossary_Click(object sender, RoutedEventArgs e)
        {
            var active = _store.GetActiveGlossary();
            if (active.IsDefault)
            {
                System.Windows.MessageBox.Show("Không thể xóa bộ đề xuất mặc định.");
                return;
            }
            _store.Glossaries.Sets.Remove(active);
            _store.Glossaries.ActiveId = ContextStore.DefaultGlossaryId;
            _loading = true;
            RefreshGlossaryList();
            _loading = false;
        }

        private void ResetGlossary_Click(object sender, RoutedEventArgs e)
        {
            _store.ResetDefaultGlossary();
            _loading = true;
            RefreshGlossaryList();
            _loading = false;
        }

        private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            CustomAiPanel.Visibility = (AiProvider)ProviderCombo.SelectedIndex == AiProvider.Custom
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void ToggleKey_Click(object sender, RoutedEventArgs e)
        {
            _keyVisible = !_keyVisible;
            if (_keyVisible)
            {
                ApiKeyTextBox.Text = ApiKeyPasswordBox.Password;
                ApiKeyTextBox.Visibility = Visibility.Visible;
                ApiKeyPasswordBox.Visibility = Visibility.Collapsed;
                ToggleKeyBtn.Content = "Ẩn";
            }
            else
            {
                ApiKeyPasswordBox.Password = ApiKeyTextBox.Text;
                ApiKeyPasswordBox.Visibility = Visibility.Visible;
                ApiKeyTextBox.Visibility = Visibility.Collapsed;
                ToggleKeyBtn.Content = "Hiện";
            }
        }

        private void FontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (FontSizeLabel != null)
                FontSizeLabel.Text = $"Cỡ chữ: {e.NewValue:0.#}";
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            bool hkCtrl = ModCtrlCheck.IsChecked == true;
            bool hkAlt = ModAltCheck.IsChecked == true;
            bool hkShift = ModShiftCheck.IsChecked == true;
            string hkKey = HotkeyKeyCombo.SelectedItem?.ToString() ?? "X";

            bool ocrCtrl = OcrCtrlCheck.IsChecked == true;
            bool ocrAlt = OcrAltCheck.IsChecked == true;
            bool ocrShift = OcrShiftCheck.IsChecked == true;
            string ocrKey = OcrKeyCombo.SelectedItem?.ToString() ?? "X";

            if (!hkCtrl && !hkAlt && !hkShift)
            {
                System.Windows.MessageBox.Show(
                    "Phím tắt dịch nhanh cần chọn ít nhất 1 phím bổ trợ (Ctrl, Alt hoặc Shift).",
                    "ContextTranslate",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!ocrCtrl && !ocrAlt && !ocrShift)
            {
                System.Windows.MessageBox.Show(
                    "Phím tắt quét ảnh (OCR) cần chọn ít nhất 1 phím bổ trợ (Ctrl, Alt hoặc Shift).",
                    "ContextTranslate",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            bool isSameHotkey = hkCtrl == ocrCtrl && hkAlt == ocrAlt && hkShift == ocrShift &&
                                string.Equals(hkKey, ocrKey, StringComparison.OrdinalIgnoreCase);
            if (isSameHotkey)
            {
                System.Windows.MessageBox.Show(
                    "Phím tắt dịch nhanh và phím tắt quét ảnh (OCR) không được trùng nhau.",
                    "ContextTranslate",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var s = _store.Settings;
            s.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
            s.CloseAction = CloseActionCombo.SelectedIndex switch
            {
                1 => "background",
                2 => "quit",
                _ => "ask"
            };
            s.UseFreeTranslation = UseFreeCheck.IsChecked == true;
            s.Provider = (AiProvider)Math.Max(0, ProviderCombo.SelectedIndex);
            s.ApiKey = (_keyVisible ? ApiKeyTextBox.Text : ApiKeyPasswordBox.Password).Trim();
            s.CustomBaseUrl = CustomBaseUrlBox.Text.Trim();
            s.CustomModel = CustomModelBox.Text.Trim();
            s.SourceLang = SourceLangCombo.SelectedItem?.ToString() ?? "Tiếng Anh";
            s.TargetLang = TargetLangCombo.SelectedItem?.ToString() ?? "Tiếng Việt";
            s.HotkeyCtrl = hkCtrl;
            s.HotkeyAlt = hkAlt;
            s.HotkeyShift = hkShift;
            s.HotkeyKey = hkKey;
            s.EnableDoubleCopy = EnableDoubleCopyCheck.IsChecked == true;
            s.UseGeminiVisionOcr = UseGeminiVisionOcrCheck.IsChecked == true;
            s.OcrHotkeyCtrl = ocrCtrl;
            s.OcrHotkeyAlt = ocrAlt;
            s.OcrHotkeyShift = ocrShift;
            s.OcrHotkeyKey = ocrKey;
            s.AutoTranslate = AutoTranslateCheck.IsChecked == true;
            s.EnableSynonyms = SynonymsCheck.IsChecked == true;
            s.FontFamily = FontCombo.SelectedItem?.ToString() ?? "Segoe UI";
            s.FontSize = FontSizeSlider.Value;

            SaveCurrentGlossaryBuffer();
            _store.SaveSettings(updateStartup: true);
            _store.SaveGlossaries();

            OnSettingsSaved?.Invoke();
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}
