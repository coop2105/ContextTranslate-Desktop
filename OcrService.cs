using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using Rect = System.Windows.Rect;

namespace ContextTranslateDesktop
{
    public sealed record OcrLineItem(string Text, Rect Bounds);

    public sealed record OcrVisionBlock(string OriginalText, string TranslatedText, Rect Bounds);

    public static class OcrService
    {
        private static readonly HttpClient SharedHttp = new()
        {
            Timeout = TimeSpan.FromSeconds(25)
        };

        /// <summary>
        /// Windows OCR đã tối ưu: phóng to 2x + chuyển ảnh xám + tăng tương phản nhẹ
        /// để bắt chữ nghiêng / chữ nhỏ trong truyện tranh tốt hơn mà vẫn chạy offline, miễn phí.
        /// </summary>
        public static async Task<List<OcrLineItem>> RecognizeLinesFromPngAsync(byte[] pngBytes)
        {
            if (pngBytes == null || pngBytes.Length == 0)
                return new List<OcrLineItem>();

            var (processedBytes, scaleFactor) = PreprocessForWindowsOcr(pngBytes);

            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(processedBytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
            }
            stream.Seek(0);

            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied);

            var engine = OcrEngine.TryCreateFromUserProfileLanguages()
                         ?? OcrEngine.TryCreateFromLanguage(new Language("en"));

            if (engine == null)
                throw new InvalidOperationException("Không tìm thấy gói ngôn ngữ Windows OCR nào trên máy.");

            var result = await engine.RecognizeAsync(softwareBitmap);
            var lines = new List<OcrLineItem>();

            foreach (var line in result.Lines)
            {
                if (line.Words.Count == 0 || string.IsNullOrWhiteSpace(line.Text))
                    continue;

                double minX = double.MaxValue;
                double minY = double.MaxValue;
                double maxX = double.MinValue;
                double maxY = double.MinValue;

                foreach (var w in line.Words)
                {
                    var b = w.BoundingRect;
                    if (b.X < minX) minX = b.X;
                    if (b.Y < minY) minY = b.Y;
                    if (b.X + b.Width > maxX) maxX = b.X + b.Width;
                    if (b.Y + b.Height > maxY) maxY = b.Y + b.Height;
                }

                if (maxX <= minX || maxY <= minY) continue;

                // Quy đổi tọa độ ngược lại kích thước ảnh gốc
                double x = minX / scaleFactor;
                double y = minY / scaleFactor;
                double width = (maxX - minX) / scaleFactor;
                double height = (maxY - minY) / scaleFactor;

                lines.Add(new OcrLineItem(line.Text.Trim(), new Rect(x, y, width, height)));
            }

            return lines;
        }

        private static (byte[] PngBytes, double ScaleFactor) PreprocessForWindowsOcr(byte[] rawPng)
        {
            try
            {
                using var msIn = new MemoryStream(rawPng);
                using var srcBmp = new Bitmap(msIn);

                int srcW = srcBmp.Width;
                int srcH = srcBmp.Height;
                if (srcW < 4 || srcH < 4)
                    return (rawPng, 1.0);

                // Phóng to 2x nếu ảnh chưa quá lớn (giữ cạnh lớn nhất <= 3200px)
                int maxDim = Math.Max(srcW, srcH);
                double scale = maxDim <= 1600 ? 2.0 : (maxDim <= 2400 ? 1.5 : 1.0);
                int dstW = Math.Max(1, (int)Math.Round(srcW * scale));
                int dstH = Math.Max(1, (int)Math.Round(srcH * scale));

                using var dstBmp = new Bitmap(dstW, dstH, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(dstBmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.Clear(Color.White);

                    // Chuyển sang ảnh xám + tăng tương phản nhẹ (1.25x)
                    float c = 1.25f;
                    float t = 0.5f * (1.0f - c);
                    var colorMatrix = new ColorMatrix(new float[][]
                    {
                        new float[] { 0.299f * c, 0.299f * c, 0.299f * c, 0, 0 },
                        new float[] { 0.587f * c, 0.587f * c, 0.587f * c, 0, 0 },
                        new float[] { 0.114f * c, 0.114f * c, 0.114f * c, 0, 0 },
                        new float[] { 0,          0,          0,          1, 0 },
                        new float[] { t,          t,          t,          0, 1 }
                    });

                    using var attrs = new ImageAttributes();
                    attrs.SetColorMatrix(colorMatrix);
                    g.DrawImage(srcBmp, new Rectangle(0, 0, dstW, dstH), 0, 0, srcW, srcH, GraphicsUnit.Pixel, attrs);
                }

                using var msOut = new MemoryStream();
                dstBmp.Save(msOut, ImageFormat.Png);
                return (msOut.ToArray(), scale);
            }
            catch
            {
                return (rawPng, 1.0);
            }
        }

        /// <summary>
        /// Tùy chọn Gemini Vision OCR: nén ảnh JPEG (<= 1600px, quality 80%) rồi gửi lên Gemini
        /// để đọc và dịch thẳng từng bóng thoại (rất chuẩn cho font truyện tranh nghiêng / cách điệu).
        /// </summary>
        public static async Task<List<OcrVisionBlock>> RecognizeAndTranslateWithGeminiAsync(
            byte[] pngBytes,
            string apiKey,
            string targetLang,
            string contextPrompt = "")
        {
            if (pngBytes == null || pngBytes.Length == 0 || string.IsNullOrWhiteSpace(apiKey))
                return new List<OcrVisionBlock>();

            var (jpegBytes, origW, origH) = CompressToJpeg(pngBytes, maxDimension: 1600, quality: 80L);
            string base64 = Convert.ToBase64String(jpegBytes);

            var promptSb = new StringBuilder();
            promptSb.AppendLine($"Read every speech bubble, caption box, and text block in this image and translate each block into {targetLang}.");
            promptSb.AppendLine("Return ONLY a valid JSON array (no markdown, no explanation). Each element must be:");
            promptSb.AppendLine("{\"original\": \"...\", \"translated\": \"...\", \"box_2d\": [ymin, xmin, ymax, xmax]}");
            promptSb.AppendLine("where box_2d uses normalized integer coordinates from 0 to 1000 relative to the FULL image dimensions.");
            promptSb.AppendLine("IMPORTANT for alignment: set box_2d to cover the ENTIRE inner white background area inside each speech bubble or caption box border (not just the tight text lines), so the translated overlay completely covers the original text.");
            promptSb.AppendLine("Group all lines belonging to the same speech bubble or caption box into ONE element. Skip pure decorative sound effects unless readable.");
            if (!string.IsNullOrWhiteSpace(contextPrompt))
            {
                promptSb.AppendLine();
                promptSb.AppendLine(contextPrompt.Trim());
            }

            string url = $"https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent?key={Uri.EscapeDataString(apiKey.Trim())}";
            var payload = new
            {
                contents = new[]
                {
                    new
                    {
                        parts = new object[]
                        {
                            new { text = promptSb.ToString() },
                            new
                            {
                                inline_data = new
                                {
                                    mime_type = "image/jpeg",
                                    data = base64
                                }
                            }
                        }
                    }
                },
                generationConfig = new
                {
                    temperature = 0.2,
                    responseMimeType = "application/json"
                }
            };

            string jsonBody = JsonSerializer.Serialize(payload);
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json")
            };

            using var resp = await SharedHttp.SendAsync(req);
            string respText = await resp.Content.ReadAsStringAsync();
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"Gemini Vision lỗi ({(int)resp.StatusCode}).");

