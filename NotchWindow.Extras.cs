using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Media;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Rantix
{
    /// <summary>Bildirimdeki düğme: simge, ipucu, eylem. KeepOpen değilse tıklayınca bildirim kapanır.</summary>
    public record ToastAction(string Glyph, string Tip, Action Run, bool KeepOpen = false);

    /// <summary>
    /// v4.1 eklemeleri: pil bildirimleri, indirme bildirimleri, çentikte tekerlek/orta tık, bildirim düğmeleri,
    /// pano araması, hatırlatıcılar, tıklanabilir kutucuklar, gelen aktarım ilerlemesi,
    /// Cihazlarım arasında pano eşitleme ve uzaktan medya kontrolü.
    /// </summary>
    public partial class NotchWindow
    {
        readonly DownloadWatcher downloads = new();
        readonly ReminderStore reminders = new();
        ICollectionView clipView;
        string clipFilter = "all";
        int focusMin;
        int toastSeq, receivingSeq = -1;
        string lastRemoteClip;

        // ================================================================ kurulum

        /// <summary>Kurucuda, InitializeComponent'ten sonra.</summary>
        void InitExtras()
        {
            clipView = CollectionViewSource.GetDefaultView(Clipboard_.Items);
            clipView.Filter = ClipMatch;
            ClipList.ItemsSource = clipView;
            mediaBroadcastTimer.Tick += (s, e) => { mediaBroadcastTimer.Stop(); BroadcastMyMedia(); };
        }

        /// <summary>OnLoaded'da, eşli bilgisayar servisi başladıktan sonra.</summary>
        void StartExtras()
        {
            downloads.Completed += OnDownloadCompleted;
            downloads.Start(Dispatcher);

            reminders.Changed += RefreshReminderTiles;
            reminders.Load();
            RefreshReminderTiles();

            Clipboard_.Copied += text => { if (text != lastRemoteClip) Peers.BroadcastClip(text); };
            Peers.ClipReceived += OnRemoteClip;
            Peers.RemoteMediaChanged += (p, m) => { remotes[p.Id] = (p, m); UpdateRemotePanel(); };
            Peers.MediaQueried += p => BroadcastMyMedia(p);
            Peers.MediaCommand += OnRemoteMediaCommand;
            Peers.Receiving += OnReceiving;
            Peers.AccountChanged += () => { QueryRemoteMedia(); };

            // Sunucu bağlantısı kurulduktan sonra diğer cihazlarımın ne çaldığını sor, kendi durumumu bildir
            StartTools();

            var once = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            once.Tick += (s, e) => { once.Stop(); QueryRemoteMedia(); };
            once.Start();
        }

        void StopExtras() { downloads.Stop(); StopTools(); }

        /// <summary>Saniyede bir (Slow_Tick).</summary>
        void ExtrasTick()
        {
            if (tick % 5 == 0) CheckBattery();
            foreach (var r in reminders.TakeDue(DateTime.Now)) FireReminder(r);
            if (tick % 10 == 0) UpdateRemotePanel();
            ToolsTick();
        }

        // ================================================================ bildirim düğmeleri

        bool ToastInteractive => toastClick != null || ToastActions.Children.Count > 0;

        void SetToastActions(IList<ToastAction> actions)
        {
            ToastActions.Children.Clear();
            ToastActions.Visibility = actions == null || actions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (actions == null) return;
            var style = (Style)FindResource("IconBtn");
            foreach (var a in actions)
            {
                var b = new Button { Style = style, Content = a.Glyph, FontSize = 14, Padding = new Thickness(7), ToolTip = a.Tip, Margin = new Thickness(2, 0, 0, 0) };
                b.Click += (s, e) =>
                {
                    e.Handled = true;
                    if (!a.KeepOpen) GoTo(Mode.Collapsed);
                    try { a.Run(); } catch (Exception ex) { App.Log(ex); }
                };
                ToastActions.Children.Add(b);
            }
        }

        double ToastActionsWidth => ToastActions.Children.Count * 36;

        /// <summary>Gönder düğmesi: tek eşli bilgisayar varsa ona, birden çoksa seçim menüsü.</summary>
        void SendWithPicker(Func<List<SendItem>> make)
        {
            var peers = Peers.Peers.ToList();
            if (peers.Count == 0) return;
            void Go(Peer p)
            {
                List<SendItem> items;
                try { items = make(); } catch (Exception ex) { Toast("", "Gönderilemedi", ex.Message, seconds: 4); return; }
                if (items == null || items.Count == 0) { Toast("", "Gönderilecek bir şey bulunamadı"); return; }
                _ = SendItems(p, items);
            }
            if (peers.Count == 1) { Go(peers[0]); return; }
            var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            menu.Items.Add(new MenuItem { Header = "Şu bilgisayara gönder:", IsEnabled = false });
            foreach (var p in peers)
            {
                var mi = new MenuItem { Header = p.Name + (p.Own ? "  (cihazım)" : "") };
                mi.Click += (s, e) => Go(p);
                menu.Items.Add(mi);
            }
            OpenMenu(menu);
        }

        bool menuOpen;

        /// <summary>Menü açıkken imleç karttan çıkmış sayılır; kart menünün altında kapanmasın.</summary>
        void OpenMenu(ContextMenu menu)
        {
            // Çentik kendini sık sık en üste aldığından imlecin yerinde açılan menünün üstünü örter;
            // menüyü imlecin hizasında ama kartın hemen altında aç.
            if (menu.Placement == System.Windows.Controls.Primitives.PlacementMode.MousePoint && !Side)
            {
                var pos = Mouse.GetPosition(Island);
                menu.PlacementTarget = Island;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
                menu.HorizontalOffset = Math.Max(0, pos.X);
                menu.VerticalOffset = Island.ActualHeight + 4;
            }
            menu.Opened += (s, e) => { menuOpen = true; leaveTimer.Stop(); toastTimer.Stop(); };
            menu.Closed += (s, e) =>
            {
                menuOpen = false;
                if (mode == Mode.Expanded && !Island.IsMouseOver) { leaveTimer.Interval = TimeSpan.FromMilliseconds(350); leaveTimer.Start(); }
                if (mode == Mode.Toast) { toastTimer.Interval = TimeSpan.FromSeconds(1.5); toastTimer.Start(); }
            };
            menu.IsOpen = true;
        }

        static void ShowInFolder(string path)
        {
            try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
        }

        static void CopyImageFile(string path)
        {
            try
            {
                var bmp = BitmapFrame.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Clipboard.SetImage(bmp);
            }
            catch { }
        }

        List<ToastAction> ScreenshotActions(string path)
        {
            var list = new List<ToastAction>();
            if (path != null)
            {
                list.Add(new ToastAction("", "Resmi panoya kopyala", () => CopyImageFile(path)));
                list.Add(new ToastAction("", "Klasörde göster", () => ShowInFolder(path)));
            }
            if (Peers.Peers.Count > 0)
                list.Add(new ToastAction("", "Eşli bilgisayara gönder", () => SendWithPicker(() =>
                    path != null ? new List<SendItem> { new SendItem { Path = path, Name = System.IO.Path.GetFileName(path) } }
                                 : DropExtractor.Extract(Clipboard.GetDataObject()))));
            return list;
        }

        // ================================================================ pil

        bool? lastCharging;
        bool warned20, warned10, notifiedFull;

        void CheckBattery()
        {
            var b = Battery.Get();
            if (b == null) return;
            var (pct, ch) = b.Value;
            bool first = lastCharging == null;
            bool changed = !first && ch != lastCharging;
            lastCharging = ch;
            if (first)
            {
                // Açılışta zaten düşükse uyarıları baştan say
                warned20 = pct <= 20; warned10 = pct <= 10; notifiedFull = pct >= 100;
                return;
            }
            if (ch) { if (pct > 20) warned20 = false; if (pct > 10) warned10 = false; }
            else if (pct < 95) notifiedFull = false;
            if (!S.BatteryToasts) return;

            var glyph = Battery.Glyph(pct, ch);
            if (changed)
            {
                if (fsHidden) return;
                if (mode == Mode.Expanded) return;
                Toast(glyph, ch ? "Şarj oluyor" : "Şarj kablosu çıkarıldı", ch ? "Güç kaynağına bağlandı" : "Pille çalışıyor",
                      progress: pct / 100.0, right: pct + "%", leftBrush: ch ? new SolidColorBrush(Green) : null, seconds: 2.6);
                return;
            }
            if (!ch && pct <= 10 && !warned10)
            {
                warned10 = warned20 = true;
                AddFeed(glyph, "Pil çok azaldı", pct + "% · şarj aletini takın");
                if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
                Toast(glyph, "Pil çok azaldı", "Şarj aletini takın", progress: pct / 100.0, right: pct + "%", leftBrush: new SolidColorBrush(Red), seconds: 8);
                Native.SetTopmost(hwnd);
            }
            else if (!ch && pct <= 20 && !warned20)
            {
                warned20 = true;
                AddFeed(glyph, "Pil azalıyor", pct + "%");
                if (mode != Mode.Expanded && !fsHidden)
                    Toast(glyph, "Pil azalıyor", "Şarj etmeyi unutmayın", progress: pct / 100.0, right: pct + "%", seconds: 5);
            }
            else if (ch && pct >= 100 && !notifiedFull)
            {
                notifiedFull = true;
                if (mode != Mode.Expanded && !fsHidden)
                    Toast(glyph, "Pil doldu", "Şarj kablosunu çıkarabilirsiniz", progress: 1, right: "100%", leftBrush: new SolidColorBrush(Green), seconds: 4);
            }
        }

        // ================================================================ indirmeler

        static string SizeText(long b) =>
            b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : b >= 1L << 20 ? $"{b / (double)(1L << 20):0.0} MB" : $"{Math.Max(1, b / 1024)} KB";

        void OnDownloadCompleted(string path)
        {
            if (!S.DownloadToasts) return;
            var name = System.IO.Path.GetFileName(path);
            long len = 0;
            try { len = new System.IO.FileInfo(path).Length; } catch { }
            AddFeed("", "İndirildi: " + name, SizeText(len));
            if (fsHidden || mode == Mode.Expanded || mode == Mode.Drop) return;
            var actions = new List<ToastAction>
            {
                new("", "Aç", () => OpenFile(path)),
                new("", "Klasörde göster", () => ShowInFolder(path))
            };
            if (Peers.Peers.Count > 0)
                actions.Add(new("", "Eşli bilgisayara gönder", () => SendWithPicker(() =>
                    new List<SendItem> { new SendItem { Path = path, Name = name } })));
            var img = IsImageFile(path) ? ScreenshotWatcher.LoadFile(path) : null;
            Toast("", "İndirme tamamlandı", name, right: img == null ? SizeText(len) : null, preview: img, seconds: 6,
                  onClick: () => ShowInFolder(path), actions: actions);
            Native.SetTopmost(hwnd);
        }

        // ================================================================ gelen aktarım ilerlemesi

        void OnReceiving(Peer p, string name, double frac)
        {
            bool mine = receivingSeq == toastSeq && mode == Mode.Toast;
            if (frac < 0)
            {
                if (mine) Toast("", $"{p.Name}: aktarım yarıda kaldı", name, seconds: 4);
                receivingSeq = -1;
                return;
            }
            if (mode == Mode.Expanded || fsHidden) return;
            var pct = $"%{Math.Round(frac * 100)}";
            if (!mine)
            {
                Toast("", $"{p.Name} gönderiyor", name, progress: frac, right: pct, seconds: 120);
                receivingSeq = toastSeq;
                Native.SetTopmost(hwnd);
            }
            else
            {
                ToastBarScale.ScaleX = Math.Clamp(frac, 0, 1);
                ToastRight.Text = pct;
            }
            if (frac >= 1)
            {
                // Bitti: "… bir dosya gönderdi" bildirimi birazdan gelir; gelmezse (sohbet açık) kendiliğinden kapansın
                toastTimer.Stop();
                toastTimer.Interval = TimeSpan.FromSeconds(1.5);
                toastTimer.Start();
                receivingSeq = -1;
            }
        }

        // ================================================================ çentikte tekerlek & orta tık

        void Island_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!S.NotchWheelVolume || fsHidden || mode == Mode.Expanded || mode == Mode.Drop) return;
            hoverTimer.Stop();
            float v = Math.Clamp(audio.Volume + (e.Delta > 0 ? 0.02f : -0.02f) * Math.Max(1, Math.Abs(e.Delta) / 120), 0f, 1f);
            if (audio.SpeakerMuted && e.Delta > 0) audio.SetSpeakerMute(false);
            audio.SetVolume(v);
            UpdateMiniVolume(v, audio.SpeakerMuted);
            bool muted = audio.SpeakerMuted;
            Toast(VolGlyph(muted, v), muted ? "Ses kapalı" : "Ses", null, muted ? 0 : v, right: muted ? "" : $"{Math.Round(v * 100)}%", seconds: 1.6);
            e.Handled = true;
        }

        void Island_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || !S.NotchWheelVolume || mode == Mode.Expanded) return;
            e.Handled = true;
            hoverTimer.Stop();
            if (!media.HasSession) { Toast("", "Çalan bir şey yok", seconds: 1.6); return; }
            bool wasPlaying = media.IsPlaying;
            media.PlayPause();
            Brush cover = media.Cover != null ? new ImageBrush(media.Cover) { Stretch = Stretch.UniformToFill } : null;
            Toast(wasPlaying ? "" : "", wasPlaying ? "Duraklatıldı" : "Çalıyor", media.Title, leftBrush: cover, seconds: 1.8);
        }

        // ================================================================ pano araması

        bool ClipMatch(object o)
        {
            if (o is not ClipItem c) return false;
            if (clipFilter == "links" && !ClipboardService.IsLink(c.Text.Trim())) return false;
            if (clipFilter == "pinned" && !c.Pinned) return false;
            var q = ClipSearch?.Text?.Trim();
            return string.IsNullOrEmpty(q) || c.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase);
        }

        void UpdateClipEmpty()
        {
            if (clipView == null) return;
            bool filtered = clipFilter != "all" || !string.IsNullOrWhiteSpace(ClipSearch.Text);
            ClipEmpty.Text = Clipboard_.Items.Count == 0 ? "Kopyaladığınız metinler burada görünür."
                           : filtered ? "Eşleşen bir şey yok." : "";
            ClipEmpty.Visibility = clipView.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        }

        void ClipSearch_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // Çentik normalde odak çalmaz; yazmak için etkinleştir
            SetActivatable(true);
            Activate();
            ClipSearch.Focus();
        }

        void ClipSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            ClipSearchHint.Visibility = ClipSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            clipView?.Refresh();
            UpdateClipEmpty();
        }

        void ClipSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (ClipSearch.Text.Length > 0) ClipSearch.Text = "";
                else GoTo(Mode.Collapsed);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && clipView?.Cast<ClipItem>().FirstOrDefault() is ClipItem first)
            {
                Clipboard_.CopyBack(first);
                GoTo(Mode.Collapsed);
                Toast("", "Kopyalandı", first.Preview, seconds: 1.6);
                e.Handled = true;
            }
        }

        void ClipFilter_Click(object sender, RoutedEventArgs e)
        {
            clipFilter = (string)((Button)sender).Tag;
            ClipFilterAll.Opacity = clipFilter == "all" ? 1 : 0.5;
            ClipFilterLinks.Opacity = clipFilter == "links" ? 1 : 0.5;
            ClipFilterPinned.Opacity = clipFilter == "pinned" ? 1 : 0.5;
            clipView?.Refresh();
            UpdateClipEmpty();
        }

        /// <summary>Kart kapanırken: aramayı temizle, çentik yeniden odak çalmayan pencereye dönsün.</summary>
        void ResetClipSearch()
        {
            if (ClipSearch.IsKeyboardFocusWithin) { SetActivatable(false); Keyboard.ClearFocus(); }
            if (ClipSearch.Text.Length > 0) ClipSearch.Text = "";
        }

        bool ClipSearchFocused => tab == "clip" && ClipSearch.IsKeyboardFocusWithin;

        // ================================================================ odak & hatırlatıcılar

        void StartFocus(int minutes)
        {
            focusMin = minutes;
            focusEnd = DateTime.Now.AddMinutes(minutes);
            RefreshTiles();
            UpdateCollapsedContent();
        }

        void FocusTile_RightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            menu.Items.Add(new MenuItem { Header = "Odak süresi", IsEnabled = false });
            foreach (var m in new[] { 5, 10, 15, 25, 45, 60, 90 })
            {
                var mi = new MenuItem { Header = $"{m} dakika", IsChecked = focusEnd == null ? m == S.FocusMinutes : m == focusMin };
                mi.Click += (s, a) => StartFocus(m);
                menu.Items.Add(mi);
            }
            if (focusEnd != null)
            {
                var stop = new MenuItem { Header = "Odağı durdur" };
                stop.Click += (s, a) => { focusEnd = null; RefreshTiles(); UpdateCollapsedContent(); };
                menu.Items.Add(stop);
            }
            menu.Items.Add(new Separator());
            var rem = new MenuItem { Header = "Hatırlatıcı ekle…" };
            rem.Click += (s, a) => ShowReminderDialog();
            menu.Items.Add(rem);
            OpenMenu(menu);
        }

        void ShowReminderDialog()
        {
            GoTo(Mode.Collapsed);
            var dlg = new ReminderDialog();
            if (dlg.ShowDialog() == true) AddReminder(dlg.When, dlg.What);
        }

        public Reminder AddReminder(DateTime at, string text)
        {
            var r = reminders.Add(at, text);
            var when = at.Date == DateTime.Today ? at.ToString("HH:mm") : at.ToString("d MMM HH:mm", Tr);
            if (mode != Mode.Expanded) Toast("", "Hatırlatıcı kuruldu", $"{when} · {r.Text}", seconds: 3);
            return r;
        }

        void FireReminder(Reminder r)
        {
            bool late = DateTime.Now - r.At > TimeSpan.FromMinutes(2);
            var sub = "Hatırlatıcı · " + r.At.ToString("HH:mm") + (late ? " (bilgisayar kapalıyken geçti)" : "");
            AddFeed("", r.Text, sub);
            try { SystemSounds.Exclamation.Play(); } catch { }
            if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
            Toast("", r.Text, sub, seconds: 12, onClick: () => { });
            Native.SetTopmost(hwnd);
        }

        void RefreshReminderTiles()
        {
            foreach (var t in tiles.Where(x => x.ReminderId != null).ToList()) tiles.Remove(t);
            foreach (var r in reminders.Items)
            {
                var when = r.At.Date == DateTime.Today ? r.At.ToString("HH:mm") : r.At.ToString("d MMM HH:mm", Tr);
                tiles.Add(new TileItem { Id = "rem:" + r.Id, ReminderId = r.Id, Title = "⏰ " + when, Value = r.Text, Tip = "Hatırlatıcı · sağ tık: iptal et" });
            }
        }

        // ================================================================ betik kutucukları

        static bool OpenTarget(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return false;
            bool url = Uri.TryCreate(target, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https");
            if (!url && !System.IO.File.Exists(target) && !System.IO.Directory.Exists(target)) return false;
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); return true; }
            catch { return false; }
        }

        void ApiTile_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not TileItem t || !t.Clickable) return;
            e.Handled = true;
            GoTo(Mode.Collapsed);
            if (!OpenTarget(t.Open)) Toast("", "Açılamadı", t.Open, seconds: 3);
        }

        void ApiTile_RightClick(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not TileItem t) return;
            e.Handled = true;
            if (t.ReminderId != null) reminders.Remove(t.ReminderId);
            else tiles.Remove(t);
        }

        /// <summary>v4.1 uç noktaları. Tanınmazsa null.</summary>
        (int, string)? HandleApiExtra(string route, JsonElement? body)
        {
            switch (route)
            {
                case "POST /remind":
                {
                    var when = Str(body, "in") ?? Str(body, "at");
                    var text = Str(body, "text");
                    if (!ReminderStore.TryParseWhen(when, DateTime.Now, out var at))
                        return (400, "{\"error\":\"in/at anlaşılamadı (örn. 10, 10dk, 1sa30dk, 14:30)\"}");
                    var r = Dispatcher.Invoke(() => AddReminder(at, text));
                    return (200, JsonSerializer.Serialize(new { ok = true, id = r.Id, at = r.At }));
                }
                case "GET /reminders":
                {
                    var list = Dispatcher.Invoke(() => reminders.Items.Select(r => new { id = r.Id, at = r.At, text = r.Text }).ToList());
                    return (200, JsonSerializer.Serialize(list));
                }
                case "POST /reminders/remove":
                {
                    var id = Str(body, "id");
                    Dispatcher.Invoke(() => reminders.Remove(id));
                    return (200, "{\"ok\":true}");
                }
            }
            return null;
        }

        // ================================================================ pano eşitleme (Cihazlarım)

        void OnRemoteClip(Peer p, string text)
        {
            lastRemoteClip = text;
            if (!Clipboard_.SetFromRemote(text)) return;
            if (fsHidden || mode == Mode.Expanded || mode == Mode.Drop) return;
            var t = text.Replace("\r", " ").Replace("\n", " ").Trim();
            Toast("", $"{p.Name} panosundan", Short(t, 70), right: "panoda", seconds: 2.5);
        }

        // ================================================================ uzaktan medya (Cihazlarım)

        readonly Dictionary<string, (Peer p, RemoteMedia m)> remotes = new();
        readonly DispatcherTimer mediaBroadcastTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
        string lastMediaKey;
        Peer remoteShown;

        /// <summary>Ayarlar'da "Müzik: cihazlarımla paylaş" değişti.</summary>
        public void MediaSharingChanged()
        {
            if (S.ShareMedia) QueryRemoteMedia();
            else remotes.Clear();
            UpdateRemotePanel();
        }

        void QueryRemoteMedia()
        {
            if (!Peers.HasOwnDevices) return;
            Peers.QueryMedia();
            BroadcastMyMedia();
        }

        /// <summary>Medya değişince: şarkı ya da çalma durumu değiştiyse kısa bir gecikmeyle diğer cihazlarıma bildir.</summary>
        void OnMediaChangedExtra()
        {
            var key = media.HasSession ? $"{media.Title}|{media.Artist}|{media.IsPlaying}" : "";
            if (key == lastMediaKey) return;
            lastMediaKey = key;
            if (!Peers.HasOwnDevices) return;
            mediaBroadcastTimer.Stop();
            mediaBroadcastTimer.Start();
        }

        void BroadcastMyMedia(Peer only = null)
        {
            if (!Peers.HasOwnDevices) return;
            bool has = media.HasSession && !string.IsNullOrEmpty(media.Title);
            Peers.BroadcastMedia(has ? media.Title : null, has ? media.Artist : null, has ? media.SourceApp : null, has && media.IsPlaying, only);
        }

        void OnRemoteMediaCommand(Peer p, string cmd)
        {
            if (!media.HasSession) return;
            string label;
            switch (cmd)
            {
                case "play": label = media.IsPlaying ? "duraklattı" : "başlattı"; media.PlayPause(); break;
                case "next": label = "sonraki şarkıya geçti"; media.Next(); break;
                case "prev": label = "önceki şarkıya döndü"; media.Previous(); break;
                default: return;
            }
            AddFeed("", $"{p.Name} müziği {label}", media.Title);
            if (!fsHidden && mode != Mode.Expanded) Toast("", $"{p.Name} müziği {label}", media.Title, seconds: 2.2);
        }

        (Peer p, RemoteMedia m)? CurrentRemote()
        {
            if (!S.ShareMedia) return null;
            var c = remotes.Values
                .Where(x => x.m.HasTrack && x.p.Own && Peers.Peers.Contains(x.p) && x.p.Online != false
                            && (x.m.Playing || DateTime.Now - x.m.Updated < TimeSpan.FromMinutes(30)))
                .OrderByDescending(x => x.m.Playing).ThenByDescending(x => x.m.Updated)
                .ToList();
            return c.Count == 0 ? null : c[0];
        }

        double RemotePanelHeight => RemoteMediaPanel.Visibility == Visibility.Visible ? 46 : 0;

        void UpdateRemotePanel()
        {
            var cur = CurrentRemote();
            var vis = cur == null ? Visibility.Collapsed : Visibility.Visible;
            remoteShown = cur?.p;
            if (cur is (Peer p, RemoteMedia m))
            {
                RemoteDevice.Text = p.Name;
                RemoteTrack.Text = string.IsNullOrEmpty(m.Artist) ? m.Title : $"{m.Title} — {m.Artist}";
                RemotePlayBtn.Content = m.Playing ? "" : "";
                RemoteMediaPanel.ToolTip = $"{p.Name} bilgisayarında {(m.Playing ? "çalıyor" : "duraklatıldı")}" +
                                           (string.IsNullOrEmpty(m.App) ? "" : $" · {m.App}");
            }
            if (RemoteMediaPanel.Visibility == vis) return;
            RemoteMediaPanel.Visibility = vis;
            if (mode == Mode.Expanded && tab == "home") Animate(524, ExpandedHeight());
        }

        async void SendRemote(string cmd)
        {
            var p = remoteShown;
            if (p == null) return;
            if (cmd == "play" && remotes.TryGetValue(p.Id, out var r)) { r.m.Playing = !r.m.Playing; UpdateRemotePanel(); }
            if (!await Peers.SendMediaCommand(p, cmd))
                AddFeed("", $"{p.Name}: komut gönderilemedi", "Bilgisayar açık ve rantix v4.1 ya da üstü mü?");
        }

        void RemotePlay_Click(object sender, RoutedEventArgs e) => SendRemote("play");
        void RemoteNext_Click(object sender, RoutedEventArgs e) => SendRemote("next");
        void RemotePrev_Click(object sender, RoutedEventArgs e) => SendRemote("prev");
    }

    /// <summary>Hatırlatıcı ekleme penceresi (ne, ne zaman).</summary>
    public class ReminderDialog : Window
    {
        readonly TextBox what = new() { Margin = new Thickness(0, 4, 0, 12), Padding = new Thickness(4) };
        readonly TextBox when = new() { Margin = new Thickness(0, 4, 0, 8), Padding = new Thickness(4), Text = "10dk" };
        readonly TextBlock status = new() { Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        public DateTime When { get; private set; }
        public string What => what.Text.Trim();

        public ReminderDialog()
        {
            Title = "rantix · Hatırlatıcı";
            Width = 380; SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
#pragma warning disable WPF0001
            ThemeMode = ThemeMode.System;
#pragma warning restore WPF0001

            var quick = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var (label, val) in new[] { ("5 dk", "5dk"), ("15 dk", "15dk"), ("30 dk", "30dk"), ("1 saat", "1sa"), ("2 saat", "2sa") })
            {
                var b = new Button { Content = label, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6) };
                b.Click += (s, e) => when.Text = val;
                quick.Children.Add(b);
            }
            var ok = new Button { Content = "Kur", Padding = new Thickness(20, 6, 20, 6), IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
            var cancel = new Button { Content = "Vazgeç", Padding = new Thickness(14, 6, 14, 6), IsCancel = true };
            ok.Click += (s, e) => Confirm();
            when.TextChanged += (s, e) => Preview();

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(cancel); buttons.Children.Add(ok);

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock { Text = "Ne hatırlatılsın?" });
            root.Children.Add(what);
            root.Children.Add(new TextBlock { Text = "Ne zaman? (10, 10dk, 1sa30dk, 90sn ya da saat: 14:30)" });
            root.Children.Add(when);
            root.Children.Add(quick);
            root.Children.Add(status);
            root.Children.Add(buttons);
            Content = root;

            Theme.ApplyTo(this);
            Loaded += (s, e) => { what.Focus(); Preview(); };
        }

        void Preview()
        {
            status.Text = ReminderStore.TryParseWhen(when.Text, DateTime.Now, out var at)
                ? "Hatırlatma: " + (at.Date == DateTime.Today ? "bugün " : at.Date == DateTime.Today.AddDays(1) ? "yarın " : at.ToString("d MMM ")) + at.ToString("HH:mm")
                : "Süre anlaşılamadı.";
        }

        void Confirm()
        {
            if (!ReminderStore.TryParseWhen(when.Text, DateTime.Now, out var at)) { Preview(); when.Focus(); return; }
            When = at;
            DialogResult = true;
        }
    }
}
