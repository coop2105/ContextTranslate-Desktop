using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Microsoft.Win32;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace ContextTranslateDesktop
{
    public enum AiProvider
    {
        Auto,
        Gemini,
        OpenAI,
        OpenRouter,
        Groq,
        DeepSeek,
        Claude,
        XAI,
        Custom
    }

    public static class AiProviderExtensions
    {
        public static string ToDisplayName(this AiProvider p) => p switch
        {
            AiProvider.Auto => "Tự động nhận diện",
            AiProvider.Gemini => "Google Gemini",
            AiProvider.OpenAI => "OpenAI",
            AiProvider.OpenRouter => "OpenRouter",
            AiProvider.Groq => "Groq",
            AiProvider.DeepSeek => "DeepSeek",
            AiProvider.Claude => "Anthropic Claude",
            AiProvider.XAI => "xAI (Grok)",
            AiProvider.Custom => "Tùy chỉnh (OpenAI-compatible)",
            _ => "Tự động nhận diện"
        };
    }

    public static class StartupHelper
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "ContextTranslateDesktop";

        public static void SetStartWithWindows(bool enable)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
                if (key == null) return;
                if (enable)
                {
                    string? exePath = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exePath))
                        key.SetValue(AppName, $"\"{exePath}\" --background");
                }
                else
                {
                    key.DeleteValue(AppName, false);
                }
            }
            catch { }
        }
    }

    public class CustomFontItem
    {
        public string DisplayName { get; set; } = "";
        public string FamilyName { get; set; } = "";
        public string FileName { get; set; } = "";
    }

    public class AppSettings
    {
        public string ApiKey { get; set; } = "";
        public AiProvider Provider { get; set; } = AiProvider.Auto;
        public string CustomBaseUrl { get; set; } = "";
        public string CustomModel { get; set; } = "";
        public bool UseFreeTranslation { get; set; } = false;
        public bool AutoTranslate { get; set; } = true;
        public string SourceLang { get; set; } = "Tiếng Anh";
        public string TargetLang { get; set; } = "Tiếng Việt";
        public string HotkeyKey { get; set; } = "X";
        public bool HotkeyAlt { get; set; } = true;
        public bool HotkeyCtrl { get; set; } = false;
        public bool HotkeyShift { get; set; } = false;
        public bool EnableDoubleCopy { get; set; } = true;
        public string OcrHotkeyKey { get; set; } = "X";
        public bool OcrHotkeyAlt { get; set; } = false;
        public bool OcrHotkeyCtrl { get; set; } = true;
        public bool OcrHotkeyShift { get; set; } = true;
        public bool UseGeminiVisionOcr { get; set; } = false;
        public string FontFamily { get; set; } = "Segoe UI";
        public double FontSize { get; set; } = 13.5;
        public List<CustomFontItem> CustomFonts { get; set; } = new();
        public bool EnableSynonyms { get; set; } = true;
        public bool StartWithWindows { get; set; } = false;
        /// <summary>"ask" | "background" | "quit"</summary>
        public string CloseAction { get; set; } = "ask";

        public bool IsUsingFreeEffective() =>
            string.IsNullOrWhiteSpace(ApiKey) || UseFreeTranslation;

        public string GetHotkeyDisplay()
        {
            var parts = new List<string>();
            if (HotkeyCtrl) parts.Add("Ctrl");
            if (HotkeyAlt) parts.Add("Alt");
            if (HotkeyShift) parts.Add("Shift");
            parts.Add(string.IsNullOrWhiteSpace(HotkeyKey) ? "X" : HotkeyKey.ToUpperInvariant());
            return string.Join(" + ", parts);
        }

        public string GetOcrHotkeyDisplay()
        {
            var parts = new List<string>();
            if (OcrHotkeyCtrl) parts.Add("Ctrl");
            if (OcrHotkeyAlt) parts.Add("Alt");
            if (OcrHotkeyShift) parts.Add("Shift");
            parts.Add(string.IsNullOrWhiteSpace(OcrHotkeyKey) ? "X" : OcrHotkeyKey.ToUpperInvariant());
            return string.Join(" + ", parts);
        }
    }

    public class GlossarySet
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Content { get; set; } = "";
        public bool IsDefault { get; set; }
    }

    public class GlossaryData
    {
        public string ActiveId { get; set; } = ContextStore.DefaultGlossaryId;
        public List<GlossarySet> Sets { get; set; } = new();
    }

    public class HistoryItem
    {
        public string Source { get; set; } = "";
        public string Translated { get; set; } = "";
    }

    public class AnkiCardItem
    {
        public string Word { get; set; } = "";
        public string Sentence { get; set; } = "";
        public string BackPlain { get; set; } = "";
        public string RawFrontHtml { get; set; } = "";
        public string RawBackHtml { get; set; } = "";
        public string Language { get; set; } = "Tiếng Anh";
    }

    public class TranslationResult
    {
        public string Translation { get; set; } = "";
        public List<string> Synonyms { get; set; } = new();
        public string ModelUsed { get; set; } = "";
        public bool FromCache { get; set; }
    }

    public class ContextStore
    {
        public const int MaxGlossarySets = 10;
        public const int MaxHistory = 50;
        public const string DefaultGlossaryId = "default_preset";
        public const string DefaultGlossaryName = "Đề xuất mặc định (Truyện / Manga)";

        private const string DefaultGlossaryContent =
            "I / me -> tôi / tao / ta (theo vai vế nhân vật)\n" +
            "you -> cậu / bạn / anh / em / mày (theo ngữ cảnh)\n" +
            "he / him -> hắn / anh ta / cậu ấy / ông ta\n" +
            "she / her -> cô ấy / cô ta / bà ta\n" +
            "we / us -> chúng tôi / chúng ta / bọn tao\n" +
            "they / them -> họ / bọn họ / bọn chúng\n" +
            "san / kun / chan -> giữ tự nhiên hoặc đổi theo vai vế\n" +
            "senpai -> tiền bối / đàn anh / đàn chị\n" +
            "sensei -> thầy / cô / bác sĩ";

        public static readonly string[] Languages =
        {
            "Tiếng Việt",
            "Tiếng Anh",
            "Tiếng Nhật",
            "Tiếng Hàn",
            "Tiếng Trung",
            "Tiếng Tây Ban Nha",
            "Tiếng Đức",
            "Tiếng Pháp",
            "Tiếng Bồ Đào Nha",
            "Tiếng Ý",
            "Tiếng Indonesia"
        };

        public static string GetLangCode(string displayName) => displayName switch
        {
            "Tiếng Việt" => "vi",
            "Tiếng Anh" => "en",
            "Tiếng Nhật" => "ja",
            "Tiếng Hàn" => "ko",
            "Tiếng Trung" => "zh-CN",
            "Tiếng Tây Ban Nha" => "es",
            "Tiếng Đức" => "de",
            "Tiếng Pháp" => "fr",
            "Tiếng Bồ Đào Nha" => "pt",
            "Tiếng Ý" => "it",
            "Tiếng Indonesia" => "id",
            _ => "auto"
        };

        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
        private static readonly Regex BrRegex = new(@"<br\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex VietCharRegex = new(@"[ăâđêôơưĂÂĐÊÔƠƯàáảãạằắẳẵặầấẩẫậèéẻẽẹềếểễệìíỉĩịòóỏõọồốổỗộờớởỡợùúủũụừứửữựỳýỷỹỵ]", RegexOptions.Compiled);
        private static readonly Regex JpCharRegex = new(@"[\u3040-\u30FF]", RegexOptions.Compiled);
        private static readonly Regex KrCharRegex = new(@"[\uAC00-\uD7AF\u1100-\u11FF]", RegexOptions.Compiled);
        private static readonly Regex CjkCharRegex = new(@"[\u4E00-\u9FFF]", RegexOptions.Compiled);

        public string DataDir { get; }
        public string FontsDir => Path.Combine(DataDir, "fonts");
        public string SettingsPath => Path.Combine(DataDir, "settings.json");
        public string GlossariesPath => Path.Combine(DataDir, "glossaries.json");
        public string HistoryPath => Path.Combine(DataDir, "history.json");
        public string AnkiFilePath => Path.Combine(DataDir, "lens_anki_cards.tsv");

        public AppSettings Settings { get; private set; } = new();
        public GlossaryData Glossaries { get; private set; } = new();
        public List<HistoryItem> History { get; private set; } = new();

        public ContextStore()
        {
            DataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ContextTranslate"
            );
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(FontsDir);
            LoadAll();
        }

        public void LoadAll()
        {
            Settings = LoadJson<AppSettings>(SettingsPath) ?? new AppSettings();
            Settings.CustomFonts ??= new List<CustomFontItem>();
            Glossaries = LoadJson<GlossaryData>(GlossariesPath) ?? new GlossaryData();
            History = LoadJson<List<HistoryItem>>(HistoryPath) ?? new List<HistoryItem>();
            EnsureDefaultGlossary();
        }

        public CustomFontItem AddCustomFont(string sourceFilePath)
        {
            Directory.CreateDirectory(FontsDir);
            string fileName = Path.GetFileName(sourceFilePath);
            string destPath = Path.Combine(FontsDir, fileName);

            if (!string.Equals(Path.GetFullPath(sourceFilePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                File.Copy(sourceFilePath, destPath, overwrite: true);

            string familyName = Path.GetFileNameWithoutExtension(fileName);
            try
            {
                var gt = new GlyphTypeface(new Uri(destPath));
                string? detected = gt.FamilyNames.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                if (!string.IsNullOrWhiteSpace(detected))
                    familyName = detected.Trim();
            }
            catch { }

            string displayName = $"{familyName} (tùy chỉnh)";
            var existing = Settings.CustomFonts.FirstOrDefault(f =>
                string.Equals(f.FileName, fileName, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                existing.FamilyName = familyName;
                existing.DisplayName = displayName;
                return existing;
            }

            var item = new CustomFontItem
            {
                DisplayName = displayName,
                FamilyName = familyName,
                FileName = fileName
            };
            Settings.CustomFonts.Add(item);
            return item;
        }

        public void RemoveCustomFont(string displayName)
        {
            var item = Settings.CustomFonts.FirstOrDefault(f => f.DisplayName == displayName);
            if (item == null) return;
            Settings.CustomFonts.Remove(item);
            try
            {
                string path = Path.Combine(FontsDir, item.FileName);
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }

        public MediaFontFamily GetSelectedFontFamily()
        {
            string selected = Settings.FontFamily;
            var custom = Settings.CustomFonts?.FirstOrDefault(f =>
                f.DisplayName == selected || f.FamilyName == selected || f.FileName == selected);

            if (custom != null)
            {
                string fullPath = Path.Combine(FontsDir, custom.FileName);
                if (File.Exists(fullPath))
                {
                    try
                    {
                        string dirUri = new Uri(FontsDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).AbsoluteUri;
                        return new MediaFontFamily(new Uri(dirUri), $"./#{custom.FamilyName}");
                    }
                    catch { }
                }
            }

            try
            {
                return new MediaFontFamily(string.IsNullOrWhiteSpace(selected) ? "Segoe UI" : selected);
            }
            catch
            {
                return new MediaFontFamily("Segoe UI");
            }
        }

        public void SaveSettings(bool updateStartup = false)
        {
            SaveJson(SettingsPath, Settings);
            if (updateStartup)
                StartupHelper.SetStartWithWindows(Settings.StartWithWindows);
        }

        public void SaveGlossaries()
        {
            EnsureDefaultGlossary();
            SaveJson(GlossariesPath, Glossaries);
        }

        public void SaveHistory() => SaveJson(HistoryPath, History);

        public void ClearHistory()
        {
            History.Clear();
            SaveHistory();
        }

        public void EnsureDefaultGlossary()
        {
            if (Glossaries.Sets == null) Glossaries.Sets = new List<GlossarySet>();
            if (!Glossaries.Sets.Any(s => s.IsDefault))
                Glossaries.Sets.Insert(0, CreateDefaultPreset());
            if (!Glossaries.Sets.Any(s => s.Id == Glossaries.ActiveId))
                Glossaries.ActiveId = Glossaries.Sets.First().Id;
        }

        public GlossarySet GetActiveGlossary()
        {
            EnsureDefaultGlossary();
            return Glossaries.Sets.FirstOrDefault(s => s.Id == Glossaries.ActiveId) ?? Glossaries.Sets.First();
        }

        public void ResetDefaultGlossary()
        {
            int idx = Glossaries.Sets.FindIndex(s => s.IsDefault);
            if (idx >= 0) Glossaries.Sets[idx] = CreateDefaultPreset();
            else Glossaries.Sets.Insert(0, CreateDefaultPreset());
            SaveGlossaries();
        }

        public void AddHistory(string source, string translated)
        {
            string s = source.Replace("\r", " ").Replace("\n", " ").Trim();
            string t = translated.Replace("\r", " ").Replace("\n", " ").Trim();
            if (string.IsNullOrEmpty(s) || string.IsNullOrEmpty(t)) return;
            if (History.Count > 0 && History[^1].Source == s) return;

            History.Add(new HistoryItem { Source = s, Translated = t });
            while (History.Count > MaxHistory)
                History.RemoveAt(0);
            SaveHistory();
        }

        public string BuildContextPrompt()
        {
            var sb = new StringBuilder();
            string g = GetActiveGlossary().Content.Trim();
            if (!string.IsNullOrEmpty(g))
            {
                sb.AppendLine("Glossary:");
                sb.AppendLine(g.Length > 400 ? g[..400] : g);
                sb.AppendLine();
            }
            if (History.Count > 0)
            {
                sb.AppendLine("Context:");
                foreach (var h in History.TakeLast(5))
                {
                    string hs = h.Source.Length > 60 ? h.Source[..60] : h.Source;
                    string ht = h.Translated.Length > 60 ? h.Translated[..60] : h.Translated;
                    sb.Append("- ").Append(hs).Append("=>").Append(ht).AppendLine();
                }
                sb.AppendLine();
            }
            return sb.ToString();
        }

        public void AppendAnkiCard(string frontText, string backText, List<string>? synonyms = null)
        {
            if (!File.Exists(AnkiFilePath))
                File.WriteAllText(AnkiFilePath, "#separator:tab\n#html:true\n", Encoding.UTF8);

            string frontHtml = EscapeHtml(frontText).Replace("\r\n", "<br>").Replace("\n", "<br>").Replace("\t", " ");
            string backHtml = $"<b>{EscapeHtml(backText).Replace("\r\n", "<br>").Replace("\n", "<br>").Replace("\t", " ")}</b>";
            if (synonyms != null && synonyms.Count > 0)
            {
                string synEsc = EscapeHtml(string.Join(", ", synonyms));
                backHtml += $"<br><i>Đồng nghĩa: {synEsc}</i>";
            }
            File.AppendAllText(AnkiFilePath, $"{frontHtml}\t{backHtml}\n", Encoding.UTF8);
        }

        public List<AnkiCardItem> ReadAnkiCards()
        {
            var list = new List<AnkiCardItem>();
            if (!File.Exists(AnkiFilePath)) return list;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var line in File.ReadLines(AnkiFilePath, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                var parts = line.Split('\t');
                if (parts.Length < 2) continue;

                string frontHtml = parts[0].Trim();
                string backHtml = parts[1].Trim();
                if (string.IsNullOrEmpty(frontHtml)) continue;
                if (!seen.Add($"{frontHtml}|{backHtml}")) continue;

                var fLines = BrRegex.Split(frontHtml, 2);
                string word = UnescapeHtml(TagRegex.Replace(fLines[0], "")).Trim();
                string sentence = fLines.Length > 1
                    ? UnescapeHtml(TagRegex.Replace(fLines[1], "")).Trim()
                    : word;

                var bLines = BrRegex.Split(backHtml);
                string backPlain = string.Join("\n", bLines.Select(x => UnescapeHtml(TagRegex.Replace(x, "")).Trim()).Where(x => !string.IsNullOrEmpty(x)));

                list.Add(new AnkiCardItem
                {
                    Word = word,
                    Sentence = sentence,
                    BackPlain = backPlain,
                    RawFrontHtml = frontHtml,
                    RawBackHtml = backHtml,
                    Language = DetectLanguage(sentence)
                });
            }
            return list;
        }

        public void WriteAnkiFile(string path, IEnumerable<AnkiCardItem> cards)
        {
            var sb = new StringBuilder();
            sb.Append("#separator:tab\n#html:true\n");
            foreach (var c in cards)
            {
                sb.Append(c.RawFrontHtml.Replace("\t", " "))
                  .Append('\t')
                  .Append(c.RawBackHtml.Replace("\t", " "))
                  .Append('\n');
            }
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        public void RewriteAnkiCards(IEnumerable<AnkiCardItem> cards) => WriteAnkiFile(AnkiFilePath, cards);

        public string DetectLanguage(string text)
        {
            if (JpCharRegex.IsMatch(text)) return "Tiếng Nhật";
            if (KrCharRegex.IsMatch(text)) return "Tiếng Hàn";
            if (CjkCharRegex.IsMatch(text)) return "Tiếng Trung";
            if (VietCharRegex.IsMatch(text)) return "Tiếng Việt";
            return Settings.SourceLang is "Tiếng Anh" or "Tiếng Tây Ban Nha" or "Tiếng Đức" or "Tiếng Pháp" or "Tiếng Bồ Đào Nha" or "Tiếng Ý" or "Tiếng Indonesia"
                ? Settings.SourceLang
                : "Tiếng Anh";
        }

        private static GlossarySet CreateDefaultPreset() => new()
        {
            Id = DefaultGlossaryId,
            Name = DefaultGlossaryName,
            Content = DefaultGlossaryContent,
            IsDefault = true
        };

        private static T? LoadJson<T>(string path)
        {
            try
            {
                if (!File.Exists(path)) return default;
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch { return default; }
        }

        private static void SaveJson<T>(string path, T data)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOpts), Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
        }

        public static string EscapeHtml(string s) =>
            s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        public static string UnescapeHtml(string s) =>
            s.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&");
    }
}
