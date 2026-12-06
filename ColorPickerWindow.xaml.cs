using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Rantix
{
    /// <summary>
    /// Tema renk editörü: birincil (zemin) ve ikincil (yazı/simge) rengi birlikte düzenler.
    /// Doygunluk/parlaklık alanı + ton şeridi, hex/RGB girişi, hazır renkler, son kullanılanlar,
    /// hazır tema ikilileri ve canlı çentik önizlemesi (okunabilirlik oranıyla).
    /// </summary>
    public partial class ColorPickerWindow : Window
    {
        public Color Primary { get; private set; }
        public Color Secondary { get; private set; }

        readonly Color startPrimary, startSecondary;
        bool editingPrimary;
        double hue, sat, val;      // düzenlenen rengin HSV'si (ton gri renklerde de korunur)
        bool updating;

        static readonly string[] PaletteHex =
        {
            "#000000", "#1C1C1E", "#3A3A3C", "#8E8E93", "#F5F5F7", "#FFFFFF",
            "#FF3B30", "#FF9500", "#FFCC00", "#34C759", "#00C7BE", "#0A84FF",
            "#5E5CE6", "#BF5AF2", "#FF2D55", "#A2845E", "#0B1D3A", "#2A1446"
        };

        static readonly (string Name, string Bg, string Fg)[] PresetThemes =
        {
            ("Gece", "#000000", "#FFFFFF"),
            ("Gündüz", "#F5F5F7", "#111111"),
            ("Lacivert", "#0B1D3A", "#8EC5FF"),
            ("Mor", "#2A1446", "#E4C8FF"),
            ("Orman", "#0F2A1D", "#9BE7B4"),
            ("Gül", "#3A0F1E", "#FFB3C7"),
            ("Kahve", "#2B1E16", "#F3D9B1"),
            ("Okyanus", "#002B36", "#5FD7C9"),
            ("Grafit", "#1F2328", "#F0B429"),
            ("Kum", "#F4ECD8", "#5B4636"),
        };

        public ColorPickerWindow(Color primary, Color secondary, bool editPrimary)
        {
            InitializeComponent();
            Theme.ApplyTo(this);
            Primary = startPrimary = primary;
            Secondary = startSecondary = secondary;

            foreach (var hex in PaletteHex) Palette.Children.Add(Chip(Theme.ParseColor(hex, Colors.Black)));
            foreach (var p in PresetThemes) Presets.Children.Add(PresetCard(p.Name, p.Bg, p.Fg));
            BuildRecent();

            Loaded += (s, e) => Select(editPrimary);
        }

        // ---------------------------------------------------------------- seçim

        void Select(bool primary)
        {
            editingPrimary = primary;
            TabPrimary.IsChecked = primary;
            TabSecondary.IsChecked = !primary;
            LoadHsv(primary ? Primary : Secondary);
            Refresh();
        }

        void Tab_Click(object sender, RoutedEventArgs e) => Select((string)((FrameworkElement)sender).Tag == "primary");

        void Swap_Click(object sender, RoutedEventArgs e)
        {
            (Primary, Secondary) = (Secondary, Primary);
            LoadHsv(Current);
            Refresh();
        }

        Color Current => editingPrimary ? Primary : Secondary;

        void SetCurrent(Color c, bool fromHsv = false)
        {
            if (editingPrimary) Primary = c; else Secondary = c;
            if (!fromHsv) LoadHsv(c);
            Refresh();
        }

        void LoadHsv(Color c)
        {
            var (h, s, v) = ToHsv(c);
            if (s > 0 && v > 0) hue = h;   // gri/siyahta ton belirsiz: öncekini koru
            sat = s; val = v;
        }

        // ---------------------------------------------------------------- görünüm

        void Refresh()
        {
            updating = true;
            var c = Current;

            SvHue.Background = new SolidColorBrush(FromHsv(hue, 1, 1));
            Canvas.SetLeft(SvThumb, sat * SvArea.Width - SvThumb.Width / 2);
            Canvas.SetTop(SvThumb, (1 - val) * SvArea.Height - SvThumb.Height / 2);
            SvThumb.Stroke = val > 0.6 && sat < 0.4 ? Brushes.Black : Brushes.White;
            Canvas.SetTop(HueThumb, hue / 360 * HueArea.Height - HueThumb.Height / 2);

            BigSwatch.Background = new SolidColorBrush(c);
            HexBox.Text = Theme.ToHex(c);
            RBox.Text = c.R.ToString(); GBox.Text = c.G.ToString(); BBox.Text = c.B.ToString();

            TabPrimarySwatch.Background = new SolidColorBrush(Primary);
            TabSecondarySwatch.Background = new SolidColorBrush(Secondary);
            TabPrimaryHex.Text = Theme.ToHex(Primary);
            TabSecondaryHex.Text = Theme.ToHex(Secondary);

            // Önizleme
            var fg = Secondary;
            Brush A(byte a) => new SolidColorBrush(Color.FromArgb(a, fg.R, fg.G, fg.B));
            PrevNotch.Background = new SolidColorBrush(Primary);
            PrevTitle.Foreground = PrevIcon1.Foreground = PrevIcon2.Foreground = PrevArtIcon.Foreground = new SolidColorBrush(fg);
            PrevSub.Foreground = A(0x99);
            PrevTrack.Background = A(0x33);
            PrevFill.Background = new SolidColorBrush(fg);
            PrevArt.Background = A(0x22);

            var ratio = Contrast(Primary, Secondary);
            var (word, ok) = ratio >= 7 ? ("Çok iyi", true) : ratio >= 4.5 ? ("İyi", true) : ratio >= 3 ? ("Zayıf", false) : ("Okunmaz", false);
            ContrastText.Text = $"Okunabilirlik: {word} ({ratio:0.0}:1)" + (ok ? "" : " · yazı rengini zeminden daha ayrık seçin");
            ContrastText.Foreground = ok ? SystemColors.ControlTextBrush : new SolidColorBrush(Color.FromRgb(0xE0, 0x5A, 0x3C));
            ContrastText.Opacity = ok ? 0.7 : 1;
            updating = false;
        }

        Button Chip(Color c)
        {
            var b = new Button { Style = (Style)Resources["Chip"], Background = new SolidColorBrush(c), ToolTip = Theme.ToHex(c) };
            b.Click += (s, e) => SetCurrent(c);
            return b;
        }

        Button PresetCard(string name, string bgHex, string fgHex)
        {
            var bg = Theme.ParseColor(bgHex, Colors.Black);
            var fg = Theme.ParseColor(fgHex, Colors.White);
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = name, Foreground = new SolidColorBrush(fg), FontWeight = FontWeights.SemiBold, FontSize = 12 });
            content.Children.Add(new Border
            {
                Height = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 5, 24, 0),
                Background = new SolidColorBrush(Color.FromArgb(0xAA, fg.R, fg.G, fg.B))
            });
            var b = new Button { Style = (Style)Resources["PresetBtn"], Background = new SolidColorBrush(bg), Content = content, ToolTip = $"{bgHex} / {fgHex}" };
            b.Click += (s, e) => { Primary = bg; Secondary = fg; LoadHsv(Current); Refresh(); };
            return b;
        }

        void BuildRecent()
        {
            Recent.Children.Clear();
            var list = Settings.Current.RecentColors ?? new();
            foreach (var hex in list.Take(12))
                if (Theme.TryParseColor(hex, out var c)) Recent.Children.Add(Chip(c));
            RecentLabel.Visibility = Recent.Visibility = Recent.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------------------------------------------------------- fare

        void Sv_Down(object sender, MouseButtonEventArgs e) { SvArea.CaptureMouse(); SvAt(e.GetPosition(SvArea)); }
        void Sv_Move(object sender, MouseEventArgs e) { if (SvArea.IsMouseCaptured) SvAt(e.GetPosition(SvArea)); }

        void SvAt(Point p)
        {
            sat = Math.Clamp(p.X / SvArea.Width, 0, 1);
            val = Math.Clamp(1 - p.Y / SvArea.Height, 0, 1);
            SetCurrent(FromHsv(hue, sat, val), fromHsv: true);
        }

        void Hue_Down(object sender, MouseButtonEventArgs e) { HueArea.CaptureMouse(); HueAt(e.GetPosition(HueArea)); }
        void Hue_Move(object sender, MouseEventArgs e) { if (HueArea.IsMouseCaptured) HueAt(e.GetPosition(HueArea)); }

        void HueAt(Point p)
        {
            hue = Math.Clamp(p.Y / HueArea.Height, 0, 1) * 360;
            if (hue >= 360) hue = 359.9;
            // Gri/siyah seçiliyken tonu değiştirmek renk versin
            if (sat < 0.05) sat = 1;
            if (val < 0.05) val = 1;
            SetCurrent(FromHsv(hue, sat, val), fromHsv: true);
        }

        void Drag_Up(object sender, MouseButtonEventArgs e) => ((UIElement)sender).ReleaseMouseCapture();

        // ---------------------------------------------------------------- klavye

        void Hex_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { Hex_LostFocus(sender, e); e.Handled = true; }
        }

        void Hex_LostFocus(object sender, RoutedEventArgs e)
        {
            if (updating) return;
            if (Theme.TryParseColor(HexBox.Text, out var c)) SetCurrent(c); else Refresh();
        }

        void Rgb_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { Rgb_LostFocus(sender, e); e.Handled = true; }
            else if (e.Key is Key.Up or Key.Down) { Nudge((TextBox)sender, e.Key == Key.Up ? 1 : -1); e.Handled = true; }
        }

        void Rgb_Wheel(object sender, MouseWheelEventArgs e)
        {
            Nudge((TextBox)sender, e.Delta > 0 ? 5 : -5);
            e.Handled = true;
        }

        void Nudge(TextBox box, int d)
        {
            if (!int.TryParse(box.Text, out var v)) return;
            box.Text = Math.Clamp(v + d, 0, 255).ToString();
            Rgb_LostFocus(box, null);
        }

        void Rgb_LostFocus(object sender, RoutedEventArgs e)
        {
            if (updating) return;
            static byte B(TextBox t, byte old) => int.TryParse(t.Text, out var v) ? (byte)Math.Clamp(v, 0, 255) : old;
            var c = Current;
            SetCurrent(Color.FromRgb(B(RBox, c.R), B(GBox, c.G), B(BBox, c.B)));
        }

        // ---------------------------------------------------------------- düğmeler

        void Reset_Click(object sender, RoutedEventArgs e)
        {
            Primary = startPrimary; Secondary = startSecondary;
            LoadHsv(Current);
            Refresh();
        }

        void Ok_Click(object sender, RoutedEventArgs e)
        {
            var list = Settings.Current.RecentColors ??= new();
            foreach (var c in new[] { Secondary, Primary })
            {
                var hex = Theme.ToHex(c);
                list.RemoveAll(x => string.Equals(x, hex, StringComparison.OrdinalIgnoreCase));
                list.Insert(0, hex);
            }
            if (list.Count > 12) list.RemoveRange(12, list.Count - 12);
            DialogResult = true;
        }

        // ---------------------------------------------------------------- renk hesapları

        static (double h, double s, double v) ToHsv(Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            double h = 0;
            if (d > 0)
            {
                if (max == r) h = 60 * (((g - b) / d) % 6);
                else if (max == g) h = 60 * ((b - r) / d + 2);
                else h = 60 * ((r - g) / d + 4);
            }
            if (h < 0) h += 360;
            return (h, max == 0 ? 0 : d / max, max);
        }

        static Color FromHsv(double h, double s, double v)
        {
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
            var (r, g, b) = (int)(h / 60) switch
            {
                0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x),
                3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x)
            };
            static byte B(double f) => (byte)Math.Round(Math.Clamp(f, 0, 1) * 255);
            return Color.FromRgb(B(r + m), B(g + m), B(b + m));
        }

        /// <summary>WCAG kontrast oranı (1–21).</summary>
        static double Contrast(Color a, Color b)
        {
            static double Lin(byte v) { var c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            static double L(Color c) => 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
            double la = L(a), lb = L(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }
    }
}
