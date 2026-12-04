using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Rantix
{
    public partial class SettingsWindow : Window
    {
        readonly NotchWindow notch;
        bool loading;

        public SettingsWindow(NotchWindow notch)
        {
            this.notch = notch;
            InitializeComponent();
            Theme.ApplyTo(this);
            LoadFrom(Settings.Current);
            Action bridgeChanged = () => Dispatcher.BeginInvoke(ShowBridgeStatus);
            BrowserBridge.Changed += bridgeChanged;
            Closed += (s, e) => BrowserBridge.Changed -= bridgeChanged;
            ShowBridgeStatus();
            AddHandler(Expander.ExpandedEvent, new RoutedEventHandler((s, e) => AnimateSection(e.OriginalSource as Expander, true)));
            AddHandler(Expander.CollapsedEvent, new RoutedEventHandler((s, e) => AnimateSection(e.OriginalSource as Expander, false)));
        }

        /// <summary>Kategori gövdesinin yüksekliğini mevcut değerden hedefe yumuşakça götürür; alttakiler kaymadan birlikte akar.</summary>
        static void AnimateSection(Expander ex, bool open)
        {
            if (ex == null || ex.Template?.FindName("PART_Body", ex) is not Border body) return;
            var content = (FrameworkElement)ex.Template.FindName("PART_Content", ex);
            content.Measure(new Size(body.ActualWidth > 0 ? body.ActualWidth : ex.ActualWidth, double.PositiveInfinity));
            double from = body.ActualHeight;
            double to = open ? content.DesiredSize.Height : 0;
            var dur = TimeSpan.FromMilliseconds(Math.Clamp(180 + Math.Abs(to - from) * 0.35, 200, 380));
            var anim = new System.Windows.Media.Animation.DoubleAnimation(from, to, dur)
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut }
            };
            anim.Completed += (s, e) =>
            {
                if (!ex.IsExpanded) return;
                // Açık kaldıysa yüksekliği serbest bırak (içerik büyüyüp küçülebilsin)
                body.BeginAnimation(FrameworkElement.HeightProperty, null);
                body.Height = double.NaN;
            };
            body.Height = from;
            body.BeginAnimation(FrameworkElement.HeightProperty, anim);
        }

        void LoadFrom(Settings s)
        {
            loading = true;
            StyleBox.SelectedItem = StyleBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.Style) ?? StyleBox.Items[0];
            DockBox.SelectedItem = DockBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.Dock) ?? DockBox.Items[0];
            ThemeBox.SelectedItem = ThemeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.Theme) ?? ThemeBox.Items[0];
            ShowThemeColors();
            ShowSize(s);
            ShowDelay(s.HoverDelayMs);
            AutoHideBox.IsChecked = s.AutoHide;
            HoverBox.IsChecked = s.OpenOnHover;
            UpdateBox.IsChecked = s.AutoUpdate;
            MirrorBox.IsChecked = s.MirrorNotifications;
            MutedBox.Text = s.NotifyMutedApps;
            VersionText.Text = $"Sürüm v{Updater.Current.ToString(3)} · github.com/{Updater.Repo}";
            VersionNote.Text = $"Sürüm v{Updater.Current.ToString(3)}";
            ChatNotchBox.IsChecked = s.ChatInNotch;
            CopyTextBox.IsChecked = s.CopyReceivedText;
            PresenceBox.IsChecked = s.ShareOnlineStatus;
            ActivityBox.IsChecked = s.ShareActivity;
            FullscreenBox.IsChecked = s.HideInFullscreen;
            TrackBox.IsChecked = s.TrackToasts;
            ClipBox.IsChecked = s.ClipboardEnabled;
            ShotBox.IsChecked = s.ScreenshotToasts;
            SuggestBox.IsChecked = s.MusicSuggestions;
            BarMusicBox.SelectedItem = BarMusicBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.CollapsedMusic) ?? BarMusicBox.Items[0];
            StartupBox.IsChecked = AutoStart.IsEnabled;
            FocusSlider.Value = s.FocusMinutes;
            HkMic.Text = s.HotkeyMic;
            HkColor.Text = s.HotkeyColor;
            HkToggle.Text = s.HotkeyToggle;
            ApiInfo.Text =
                $"Yerel adres: http://127.0.0.1:{s.ApiPort}\n\n" +
                "rantix notify \"Derleme\" \"Bitti ✓\"\n" +
                "rantix tile build \"CI\" \"%87\"\n\n" +
                $"POST /notify  {{\"title\",\"text\",\"icon\",\"duration\"}}\n" +
                $"POST /tile    {{\"id\",\"title\",\"value\",\"remove\"}}";
            loading = false;
            UpdateLabels();
        }

        void UpdateLabels()
        {
            FocusVal.Text = $"{FocusSlider.Value:0}";
        }

        void Changed(object sender, RoutedEventArgs e)
        {
            if (loading || !IsInitialized) return;
            UpdateLabels();
            var s = Settings.Current;
            s.Style = (string)((ComboBoxItem)StyleBox.SelectedItem)?.Tag ?? "notch";
            s.Dock = (string)((ComboBoxItem)DockBox.SelectedItem)?.Tag ?? "top";
            s.AutoHide = AutoHideBox.IsChecked == true;
            s.OpenOnHover = HoverBox.IsChecked == true;
            s.AutoUpdate = UpdateBox.IsChecked == true;
            s.MirrorNotifications = MirrorBox.IsChecked == true;
            s.ChatInNotch = ChatNotchBox.IsChecked == true;
            s.CopyReceivedText = CopyTextBox.IsChecked == true;
            bool share = PresenceBox.IsChecked == true;
            if (share != s.ShareOnlineStatus) { s.ShareOnlineStatus = share; notch.Peers.UpdatePresenceSharing(); }
            bool act = ActivityBox.IsChecked == true;
            if (act != s.ShareActivity) { s.ShareActivity = act; notch.Peers.RefreshActivity(); }
            s.HideInFullscreen = FullscreenBox.IsChecked == true;
            s.TrackToasts = TrackBox.IsChecked == true;
            s.ClipboardEnabled = ClipBox.IsChecked == true;
            s.ScreenshotToasts = ShotBox.IsChecked == true;
            s.MusicSuggestions = SuggestBox.IsChecked == true;
            s.CollapsedMusic = (string)((ComboBoxItem)BarMusicBox.SelectedItem)?.Tag ?? "status";
            s.FocusMinutes = (int)FocusSlider.Value;
            if (sender == StartupBox) AutoStart.Set(StartupBox.IsChecked == true);
            notch.ApplySettings();
        }

        // ---------------------------------------------------------------- tarayıcı eklentisi

        void ShowBridgeStatus()
        {
            BridgeStatus.Text = BrowserBridge.Connected
                ? $"● Bağlı: {BrowserBridge.BrowserNames}"
                : "○ Bağlı değil";
            BridgeStatus.Opacity = BrowserBridge.Connected ? 1 : 0.7;
        }

        void InstallExtension_Click(object sender, RoutedEventArgs e)
        {
            string dir;
            try { dir = BrowserBridge.WriteExtension(); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Eklenti dosyaları yazılamadı: " + ex.Message, "rantix", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            try { Clipboard.SetText(dir); } catch { }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true }); } catch { }
            MessageBox.Show(this,
                "Eklenti klasörü hazır (yolu panoya kopyalandı):\n" + dir + "\n\n" +
                "Opera'da:\n" +
                "  1. Adres çubuğuna opera://extensions yazın\n" +
                "  2. Sağ üstten \"Geliştirici modu\"nu açın\n" +
                "  3. \"Paketlenmemiş öğe yükle\"ye tıklayıp bu klasörü seçin\n\n" +
                "Chrome / Edge / Brave'de de aynı adımlar (chrome://extensions, edge://extensions, brave://extensions).\n\n" +
                "Eklenti yalnızca YouTube sayfalarını okuyabilir ve yalnızca bu bilgisayardaki rantix'e bağlanır. " +
                "Bağlanınca buradaki durum \"Bağlı\" olur. Klasörü silmeyin; tarayıcı eklentiyi oradan çalıştırır.",
                "rantix · Tarayıcı eklentisi", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ---------------------------------------------------------------- boyut ve açılma hızı

        // Küçük / Orta / Büyük: genişlik, yükseklik, köşe yuvarlaklığı birlikte
        static readonly (string Tag, double W, double H, double R)[] Sizes =
        {
            ("small", 160, 28, 12),
            ("medium", 190, 32, 14),
            ("large", 240, 38, 18),
        };

        void ShowSize(Settings s)
        {
            // Eski sürümlerden kalan serbest boyutları en yakın seçeneğe bağla
            var near = Sizes.OrderBy(z => Math.Abs(z.W - s.Width) + Math.Abs(z.H - s.Height) * 4).First().Tag;
            SizeSmall.IsChecked = near == "small";
            SizeMedium.IsChecked = near == "medium";
            SizeLarge.IsChecked = near == "large";
        }

        void Size_Click(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            var z = Sizes.First(x => x.Tag == (string)((FrameworkElement)sender).Tag);
            var s = Settings.Current;
            s.Width = z.W; s.Height = z.H; s.CornerRadius = z.R;
            notch.ApplySettings();
        }

        void ShowDelay(int ms)
        {
            DelayFast.IsChecked = ms < 60;
            DelayNormal.IsChecked = ms >= 60 && ms < 260;
            DelaySlow.IsChecked = ms >= 260;
        }

        void Delay_Click(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            Settings.Current.HoverDelayMs = int.Parse((string)((FrameworkElement)sender).Tag);
            notch.ApplySettings();
        }

        // ---------------------------------------------------------------- tema

        void ShowThemeColors()
        {
            var s = Settings.Current;
            CustomColors.Visibility = s.Theme == Theme.Custom ? Visibility.Visible : Visibility.Collapsed;
            PrimaryHex.Text = Theme.ToHex(Theme.ParseColor(s.ThemePrimary, System.Windows.Media.Colors.Black));
            SecondaryHex.Text = Theme.ToHex(Theme.ParseColor(s.ThemeSecondary, System.Windows.Media.Colors.White));
            SetSwatch(PrimarySwatch, PrimaryHex.Text);
            SetSwatch(SecondarySwatch, SecondaryHex.Text);
        }

        static void SetSwatch(Button b, string hex)
        {
            var c = Theme.ParseColor(hex, System.Windows.Media.Colors.Black);
            b.Content = new Border
            {
                Width = 24, Height = 16, CornerRadius = new CornerRadius(3),
                BorderBrush = System.Windows.Media.Brushes.Gray, BorderThickness = new Thickness(1),
                Background = new System.Windows.Media.SolidColorBrush(c)
            };
        }

        void ThemeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loading || !IsInitialized) return;
            Settings.Current.Theme = (string)((ComboBoxItem)ThemeBox.SelectedItem)?.Tag ?? Theme.Dark;
            ShowThemeColors();
            notch.ApplySettings();
        }

        /// <summary>Birincil ("primary") ya da ikincil ("secondary") rengi kaydeder ve çentiğe uygular.</summary>
        void SetThemeColor(string which, System.Windows.Media.Color c)
        {
            var hex = Theme.ToHex(c);
            if (which == "primary") Settings.Current.ThemePrimary = hex; else Settings.Current.ThemeSecondary = hex;
            ShowThemeColors();
            notch.ApplySettings();
        }

        /// <summary>Kendi renk editörümüzü açar; iki rengi birlikte düzenler.</summary>
        void PickColor_Click(object sender, RoutedEventArgs e)
        {
            var which = (string)((FrameworkElement)sender).Tag;
            var dlg = new ColorPickerWindow(
                Theme.ParseColor(Settings.Current.ThemePrimary, System.Windows.Media.Colors.Black),
                Theme.ParseColor(Settings.Current.ThemeSecondary, System.Windows.Media.Colors.White),
                editPrimary: which != "secondary") { Owner = this };
            if (dlg.ShowDialog() != true) return;
            Settings.Current.ThemePrimary = Theme.ToHex(dlg.Primary);
            Settings.Current.ThemeSecondary = Theme.ToHex(dlg.Secondary);
            ShowThemeColors();
            notch.ApplySettings();
        }

        void Hex_LostFocus(object sender, RoutedEventArgs e)
        {
            var box = (TextBox)sender;
            if (Theme.TryParseColor(box.Text, out var c)) SetThemeColor((string)box.Tag, c);
            else ShowThemeColors();   // geçersizse eski değere dön
        }

        void Hex_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) { Hex_LostFocus(sender, e); e.Handled = true; }
        }

        // Slider/ComboBox olayları farklı imzalarla gelir; hepsini tek yere yönlendir.
        void SliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => Changed(sender, (RoutedEventArgs)e);
        void ComboChanged(object sender, SelectionChangedEventArgs e) => Changed(sender, (RoutedEventArgs)e);

        void Save_Click(object sender, RoutedEventArgs e)
        {
            var s = Settings.Current;
            s.HotkeyMic = HkMic.Text.Trim();
            s.HotkeyColor = HkColor.Text.Trim();
            s.HotkeyToggle = HkToggle.Text.Trim();
            s.NotifyMutedApps = MutedBox.Text.Trim();
            Settings.Save();
            notch.ApplySettings();
            Close();
        }

        void Center_Click(object sender, RoutedEventArgs e)
        {
            Settings.Current.NotchX = -1;
            Settings.Current.NotchY = -1;
            Settings.Save();
            notch.ApplySettings();
        }

        void WinNotifySettings_Click(object sender, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:notifications") { UseShellExecute = true }); } catch { }
        }

        void Muted_LostFocus(object sender, RoutedEventArgs e)
        {
            Settings.Current.NotifyMutedApps = MutedBox.Text.Trim();
            Settings.Save();
        }

        void CheckUpdate_Click(object sender, RoutedEventArgs e) => _ = ((App)Application.Current).CheckForUpdates(manual: true);

        void Uninstall_Click(object sender, RoutedEventArgs e)
        {
            var msg =
                "rantix bu bilgisayardan kaldırılsın mı?\n\n" +
                "Silinecekler:\n" +
                "  • program dosyası (" + System.IO.Path.GetFileName(Environment.ProcessPath) + ")\n" +
                "  • ayarlar, eşli bilgisayarlar, mesaj ve pano geçmişi\n" +
                "  • Windows ile başlat kaydı\n\n" +
                "Gelen dosyalar silinmez: " + Settings.Current.ReceiveDir + "\n\n" +
                "Bu işlem geri alınamaz. Eşli bilgisayarlarla yeniden yazışmak için tekrar eşlemeniz gerekir.";
            if (MessageBox.Show(this, msg, "rantix · Kaldır", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                != MessageBoxResult.Yes) return;
            try { Uninstaller.Run(); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Kaldırılamadı: " + ex.Message, "rantix", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            Close();
            ((App)Application.Current).Quit();
        }

        void Defaults_Click(object sender, RoutedEventArgs e)
        {
            var d = new Settings();
            var s = Settings.Current;
            s.Theme = d.Theme; s.ThemePrimary = d.ThemePrimary; s.ThemeSecondary = d.ThemeSecondary;
            s.Style = d.Style; s.Width = d.Width; s.Height = d.Height; s.CornerRadius = d.CornerRadius;
            s.HoverDelayMs = d.HoverDelayMs; s.AutoHide = d.AutoHide; s.HideInFullscreen = d.HideInFullscreen;
            s.OpenOnHover = d.OpenOnHover; s.ChatInNotch = d.ChatInNotch; s.CopyReceivedText = d.CopyReceivedText; s.NotchX = d.NotchX; s.NotchY = d.NotchY; s.Dock = d.Dock;
            s.TrackToasts = d.TrackToasts; s.ClipboardEnabled = d.ClipboardEnabled; s.ScreenshotToasts = d.ScreenshotToasts; s.MusicSuggestions = d.MusicSuggestions; s.FocusMinutes = d.FocusMinutes;
            s.HotkeyMic = d.HotkeyMic; s.HotkeyColor = d.HotkeyColor; s.HotkeyToggle = d.HotkeyToggle;
            LoadFrom(s);
            notch.ApplySettings();
        }

        protected override void OnClosed(EventArgs e)
        {
            Settings.Save();
            base.OnClosed(e);
        }
    }
}