            using var doc = JsonDocument.Parse(respText);
            if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
                return new List<OcrVisionBlock>();

            string? rawJson = candidates[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("text")
                .GetString();

            if (string.IsNullOrWhiteSpace(rawJson))
                return new List<OcrVisionBlock>();

            rawJson = Regex.Replace(rawJson.Trim(), @"^```(?:json)?\s*|\s*```$", "", RegexOptions.IgnoreCase).Trim();

            var blocks = new List<OcrVisionBlock>();
            using var arrDoc = JsonDocument.Parse(rawJson);
            if (arrDoc.RootElement.ValueKind != JsonValueKind.Array)
                return blocks;

            foreach (var el in arrDoc.RootElement.EnumerateArray())
            {
                string orig = el.TryGetProperty("original", out var oProp) ? (oProp.GetString() ?? "").Trim() : "";
                string trans = el.TryGetProperty("translated", out var tProp) ? (tProp.GetString() ?? "").Trim() : "";
                if (string.IsNullOrWhiteSpace(trans) || !el.TryGetProperty("box_2d", out var boxProp) || boxProp.GetArrayLength() != 4)
                    continue;

                double ymin = boxProp[0].GetDouble();
                double xmin = boxProp[1].GetDouble();
                double ymax = boxProp[2].GetDouble();
                double xmax = boxProp[3].GetDouble();

                double x = Math.Clamp(xmin, 0, 1000) / 1000.0 * origW;
                double y = Math.Clamp(ymin, 0, 1000) / 1000.0 * origH;
                double w = Math.Max(16, (Math.Clamp(xmax, 0, 1000) - Math.Clamp(xmin, 0, 1000)) / 1000.0 * origW);
                double h = Math.Max(16, (Math.Clamp(ymax, 0, 1000) - Math.Clamp(ymin, 0, 1000)) / 1000.0 * origH);

                blocks.Add(new OcrVisionBlock(orig, trans, new Rect(x, y, w, h)));
            }

            return blocks.OrderBy(b => b.Bounds.Top).ThenBy(b => b.Bounds.Left).ToList();
        }

        private static (byte[] JpegBytes, int OrigW, int OrigH) CompressToJpeg(byte[] pngBytes, int maxDimension, long quality)
        {
            using var msIn = new MemoryStream(pngBytes);
            using var src = new Bitmap(msIn);
            int origW = src.Width;
            int origH = src.Height;

            int maxSide = Math.Max(origW, origH);
            double scale = maxSide > maxDimension ? (double)maxDimension / maxSide : 1.0;
            int dstW = Math.Max(1, (int)Math.Round(origW * scale));
            int dstH = Math.Max(1, (int)Math.Round(origH * scale));

            using var dst = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.White);
                g.DrawImage(src, 0, 0, dstW, dstH);
            }

            var encoder = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var msOut = new MemoryStream();
            if (encoder != null)
            {
                using var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                dst.Save(msOut, encoder, ep);
            }
            else
            {
                dst.Save(msOut, ImageFormat.Jpeg);
            }

            return (msOut.ToArray(), origW, origH);
        }
    }
}
