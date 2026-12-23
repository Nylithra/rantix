using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Rantix
{
    /// <summary>Kodla kurulan küçük pencereler için yardımcılar.</summary>
    static class Ui
    {
        public static TextBlock Text(string t, double size = 14, bool muted = false, FontWeight? weight = null) => new()
        {
            Text = t, FontSize = size, TextWrapping = TextWrapping.Wrap,
            Foreground = muted ? new SolidColorBrush(Color.Parse("#8B8FA7")) : Brushes.White,
            FontWeight = weight ?? FontWeight.Normal
        };

        public static Button Btn(string t, bool accent = false)
        {
            var b = new Button { Content = t, Padding = new Thickness(14, 8) };
            b.Classes.Add(accent ? "accent" : "ghost");
            return b;
        }

        public static Window Win(string title, double w, Control content) => new()
        {
            Title = title, Width = w, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border { Padding = new Thickness(22), Child = content }
        };
    }

    static class Dialogs
    {
        public static async Task<bool> Confirm(Window owner, string message)
        {
            bool result = false;
            var yes = Ui.Btn("Evet", true);
            var no = Ui.Btn("Vazgeç");
            var w = Ui.Win("rantix", 420, new StackPanel
            {
                Spacing = 18,
                Children =
                {
                    Ui.Text(message),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { no, yes } }
                }
            });
            yes.Click += (s, e) => { result = true; w.Close(); };
            no.Click += (s, e) => w.Close();
            await w.ShowDialog(owner);
            return result;
        }
    }

    /// <summary>PC ID ile eşleme (kişi ya da kendi cihazım).</summary>
    sealed class PairWindow : Window
    {
        public PairWindow(PeerService peers, string presetId)
        {
            Title = "Bilgisayar eşle";
            Width = 440; SizeToContent = SizeToContent.Height; CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var id = new TextBox { Watermark = "Diğer bilgisayarın PC ID'si (ör. 123 456 789)", Text = presetId ?? "", FontSize = 16 };
            var own = new CheckBox { Content = "Bu benim de bilgisayarım (hesabımı eşitle)" };
            var ownNote = Ui.Text("Kendi cihazınız olarak eklenirse kişileriniz, gruplarınız ve sohbetleriniz iki bilgisayar arasında eşitlenir. Başkasının bilgisayarı için işaretlemeyin.", 12);
            ownNote.Foreground = new SolidColorBrush(Color.Parse("#FBBF24"));
            ownNote.IsVisible = false;
            own.IsCheckedChanged += (s, e) => ownNote.IsVisible = own.IsChecked == true;
            var codeLbl = Ui.Text("Diğer ekranda bu kod görünmeli:", 12, muted: true);
            var code = new TextBlock { FontSize = 28, FontWeight = FontWeight.Bold, FontFamily = new FontFamily("DejaVu Sans Mono,monospace") };
            var codeBox = new StackPanel { Spacing = 2, IsVisible = false, Children = { codeLbl, code } };
            var status = Ui.Text("", 13, muted: true);
            var go = Ui.Btn("Eşle", true);
            var close = Ui.Btn("Kapat");

            Content = new Border
            {
                Padding = new Thickness(22),
                Child = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        Ui.Text("Bilgisayar eşle", 20, weight: FontWeight.Bold),
                        Ui.Text("Diğer bilgisayarda rantix açık olmalı. PC ID'yi girin; karşı taraf isteği kodu karşılaştırıp onaylar.", 13, muted: true),
                        id, own, ownNote, codeBox, status,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { close, go } }
                    }
                }
            };

            close.Click += (s, e) => Close();
            bool busy = false;
            async void Start()
            {
                if (busy) return;
                // Gizli asistan: 000817 → normal eşleme yerine asistan kişisini ekle ve sohbeti aç
                var digits = new string((id.Text ?? "").Where(char.IsDigit).ToArray());
                if (digits == "000817")
                {
                    var a = peers.EnableAssistant();
                    ((App)Avalonia.Application.Current).OpenChat(a);
                    Close();
                    return;
                }
                busy = true; go.IsEnabled = false; id.IsEnabled = own.IsEnabled = false;
                codeBox.IsVisible = false;
                try
                {
                    var link = own.IsChecked == true;
                    var p = await peers.PairAsync(id.Text,
                        c => Avalonia.Threading.Dispatcher.UIThread.Post(() => { code.Text = c; codeBox.IsVisible = true; }),
                        st => Avalonia.Threading.Dispatcher.UIThread.Post(() => status.Text = st), own: link);
                    status.Text = link ? $"{p.Name} cihazlarınıza eklendi ✓  Kişiler, gruplar ve sohbetler eşitlendi." : $"{p.Name} eşlendi ✓";
                    status.Foreground = new SolidColorBrush(Color.Parse("#22C55E"));
                    id.Text = "";
                }
                catch (Exception ex)
                {
                    status.Text = ex is OperationCanceledException ? "Zaman aşımı: onay gelmedi." : ex.Message;
                    status.Foreground = new SolidColorBrush(Color.Parse("#F87171"));
                }
                finally { busy = false; go.IsEnabled = true; id.IsEnabled = own.IsEnabled = true; codeBox.IsVisible = false; }
            }
            go.Click += (s, e) => Start();
            id.KeyDown += (s, e) => { if (e.Key == Avalonia.Input.Key.Enter) Start(); };
            Opened += (s, e) => { if (!string.IsNullOrEmpty(presetId)) Start(); else id.Focus(); };
        }
    }

    /// <summary>Grup kurma ya da kurucunun üye eklemesi.</summary>
    sealed class GroupWindow : Window
    {
        public GroupWindow(PeerService peers, Group g)
        {
            Title = g == null ? "Yeni grup" : g.Name;
            Width = 420; SizeToContent = SizeToContent.Height; CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var name = new TextBox { Watermark = "Grup adı", Text = g?.Name ?? "", IsVisible = g == null };
            var contacts = peers.Peers.Where(p => !p.Own && (g == null || !g.Members.Any(m => m.AllIds.Any(p.Has)))).ToList();
            var boxes = contacts.Select(p => new CheckBox { Content = $"{p.Name}  ·  {p.IdText}", Tag = p }).ToList();
            var list = new StackPanel { Spacing = 2 };
            foreach (var b in boxes) list.Children.Add(b);
            if (boxes.Count == 0) list.Children.Add(Ui.Text(g == null ? "Önce kişi eşleyin." : "Eklenecek başka kişi yok.", 13, muted: true));
            var status = Ui.Text("", 13, muted: true);
            var ok = Ui.Btn(g == null ? "Grubu kur" : "Ekle", true);
            var close = Ui.Btn("Kapat");
            Content = new Border
            {
                Padding = new Thickness(22),
                Child = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        Ui.Text(g == null ? "Yeni grup" : "Üye ekle", 20, weight: FontWeight.Bold),
                        name,
                        new ScrollViewer { MaxHeight = 300, Content = list },
                        status,
                        new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { close, ok } }
                    }
                }
            };
            close.Click += (s, e) => Close();
            ok.Click += async (s, e) =>
            {
                var sel = boxes.Where(b => b.IsChecked == true).Select(b => (Peer)b.Tag).ToList();
                if (sel.Count == 0) { status.Text = "En az bir kişi seçin."; return; }
                ok.IsEnabled = false;
                try
                {
                    string warn;
                    if (g == null) (_, warn) = await peers.CreateGroupAsync(name.Text, sel);
                    else warn = await peers.AddMembersAsync(g, sel);
                    if (warn == null) Close(); else { status.Text = warn; ok.IsEnabled = true; }
                }
                catch (Exception ex) { status.Text = ex.Message; ok.IsEnabled = true; }
            };
        }
    }

    sealed class SettingsWindow : Window
    {
        public SettingsWindow(PeerService peers, MainWindow main)
        {
            Title = "Ayarlar";
            Width = 460; SizeToContent = SizeToContent.Height; CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var S = Settings.Current;

            var name = new TextBox { Text = S.DeviceName };
            var online = new CheckBox { Content = "Çevrimiçi durumumu eşli kişilere göster", IsChecked = S.ShareOnlineStatus };
            var act = new CheckBox { Content = "Ne yaptığımı göster (“… dinliyor”, “… oynuyor”)", IsChecked = S.ShareActivity };
            var notchBox = new CheckBox { Content = "Ekranın üstünde çentik göster", IsChecked = S.LinuxNotch };
            var hover = new CheckBox { Content = "Çentik üzerine gelince açılsın", IsChecked = S.OpenOnHover };
            var auto = new CheckBox { Content = "Oturum açılınca başlat", IsChecked = AutoStart.IsEnabled };
            var folder = new TextBox { Text = S.ReceiveDir, IsReadOnly = true };
            var pick = Ui.Btn("Değiştir");
            var open = Ui.Btn("Aç");
            var save = Ui.Btn("Kaydet", true);
            var quit = Ui.Btn("rantix'ten çık");
            var tools = new List<string>();
            if (!Sh.Has("xprop")) tools.Add("x11-utils (program adı için)");
            if (!Sh.Has("notify-send")) tools.Add("libnotify-bin (bildirimler için)");

            var stack = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    Ui.Text("Ayarlar", 20, weight: FontWeight.Bold),
                    Ui.Text("Bilgisayar adı", 12, muted: true), name,
                    notchBox, hover, online, act, auto,
                    Ui.Text("Gelen dosyalar", 12, muted: true),
                    new DockPanel { Children = { Dock(open), Dock(pick), folder } },
                    Ui.Text($"PC ID {Settings.FormatId(peers.MyId)} · sürüm {typeof(App).Assembly.GetName().Version?.ToString(3)}", 12, muted: true),
                }
            };
            if (tools.Count > 0) stack.Children.Add(Ui.Text("Eksik araçlar: " + string.Join(", ", tools) + ". Kurmak için: sudo apt install x11-utils libnotify-bin", 12, muted: true));
            stack.Children.Add(new DockPanel
            {
                Children = { Dock(save, Avalonia.Controls.Dock.Right), Dock(quit, Avalonia.Controls.Dock.Left) }
            });
            Content = new Border { Padding = new Thickness(22), Child = stack };

            pick.Click += async (s, e) =>
            {
                var r = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Gelen dosyalar klasörü" });
                var p = r.FirstOrDefault()?.TryGetLocalPath();
                if (p != null) folder.Text = p;
            };
            open.Click += (s, e) => Desktop.Open(folder.Text);
            quit.Click += (s, e) => { Close(); main.ReallyClose(); ((App)Application.Current).Quit(); };
            save.Click += (s, e) =>
            {
                var n = name.Text?.Trim();
                if (!string.IsNullOrEmpty(n)) S.DeviceName = n.Length > 40 ? n[..40] : n;
                bool presenceChanged = S.ShareOnlineStatus != (online.IsChecked == true) || S.ShareActivity != (act.IsChecked == true);
                S.ShareOnlineStatus = online.IsChecked == true;
                S.ShareActivity = act.IsChecked == true;
                if (folder.Text != S.ReceiveDir) S.ReceiveFolder = folder.Text;
                S.OpenOnHover = hover.IsChecked == true;
                if (S.LinuxNotch != (notchBox.IsChecked == true))
                {
                    S.LinuxNotch = notchBox.IsChecked == true;
                    if (S.LinuxNotch) ((App)Application.Current).ShowNotch(); else ((App)Application.Current).HideNotch();
                }
                Settings.Save();
                try { AutoStart.Set(auto.IsChecked == true); } catch { }
                if (presenceChanged) { peers.UpdatePresenceSharing(); peers.RefreshActivity(); }
                main.RefreshMe();
                Close();
            };
        }

        static Control Dock(Control c, Avalonia.Controls.Dock d = Avalonia.Controls.Dock.Right)
        {
            DockPanel.SetDock(c, d);
            c.Margin = d == Avalonia.Controls.Dock.Right ? new Thickness(6, 0, 0, 0) : new Thickness(0);
            return c;
        }
    }
}
