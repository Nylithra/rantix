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
            BuildPresets();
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
            BatteryBox.IsChecked = s.BatteryToasts;
            DownloadBox.IsChecked = s.DownloadToasts;
            WheelBox.IsChecked = s.NotchWheelVolume;
            ClipSyncBox.IsChecked = s.ClipboardSync;
            ShareMediaBox.IsChecked = s.ShareMedia;
            CameraBox.IsChecked = s.CameraToasts;
            BrightBox.IsChecked = s.BrightnessToasts;
            HeadsetToastBox.IsChecked = s.HeadsetToasts;
            PokeBox.IsChecked = s.AllowPokes;
            CalUrlBox.Text = s.CalendarUrl ?? "";
            CalLeadBox.SelectedItem = CalLeadBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.CalendarLeadMinutes.ToString()) ?? CalLeadBox.Items[2];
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
                $"POST /tile    {{\"id\",\"title\",\"value\",\"open\",\"remove\"}}\n" +
                $"POST /remind  {{\"in\":\"10dk\" | \"at\":\"14:30\",\"text\"}}\n\n" +
                "rantix remind 10dk \"Çayı kapat\"\n" +
                "rantix tile ci \"CI\" \"%87\" --open https://…";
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
            s.BatteryToasts = BatteryBox.IsChecked == true;
            s.DownloadToasts = DownloadBox.IsChecked == true;
            s.NotchWheelVolume = WheelBox.IsChecked == true;
            s.ClipboardSync = ClipSyncBox.IsChecked == true;
            s.CameraToasts = CameraBox.IsChecked == true;
            s.BrightnessToasts = BrightBox.IsChecked == true;
            s.HeadsetToasts = HeadsetToastBox.IsChecked == true;
            s.AllowPokes = PokeBox.IsChecked == true;
            s.CalendarUrl = CalUrlBox.Text.Trim();
            s.CalendarLeadMinutes = int.TryParse((string)((ComboBoxItem)CalLeadBox.SelectedItem)?.Tag, out var lead) ? lead : 10;
            bool media = ShareMediaBox.IsChecked == true;
            if (media != s.ShareMedia) { s.ShareMedia = media; notch.MediaSharingChanged(); }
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
            s.CalendarUrl = CalUrlBox.Text.Trim();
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
            s.BatteryToasts = d.BatteryToasts; s.DownloadToasts = d.DownloadToasts; s.NotchWheelVolume = d.NotchWheelVolume; s.CollapsedMusic = d.CollapsedMusic;
            s.CameraToasts = d.CameraToasts; s.BrightnessToasts = d.BrightnessToasts; s.HeadsetToasts = d.HeadsetToasts;
            s.TrackToasts = d.TrackToasts; s.ClipboardEnabled = d.ClipboardEnabled; s.ScreenshotToasts = d.ScreenshotToasts; s.MusicSuggestions = d.MusicSuggestions; s.FocusMinutes = d.FocusMinutes;
            s.HotkeyMic = d.HotkeyMic; s.HotkeyColor = d.HotkeyColor; s.HotkeyToggle = d.HotkeyToggle;
            LoadFrom(s);
            notch.ApplySettings();
        }

        // ---------------------------------------------------------------- tema dosyası & hazır temalar

        /// <summary>Paylaşılabilir görünüm ayarları (.rantix-theme). Kimlik, anahtar ya da kişisel veri içermez.</summary>
        class ThemeFile
        {
            public int Format { get; set; } = 1;
            public string Name { get; set; }
            public string Style { get; set; }
            public string Theme { get; set; }
            public string Primary { get; set; }
            public string Secondary { get; set; }
            public double? Width { get; set; }
            public double? Height { get; set; }
            public double? CornerRadius { get; set; }
            public string CollapsedMusic { get; set; }
        }

        static readonly (string name, string bg, string fg)[] Presets =
        {
            ("Gece", "#000000", "#FFFFFF"),
            ("Kâğıt", "#FFFFFF", "#111111"),
            ("Lacivert", "#1E1B4B", "#E0E7FF"),
            ("Orman", "#052E16", "#BBF7D0"),
            ("Gün batımı", "#431407", "#FED7AA"),
            ("Gül", "#4C0519", "#FECDD3"),
            ("Okyanus", "#083344", "#A5F3FC"),
            ("Mor", "#2E1065", "#E9D5FF"),
        };

        void BuildPresets()
        {
            foreach (var (name, bg, fg) in Presets)
            {
                var b = new Button { Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 6), ToolTip = name, Width = 44, Height = 28 };
                b.Content = new Border
                {
                    Width = 34, Height = 18, CornerRadius = new CornerRadius(0, 0, 7, 7),
                    Background = new System.Windows.Media.SolidColorBrush(Theme.ParseColor(bg, System.Windows.Media.Colors.Black)),
                    Child = new TextBlock
                    {
                        Text = "♪", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Foreground = new System.Windows.Media.SolidColorBrush(Theme.ParseColor(fg, System.Windows.Media.Colors.White))
                    }
                };
                b.Click += (s, e) =>
                {
                    var st = Settings.Current;
                    st.Theme = name == "Gece" ? Theme.Dark : name == "Kâğıt" ? Theme.Light : Theme.Custom;
                    st.ThemePrimary = bg; st.ThemeSecondary = fg;
                    LoadFrom(st);
                    notch.ApplySettings();
                };
                PresetPanel.Children.Add(b);
            }
        }

        void ExportTheme_Click(object sender, RoutedEventArgs e)
        {
            var s = Settings.Current;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Temayı dışa aktar", FileName = "benim-temam.rantix-theme",
                Filter = "rantix teması (*.rantix-theme)|*.rantix-theme|JSON (*.json)|*.json"
            };
            if (dlg.ShowDialog(this) != true) return;
            var t = new ThemeFile
            {
                Name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName),
                Style = s.Style, Theme = s.Theme, Primary = s.ThemePrimary, Secondary = s.ThemeSecondary,
                Width = s.Width, Height = s.Height, CornerRadius = s.CornerRadius, CollapsedMusic = s.CollapsedMusic
            };
            try
            {
                System.IO.File.WriteAllText(dlg.FileName,
                    System.Text.Json.JsonSerializer.Serialize(t, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { MessageBox.Show(this, "Kaydedilemedi: " + ex.Message, "rantix", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        void ImportTheme_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Temayı içe aktar",
                Filter = "rantix teması (*.rantix-theme;*.json)|*.rantix-theme;*.json|Tüm dosyalar|*.*"
            };
            if (dlg.ShowDialog(this) != true) return;
            ThemeFile t;
            try
            {
                if (new System.IO.FileInfo(dlg.FileName).Length > 64 * 1024) throw new InvalidOperationException("Dosya bir tema için fazla büyük.");
                t = System.Text.Json.JsonSerializer.Deserialize<ThemeFile>(System.IO.File.ReadAllText(dlg.FileName),
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new InvalidOperationException("Boş dosya.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Tema okunamadı: " + ex.Message, "rantix", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Yalnızca tanınan, geçerli değerleri uygula
            var s = Settings.Current;
            if (t.Style is "notch" or "island") s.Style = t.Style;
            if (t.Theme is "dark" or "light" or "custom") s.Theme = t.Theme;
            if (Theme.TryParseColor(t.Primary, out var p)) s.ThemePrimary = Theme.ToHex(p);
            if (Theme.TryParseColor(t.Secondary, out var c)) s.ThemeSecondary = Theme.ToHex(c);
            if (t.Width is double w) s.Width = Math.Clamp(Math.Round(w), 140, 320);
            if (t.Height is double h) s.Height = Math.Clamp(Math.Round(h), 24, 44);
            if (t.CornerRadius is double r) s.CornerRadius = Math.Clamp(Math.Round(r), 0, 22);
            if (t.CollapsedMusic is "status" or "lyrics" or "both" or "none") s.CollapsedMusic = t.CollapsedMusic;
            LoadFrom(s);
            Settings.Save();
            notch.ApplySettings();
        }

        protected override void OnClosed(EventArgs e)
        {
            Settings.Save();
            base.OnClosed(e);
        }
    }
}
