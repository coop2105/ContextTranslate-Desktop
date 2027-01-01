using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Forms;

namespace ContextTranslateDesktop
{
    /// <summary>
    /// Lớp phủ chụp màn hình tốc độ cao (dùng WinForms DoubleBuffered + GDI+ trực tiếp):
    /// - Không tạo WPF Window hay convert HBitmap (mở tức thì, giảm giật lúc bắt đầu).
    /// - Không chạy layout pass trên MouseMove (kéo khung mượt 120Hz+ gần như Snipping Tool).
    /// - Giữ nguyên chữ ký ShowDialog() trả về bool? để dùng trực tiếp với MainWindow.xaml.cs.
    /// </summary>
    public class ScreenCaptureOverlay : IDisposable
    {
        public byte[]? CapturedPngBytes { get; private set; }
        public Rect CapturedDipBounds { get; private set; }
        public double ScaleX { get; private set; } = 1.0;
        public double ScaleY { get; private set; } = 1.0;

        public bool? ShowDialog()
        {
            using var form = new FastCaptureForm();
            var dr = form.ShowDialog();
            if (dr == DialogResult.OK && form.CapturedPngBytes != null)
            {
                CapturedPngBytes = form.CapturedPngBytes;
                CapturedDipBounds = form.CapturedDipBounds;
                ScaleX = form.ScaleX;
                ScaleY = form.ScaleY;
                return true;
            }
            CapturedPngBytes = null;
            return false;
        }

        public void Dispose() { }

        private sealed class FastCaptureForm : Form
        {
            private readonly Bitmap _frozenBitmap;
            private readonly SolidBrush _dimBrush = new(Color.FromArgb(110, 0, 0, 0));
            private readonly Pen _borderPen = new(Color.FromArgb(255, 15, 94, 196), 2f);
            private readonly Font _hintFont = new("Segoe UI", 10f, System.Drawing.FontStyle.Regular);
            private readonly SolidBrush _hintBg = new(Color.FromArgb(220, 18, 28, 45));
            private readonly Rectangle _virtualScreen;

            private bool _isDragging;
            private System.Drawing.Point _startPoint;
            private Rectangle _selRect = Rectangle.Empty;

            public byte[]? CapturedPngBytes { get; private set; }
            public Rect CapturedDipBounds { get; private set; }
            public double ScaleX { get; private set; } = 1.0;
            public double ScaleY { get; private set; } = 1.0;

            public FastCaptureForm()
            {
                _virtualScreen = SystemInformation.VirtualScreen;

                // Chụp màn hình 1 lần duy nhất trực tiếp vào Bitmap 32bppPArgb (nhanh hơn khi vẽ lên màn hình)
                _frozenBitmap = new Bitmap(_virtualScreen.Width, _virtualScreen.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(_frozenBitmap))
                {
                    g.CopyFromScreen(_virtualScreen.Left, _virtualScreen.Top, 0, 0,
                        _virtualScreen.Size, CopyPixelOperation.SourceCopy);
                }

                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Bounds = _virtualScreen;
                TopMost = true;
                ShowInTaskbar = false;
                Cursor = Cursors.Cross;
                KeyPreview = true;

                // Bật DoubleBuffered + vẽ thủ công hoàn toàn để loại bỏ nhấp nháy và độ trễ
                SetStyle(
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.Opaque,
                    true);
                UpdateStyles();

                // Tính tỉ lệ DPI thực tế so với WPF DIP
                double wpfW = SystemParameters.VirtualScreenWidth;
                double wpfH = SystemParameters.VirtualScreenHeight;
                if (wpfW > 0) ScaleX = _virtualScreen.Width / wpfW;
                if (wpfH > 0) ScaleY = _virtualScreen.Height / wpfH;
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED — chống xé hình khi kéo nhanh
                    return cp;
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.DrawImageUnscaled(_frozenBitmap, 0, 0);

                if (_selRect.Width > 0 && _selRect.Height > 0)
                {
                    int x = _selRect.X;
                    int y = _selRect.Y;
                    int w = _selRect.Width;
                    int h = _selRect.Height;
                    int cw = ClientSize.Width;
                    int ch = ClientSize.Height;

                    // 4 mảng tối bao quanh vùng chọn sáng rõ
                    if (y > 0) g.FillRectangle(_dimBrush, 0, 0, cw, y);
                    if (y + h < ch) g.FillRectangle(_dimBrush, 0, y + h, cw, ch - (y + h));
                    if (x > 0) g.FillRectangle(_dimBrush, 0, y, x, h);
                    if (x + w < cw) g.FillRectangle(_dimBrush, x + w, y, cw - (x + w), h);

                    g.DrawRectangle(_borderPen, x, y, w, h);
                }
                else
                {
                    g.FillRectangle(_dimBrush, 0, 0, ClientSize.Width, ClientSize.Height);

                    const string hint = "Kéo chuột khoanh vùng cần dịch  •  Nhấn Esc hoặc chuột phải để hủy";
                    var size = g.MeasureString(hint, _hintFont);
                    var bgRect = new RectangleF(24, 24, size.Width + 24, size.Height + 12);
                    g.FillRectangle(_hintBg, bgRect);
                    g.DrawString(hint, _hintFont, Brushes.White, bgRect.X + 12, bgRect.Y + 6);
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                    return;
                }
                if (e.Button != MouseButtons.Left) return;

                _isDragging = true;
                _startPoint = e.Location;
                _selRect = new Rectangle(e.X, e.Y, 0, 0);
                Capture = true;
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (!_isDragging) return;

                int x = Math.Min(_startPoint.X, e.X);
                int y = Math.Min(_startPoint.Y, e.Y);
                int w = Math.Abs(e.X - _startPoint.X);
                int h = Math.Abs(e.Y - _startPoint.Y);

                // Chỉ vẽ lại đúng phần giao nhau giữa khung cũ và khung mới (siêu nhẹ)
                var prev = _selRect;
                _selRect = new Rectangle(x, y, w, h);

                var dirty = Rectangle.Union(prev, _selRect);
                dirty.Inflate(6, 6);
                Invalidate(dirty);
                Update();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (!_isDragging || e.Button != MouseButtons.Left) return;

                _isDragging = false;
                Capture = false;

                int x = Math.Clamp(_selRect.X, 0, _frozenBitmap.Width - 1);
                int y = Math.Clamp(_selRect.Y, 0, _frozenBitmap.Height - 1);
                int w = Math.Clamp(_selRect.Width, 0, _frozenBitmap.Width - x);
                int h = Math.Clamp(_selRect.Height, 0, _frozenBitmap.Height - y);

                if (w < 8 || h < 8)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                    return;
                }

                // Tọa độ DIP để đặt OcrResultOverlay chính xác trên WPF
                double dipLeft = (_virtualScreen.Left + x) / ScaleX;
                double dipTop = (_virtualScreen.Top + y) / ScaleY;
                double dipW = w / ScaleX;
                double dipH = h / ScaleY;
                CapturedDipBounds = new Rect(dipLeft, dipTop, dipW, dipH);

                // Cắt thẳng từ ảnh đóng băng trong RAM
                using var cropped = _frozenBitmap.Clone(new Rectangle(x, y, w, h), PixelFormat.Format32bppArgb);
                using var ms = new MemoryStream();
                cropped.Save(ms, ImageFormat.Png);
                CapturedPngBytes = ms.ToArray();

                DialogResult = DialogResult.OK;
                Close();
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _frozenBitmap.Dispose();
                    _dimBrush.Dispose();
                    _borderPen.Dispose();
                    _hintFont.Dispose();
                    _hintBg.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
