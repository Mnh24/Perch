// Overlay — a frozen picture of all screens to pick a pixel colour from (with a magnifier) or to drag
// over a region for Copy Text. Also the OCR call itself (Windows' built-in text recognition).

using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SD = System.Drawing;

namespace Perch
{
    public class Overlay : Window
    {
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

        readonly SD.Bitmap shot;
        readonly int vx, vy, vw, vh;     // virtual screen in pixels
        readonly bool picking;
        readonly Action<Color> onColor;
        readonly Action<SD.Bitmap> onRegion;
        readonly Canvas canvas;
        readonly Rectangle selection;
        readonly Border loupe;
        readonly Image loupeImage;
        readonly TextBlock loupeText;
        Point? dragStart;
        bool done;

        public static void PickColor() => new Overlay(true, c => Tools.ColorPicked(c), null).Start();

        public static void SelectRegion(Action<SD.Bitmap> done) => new Overlay(false, null, done).Start();

        Overlay(bool picking, Action<Color> onColor, Action<SD.Bitmap> onRegion)
        {
            this.picking = picking;
            this.onColor = onColor;
            this.onRegion = onRegion;
            vx = GetSystemMetrics(76); vy = GetSystemMetrics(77); vw = GetSystemMetrics(78); vh = GetSystemMetrics(79);
            shot = new SD.Bitmap(vw, vh, SD.Imaging.PixelFormat.Format32bppArgb);
            using (var g = SD.Graphics.FromImage(shot)) g.CopyFromScreen(vx, vy, 0, 0, new SD.Size(vw, vh), SD.CopyPixelOperation.SourceCopy);

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Black;
            Cursor = Cursors.Cross;
            Left = -32000; Top = -32000; Width = 100; Height = 100;

            var img = new Image { Source = ToSource(shot), Stretch = Stretch.Fill };
            var dim = new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(picking ? (byte)0 : (byte)70, 0, 0, 0)), IsHitTestVisible = false };
            selection = new Rectangle
            {
                Stroke = Brushes.White, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 },
                Fill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            };
            loupeImage = new Image { Width = 120, Height = 120, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(loupeImage, BitmapScalingMode.NearestNeighbor);
            loupeText = new TextBlock { Foreground = Brushes.White, FontFamily = Theme.MonoFont, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
            var cross = new Rectangle { Width = 8, Height = 8, Stroke = Brushes.White, StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var loupeGrid = new Grid { Width = 120, Height = 120 };
            loupeGrid.Children.Add(loupeImage);
            loupeGrid.Children.Add(cross);
            var loupeStack = new StackPanel();
            loupeStack.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = loupeGrid });
            loupeStack.Children.Add(loupeText);
            loupe = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(220, 20, 20, 20)), CornerRadius = new CornerRadius(10), Padding = new Thickness(6),
                Child = loupeStack, IsHitTestVisible = false, Visibility = picking ? Visibility.Visible : Visibility.Collapsed,
            };
            var hint = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6, 12, 7),
                Child = new TextBlock
                {
                    Foreground = Brushes.White, FontFamily = Theme.UiFont, FontSize = 13,
                    Text = picking ? "Click a pixel to copy its colour · Esc to cancel" : "Drag over the text to copy · Esc to cancel",
                },
                IsHitTestVisible = false,
            };
            canvas = new Canvas();
            canvas.Children.Add(selection);
            canvas.Children.Add(loupe);
            var root = new Grid();
            root.Children.Add(img);
            root.Children.Add(dim);
            root.Children.Add(canvas);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.VerticalAlignment = VerticalAlignment.Top;
            hint.Margin = new Thickness(0, 30, 0, 0);
            root.Children.Add(hint);
            Content = root;

            MouseMove += OnMove;
            MouseLeftButtonDown += OnDown;
            MouseLeftButtonUp += OnUp;
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Finish(null, null); };
            MouseRightButtonUp += (s, e) => Finish(null, null);
            Deactivated += (s, e) => { if (!done) Finish(null, null); };
            SourceInitialized += (s, e) => Interop.MakeToolWindow(this, noActivate: false);
        }

        static BitmapSource ToSource(SD.Bitmap bmp)
        {
            IntPtr h = bmp.GetHbitmap();
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { DeleteObject(h); }
        }

        void Start()
        {
            Show();
            Interop.SetBoundsPx(this, vx, vy, vw, vh);
            Native.ForceForeground(Interop.Handle(this));
            Activate();
            Focus();
            UpdateLoupe();
        }

        /// Mouse position in screenshot pixels.
        (int x, int y) PixelAt()
        {
            Native.GetCursorPos(out var p);
            return (Math.Max(0, Math.Min(vw - 1, p.X - vx)), Math.Max(0, Math.Min(vh - 1, p.Y - vy)));
        }

        double ScaleX => ActualWidth / vw;
        double ScaleY => ActualHeight / vh;

        void OnMove(object s, MouseEventArgs e)
        {
            if (picking) { UpdateLoupe(); return; }
            if (dragStart is Point a)
            {
                var b = e.GetPosition(canvas);
                Canvas.SetLeft(selection, Math.Min(a.X, b.X));
                Canvas.SetTop(selection, Math.Min(a.Y, b.Y));
                selection.Width = Math.Abs(b.X - a.X);
                selection.Height = Math.Abs(b.Y - a.Y);
            }
        }

        void UpdateLoupe()
        {
            if (!picking || ActualWidth <= 0) return;
            var (x, y) = PixelAt();
            const int n = 15;   // pixels around the pointer
            int sx = Math.Max(0, Math.Min(vw - n, x - n / 2)), sy = Math.Max(0, Math.Min(vh - n, y - n / 2));
            using (var crop = shot.Clone(new SD.Rectangle(sx, sy, Math.Min(n, vw), Math.Min(n, vh)), shot.PixelFormat))
                loupeImage.Source = ToSource(crop);
            var c = shot.GetPixel(x, y);
            loupeText.Text = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            var pos = Mouse.GetPosition(canvas);
            double lx = pos.X + 24, ly = pos.Y + 24;
            if (lx + 140 > ActualWidth) lx = pos.X - 160;
            if (ly + 160 > ActualHeight) ly = pos.Y - 180;
            Canvas.SetLeft(loupe, lx);
            Canvas.SetTop(loupe, ly);
        }

        void OnDown(object s, MouseButtonEventArgs e)
        {
            if (picking)
            {
                var (x, y) = PixelAt();
                var c = shot.GetPixel(x, y);
                Finish(Color.FromRgb(c.R, c.G, c.B), null);
                return;
            }
            dragStart = e.GetPosition(canvas);
            selection.Visibility = Visibility.Visible;
            selection.Width = selection.Height = 0;
            CaptureMouse();
        }

        void OnUp(object s, MouseButtonEventArgs e)
        {
            if (picking || dragStart == null) return;
            ReleaseMouseCapture();
            var a = dragStart.Value;
            var b = e.GetPosition(canvas);
            dragStart = null;
            int x0 = (int)(Math.Min(a.X, b.X) / ScaleX), y0 = (int)(Math.Min(a.Y, b.Y) / ScaleY);
            int w = (int)(Math.Abs(b.X - a.X) / ScaleX), h = (int)(Math.Abs(b.Y - a.Y) / ScaleY);
            if (w < 4 || h < 4) { selection.Visibility = Visibility.Collapsed; return; }
            x0 = Math.Max(0, x0); y0 = Math.Max(0, y0);
            w = Math.Min(w, vw - x0); h = Math.Min(h, vh - y0);
            var crop = shot.Clone(new SD.Rectangle(x0, y0, w, h), SD.Imaging.PixelFormat.Format32bppArgb);
            Finish(null, crop);
        }

        void Finish(Color? color, SD.Bitmap region)
        {
            if (done) return;
            done = true;
            Hide();
            Close();
            shot.Dispose();
            // Let the overlay disappear before acting (the HUD and clipboard writes look odd on top of it).
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (picking) { if (color.HasValue) onColor?.Invoke(color.Value); }
                else onRegion?.Invoke(region);
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
    }

    public static class Ocr
    {
        /// Recognises text in a bitmap with the OCR languages installed for the user's Windows languages.
        public static async Task<string> Recognize(SD.Bitmap bmp)
        {
            var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null) return null;
            // Small selections read better a little larger; very large ones must fit the engine's limit.
            double scale = 1;
            int maxDim = (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension;
            if (Math.Max(bmp.Width, bmp.Height) < 400) scale = 2;
            if (Math.Max(bmp.Width, bmp.Height) * scale > maxDim) scale = (double)maxDim / Math.Max(bmp.Width, bmp.Height);
            SD.Bitmap src = bmp;
            if (scale != 1)
            {
                src = new SD.Bitmap(Math.Max(1, (int)(bmp.Width * scale)), Math.Max(1, (int)(bmp.Height * scale)), SD.Imaging.PixelFormat.Format32bppArgb);
                using var g = SD.Graphics.FromImage(src);
                g.InterpolationMode = SD.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, 0, 0, src.Width, src.Height);
            }
            try
            {
                var data = src.LockBits(new SD.Rectangle(0, 0, src.Width, src.Height), SD.Imaging.ImageLockMode.ReadOnly, SD.Imaging.PixelFormat.Format32bppArgb);
                var bytes = new byte[data.Stride * src.Height];
                Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                int width = src.Width, height = src.Height, stride = data.Stride;
                src.UnlockBits(data);
                if (stride != width * 4)
                {
                    var packed = new byte[width * 4 * height];
                    for (int row = 0; row < height; row++) Buffer.BlockCopy(bytes, row * stride, packed, row * width * 4, width * 4);
                    bytes = packed;
                }
                var buffer = Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(bytes);
                using var sb = Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(buffer,
                    Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, width, height, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
                var result = await engine.RecognizeAsync(sb);
                return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));
            }
            finally { if (!ReferenceEquals(src, bmp)) src.Dispose(); }
        }
    }
}
