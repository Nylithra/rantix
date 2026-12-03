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
            ChatNotchBox.IsChecked = s.ChatInNotch;
            CopyTextBox.IsChecked = s.CopyReceivedText;
            FullscreenBox.IsChecked = s.HideInFullscreen;
            TrackBox.IsChecked = s.TrackToasts;
            ClipBox.IsChecked = s.ClipboardEnabled;
            ShotBox.IsChecked = s.ScreenshotToasts;
            SuggestBox.IsChecked = s.MusicSuggestions;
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
            s.ChatInNotch = ChatNotchBox.IsChecked == true;
            s.CopyReceivedText = CopyTextBox.IsChecked == true;
            s.HideInFullscreen = FullscreenBox.IsChecked == true;
            s.TrackToasts = TrackBox.IsChecked == true;
            s.ClipboardEnabled = ClipBox.IsChecked == true;
            s.ScreenshotToasts = ShotBox.IsChecked == true;
            s.MusicSuggestions = SuggestBox.IsChecked == true;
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
