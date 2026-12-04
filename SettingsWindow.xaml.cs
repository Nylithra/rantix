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
            LoadFrom(Settings.Current);
        }

        void LoadFrom(Settings s)
        {
            loading = true;
            StyleBox.SelectedItem = StyleBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.Style) ?? StyleBox.Items[0];
            WidthSlider.Value = s.Width;
            HeightSlider.Value = s.Height;
            CornerSlider.Value = s.CornerRadius;
            DelaySlider.Value = s.HoverDelayMs;
            AutoHideBox.IsChecked = s.AutoHide;
            HoverBox.IsChecked = s.OpenOnHover;
            UpdateBox.IsChecked = s.AutoUpdate;
            MirrorBox.IsChecked = s.MirrorNotifications;
            MutedBox.Text = s.NotifyMutedApps;
            VersionText.Text = $"Sürüm v{Updater.Current.ToString(3)} · github.com/{Updater.Repo}";
            ChatNotchBox.IsChecked = s.ChatInNotch;
            CopyTextBox.IsChecked = s.CopyReceivedText;
            PresenceBox.IsChecked = s.ShareOnlineStatus;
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
            WidthVal.Text = $"{WidthSlider.Value:0}";
            HeightVal.Text = $"{HeightSlider.Value:0}";
            CornerVal.Text = $"{CornerSlider.Value:0}";
            DelayVal.Text = $"{DelaySlider.Value:0}";
            FocusVal.Text = $"{FocusSlider.Value:0}";
        }

        void Changed(object sender, RoutedEventArgs e)
        {
            if (loading || !IsInitialized) return;
            UpdateLabels();
            var s = Settings.Current;
            s.Style = (string)((ComboBoxItem)StyleBox.SelectedItem)?.Tag ?? "notch";
            s.Width = Math.Round(WidthSlider.Value);
            s.Height = Math.Round(HeightSlider.Value);
            s.CornerRadius = Math.Round(CornerSlider.Value);
            s.HoverDelayMs = (int)DelaySlider.Value;
            s.AutoHide = AutoHideBox.IsChecked == true;
            s.OpenOnHover = HoverBox.IsChecked == true;
            s.AutoUpdate = UpdateBox.IsChecked == true;
            s.MirrorNotifications = MirrorBox.IsChecked == true;
            s.ChatInNotch = ChatNotchBox.IsChecked == true;
            s.CopyReceivedText = CopyTextBox.IsChecked == true;
            bool share = PresenceBox.IsChecked == true;
            if (share != s.ShareOnlineStatus) { s.ShareOnlineStatus = share; notch.Peers.UpdatePresenceSharing(); }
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
            s.Style = d.Style; s.Width = d.Width; s.Height = d.Height; s.CornerRadius = d.CornerRadius;
            s.HoverDelayMs = d.HoverDelayMs; s.AutoHide = d.AutoHide; s.HideInFullscreen = d.HideInFullscreen;
            s.OpenOnHover = d.OpenOnHover; s.ChatInNotch = d.ChatInNotch; s.CopyReceivedText = d.CopyReceivedText; s.NotchX = d.NotchX;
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
