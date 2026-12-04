using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Rantix
{
    /// <summary>
    /// Çentik renkleri. "dark": siyah zemin, beyaz yazı · "light": beyaz zemin, siyah yazı ·
    /// "custom": birincil (zemin) ve ikincil (yazı/simge) renk kullanıcıdan.
    /// Renkler uygulama kaynaklarına yazılır; XAML bunları DynamicResource ile kullanır:
    ///   Bg   – çentik zemini
    ///   Fg   – yazı/simge rengi
    ///   FgXX – yazı renginin XX (hex) saydamlıktaki hali (ör. Fg1F = %12), kutucuk/çizgi zeminleri için
    /// </summary>
    public static class Theme
    {
        public const string Dark = "dark", Light = "light", Custom = "custom";

        static readonly Color DarkBg = Colors.Black, DarkFg = Colors.White;
        static readonly Color LightBg = Color.FromRgb(0xF5, 0xF5, 0xF7), LightFg = Color.FromRgb(0x11, 0x11, 0x11);

        // XAML'de kullanılan saydamlık düzeyleri
        static readonly byte[] Alphas = { 0x14, 0x1A, 0x1F, 0x22, 0x26, 0x2A, 0x33, 0x40, 0x55, 0x77, 0x8C, 0x99, 0xAA, 0xCC };

        public static Color Background { get; private set; } = DarkBg;
        public static Color Foreground { get; private set; } = DarkFg;

        /// <summary>Zemin koyu mu (yazı açık mı)? Ayar pencerelerinin açık/koyu görünümü için.</summary>
        public static bool IsDark => Luminance(Background) < 0.5;

        public static Brush Bg => (Brush)Application.Current.Resources["Bg"];
        public static Brush Fg => (Brush)Application.Current.Resources["Fg"];
        public static Brush FgA(byte a) => (Brush)Application.Current.Resources["Fg" + a.ToString("X2")];

        /// <summary>Ayarlardaki temayı uygulama kaynaklarına yazar ve açık pencereleri günceller.</summary>
        public static void Apply()
        {
            var s = Settings.Current;
            (Background, Foreground) = s.Theme switch
            {
                Light => (LightBg, LightFg),
                Custom => (ParseColor(s.ThemePrimary, DarkBg), ParseColor(s.ThemeSecondary, DarkFg)),
                _ => (DarkBg, DarkFg)
            };

            var res = Application.Current.Resources;
            res["Bg"] = Frozen(Background);
            res["Fg"] = Frozen(Foreground);
            foreach (var a in Alphas)
                res["Fg" + a.ToString("X2")] = Frozen(Color.FromArgb(a, Foreground.R, Foreground.G, Foreground.B));

            foreach (Window w in Application.Current.Windows) ApplyTo(w);
        }

        /// <summary>Standart pencereleri (Ayarlar, Bilgisayarlar, Sohbet…) temaya göre açık/koyu yapar.</summary>
        public static void ApplyTo(Window w)
        {
            if (w is NotchWindow) return;
#pragma warning disable WPF0001
            w.ThemeMode = IsDark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        }

        public static Color ParseColor(string hex, Color fallback)
        {
            try
            {
                hex = (hex ?? "").Trim().TrimStart('#');
                if (hex.Length == 3) hex = string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]);
                if (hex.Length != 6) return fallback;
                return Color.FromRgb(
                    byte.Parse(hex[..2], NumberStyles.HexNumber),
                    byte.Parse(hex[2..4], NumberStyles.HexNumber),
                    byte.Parse(hex[4..6], NumberStyles.HexNumber));
            }
            catch { return fallback; }
        }

        public static bool TryParseColor(string hex, out Color c)
        {
            c = ParseColor(hex, Color.FromArgb(0, 0, 0, 0));
            return c.A != 0;
        }

        public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

        static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }
}
