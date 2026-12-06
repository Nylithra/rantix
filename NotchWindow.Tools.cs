using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Rantix
{
    /// <summary>
    /// v4.2 eklemeleri: Araçlar sekmesi (sayaç/kronometre, hızlı not, sistem durumu, takvim, kulaklık pili, dosya rafı),
    /// kamera bildirimi, parlaklık göstergesi, eşli kişilere dürtme ve şarkı gönderme.
    /// </summary>
    public partial class NotchWindow
    {
        readonly SysStats sys = new();
        readonly IcsCalendar cal = new();
        readonly ShelfStore shelf = new();
        readonly BrightnessWatcher brightWatch = new();
        readonly DispatcherTimer noteSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
        readonly HashSet<string> calNotified = new();
        Dictionary<string, int> headsets = new(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> headsetLowWarned = new(StringComparer.OrdinalIgnoreCase);
        bool camWasActive, shelfDragging, noteLoading, headsetBusy, calBusy;
        string camApp;

        // sayaç / kronometre
        DateTime? timerEnd;
        TimeSpan timerLeftPaused;
        bool timerPaused;
        int timerMinutes;
        DateTime? swStart;
        TimeSpan swAcc;

        // ================================================================ kurulum

        void StartTools()
        {
            shelf.Load();
            ShelfList.ItemsSource = shelf.Items;
            shelf.Items.CollectionChanged += (s, e) => { UpdateShelfEmpty(); if (mode == Mode.Expanded && tab == "tools") Animate(524, ExpandedHeight()); };
            UpdateShelfEmpty();

            noteLoading = true;
            NoteBox.Text = NoteStore.Load();
            noteLoading = false;
            NoteHint.Visibility = NoteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            noteSaveTimer.Tick += (s, e) => { noteSaveTimer.Stop(); NoteStore.Save(NoteBox.Text); };

            Peers.Poked += OnPoked;
            Peers.SongShared += OnSongShared;

            brightWatch.Changed += v => Dispatcher.BeginInvoke(() => OnBrightnessKey(v));
            brightWatch.Start();

            _ = RefreshCalendar();
            UpdateCalendarUi();
        }

        void StopTools()
        {
            brightWatch.Dispose();
            if (noteSaveTimer.IsEnabled) { noteSaveTimer.Stop(); NoteStore.Save(NoteBox.Text); }
        }

        /// <summary>Saniyede bir (ExtrasTick'ten).</summary>
        void ToolsTick()
        {
            var now = DateTime.Now;
            if (timerEnd != null && !timerPaused && now >= timerEnd) FireTimer();

            if (!calBusy && (S.CalendarUrl ?? "").Trim() != (cal.Source ?? "") || tick % 900 == 450) _ = RefreshCalendar();
            CheckCalendar(now);

            if (tick % 20 == 3) _ = RefreshHeadsets();

            if (mode == Mode.Expanded && tab == "tools")
            {
                sys.Sample();
                UpdateToolsUi();
            }
        }

        bool ToolsVisible => mode == Mode.Expanded && tab == "tools";

        // Sayaç + not + raf başlığı ~316 px; raf boşken açıklama satırı, doluyken en çok iki sıra öğe
        double ToolsHeight() => 322 + (shelf.Items.Count > 0 ? Math.Min(70, 30 * Math.Ceiling(shelf.Items.Count / 3.0)) : 34);

        void OnToolsShown()
        {
            sys.Sample();
            UpdateToolsUi();
            _ = RefreshHeadsets();
        }

        void UpdateToolsUi()
        {
            // sayaç
            var now = DateTime.Now;
            if (timerEnd != null)
            {
                var left = timerPaused ? timerLeftPaused : timerEnd.Value - now;
                TimerLabel.Text = timerPaused ? $"Sayaç · {timerMinutes} dk · duraklatıldı" : $"Sayaç · {timerMinutes} dk · bitiş {timerEnd:HH:mm}";
                TimerBig.Text = Fmt(left);
                TimerPauseBtn.Content = timerPaused ? "" : "";
            }
            else if (swStart != null || swAcc > TimeSpan.Zero)
            {
                TimerLabel.Text = swStart != null ? "Kronometre" : "Kronometre · duraklatıldı";
                TimerBig.Text = Fmt(StopwatchElapsed);
                TimerPauseBtn.Content = swStart != null ? "" : "";
            }
            else
            {
                TimerLabel.Text = "Sayaç";
                TimerBig.Text = "0:00";
                TimerPauseBtn.Content = "";
            }
            StopwatchBtn.Content = swStart != null ? "Kronometre ⏸" : swAcc > TimeSpan.Zero ? "Kronometre ▶" : "Kronometre";

            // sistem
            SysCpu.Text = $"%{sys.Cpu}";
            SysRam.Text = sys.RamTotalGb > 0 ? $"{sys.RamUsedGb:0.0} / {sys.RamTotalGb:0} GB" : $"%{sys.Ram}";
            double barW = 166;
            SysCpuBar.Width = barW * sys.Cpu / 100.0;
            SysRamBar.Width = barW * sys.Ram / 100.0;
            SysNet.Text = $"↓ {SysStats.Speed(sys.Down)}   ↑ {SysStats.Speed(sys.Up)}";

            UpdateCalendarUi();
        }

        /// <summary>Kapalı çentiğin sağında gösterilecek araç bilgisi (sayaç > kronometre > yaklaşan toplantı).</summary>
        bool ToolsMini(out string icon, out string text)
        {
            var now = DateTime.Now;
            if (timerEnd != null)
            {
                icon = timerPaused ? "" : "";
                text = Fmt(timerPaused ? timerLeftPaused : timerEnd.Value - now);
                return true;
            }
            if (swStart != null) { icon = ""; text = Fmt(StopwatchElapsed); return true; }
            var next = cal.Upcoming(now, 1).FirstOrDefault();
            int lead = Math.Max(S.CalendarLeadMinutes, 1);
            if (next != null && next.Start > now && next.Start - now <= TimeSpan.FromMinutes(lead))
            {
                icon = "";
                text = $"{Math.Max(1, (int)Math.Ceiling((next.Start - now).TotalMinutes))} dk";
                return true;
            }
            icon = text = null;
            return false;
        }

        // ================================================================ sayaç / kronometre

        TimeSpan StopwatchElapsed => swAcc + (swStart != null ? DateTime.Now - swStart.Value : TimeSpan.Zero);

        public void StartTimer(int minutes)
        {
            minutes = Math.Clamp(minutes, 1, 24 * 60);
            timerMinutes = minutes;
            timerEnd = DateTime.Now.AddMinutes(minutes);
            timerPaused = false;
            UpdateToolsUi();
            UpdateCollapsedContent();
        }

        void TimerPreset_Click(object sender, RoutedEventArgs e)
        {
            var tag = (string)((Button)sender).Tag;
            if (tag == "+1")
            {
                if (timerEnd == null) { StartTimer(1); return; }
                timerMinutes += 1;
                if (timerPaused) timerLeftPaused += TimeSpan.FromMinutes(1);
                else timerEnd = timerEnd.Value.AddMinutes(1);
                UpdateToolsUi();
                return;
            }
            StartTimer(int.Parse(tag));
        }

        void TimerPause_Click(object sender, RoutedEventArgs e)
        {
            if (timerEnd != null)
            {
                if (timerPaused) { timerEnd = DateTime.Now + timerLeftPaused; timerPaused = false; }
                else { timerLeftPaused = timerEnd.Value - DateTime.Now; timerPaused = true; }
            }
            else ToggleStopwatch();
            UpdateToolsUi();
            UpdateCollapsedContent();
        }

        void TimerStop_Click(object sender, RoutedEventArgs e)
        {
            if (timerEnd != null) { timerEnd = null; timerPaused = false; }
            else { swStart = null; swAcc = TimeSpan.Zero; }
            UpdateToolsUi();
            UpdateCollapsedContent();
        }

        void Stopwatch_Click(object sender, RoutedEventArgs e) { ToggleStopwatch(); UpdateToolsUi(); UpdateCollapsedContent(); }

        void ToggleStopwatch()
        {
            if (swStart != null) { swAcc += DateTime.Now - swStart.Value; swStart = null; }
            else swStart = DateTime.Now;
        }

        void FireTimer()
        {
            int m = timerMinutes;
            timerEnd = null;
            timerPaused = false;
            try { SystemSounds.Exclamation.Play(); } catch { }
            AddFeed("", "Süre doldu", $"{m} dakikalık sayaç");
            if (mode == Mode.Expanded && !ChatFocused) GoTo(Mode.Collapsed);
            Toast("", "Süre doldu", $"{m} dakikalık sayaç", seconds: 10,
                  actions: new[] { new ToastAction("", "Aynı süreyi yeniden başlat", () => StartTimer(m)) });
            Native.SetTopmost(hwnd);
            UpdateCollapsedContent();
        }

        // ================================================================ hızlı not

        bool NoteFocused => tab == "tools" && NoteBox.IsKeyboardFocusWithin;

        void NoteBox_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (NoteBox.IsKeyboardFocusWithin) return;
            // Çentik normalde odak çalmaz; yazmak için etkinleştir
            SetActivatable(true);
            Activate();
            NoteBox.Focus();
        }

        void NoteBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            NoteHint.Visibility = NoteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (noteLoading) return;
            noteSaveTimer.Stop();
            noteSaveTimer.Start();
        }

        void NoteBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; GoTo(Mode.Collapsed); }
        }

        /// <summary>Kart kapanırken / sekme değişirken: not kaydedilir, çentik yeniden odak çalmayan pencereye döner.</summary>
        void ResetNote()
        {
            if (noteSaveTimer.IsEnabled) { noteSaveTimer.Stop(); NoteStore.Save(NoteBox.Text); }
            if (NoteBox.IsKeyboardFocusWithin) { SetActivatable(false); Keyboard.ClearFocus(); }
        }

        // ================================================================ takvim

        async System.Threading.Tasks.Task RefreshCalendar()
        {
            if (calBusy) return;
            calBusy = true;
            try { await cal.RefreshAsync(S.CalendarUrl); }
            finally { calBusy = false; }
            UpdateCalendarUi();
        }

        void UpdateCalendarUi()
        {
            var now = DateTime.Now;
            if (string.IsNullOrWhiteSpace(S.CalendarUrl))
            {
                CalHead.Text = "Takvim";
                CalTitle.Text = "Bağlı değil";
                CalWhen.Text = "Ayarlar → Takvim (iCal adresi)";
                return;
            }
            if (cal.Error != null && !cal.HasData)
            {
                CalHead.Text = "Takvim";
                CalTitle.Text = "Okunamadı";
                CalWhen.Text = cal.Error;
                return;
            }
            var next = cal.Upcoming(now, 1).FirstOrDefault();
            if (next == null)
            {
                CalHead.Text = "Takvim";
                CalTitle.Text = cal.HasData ? "Yaklaşan etkinlik yok" : "Yükleniyor…";
                CalWhen.Text = cal.HasData ? "Önümüzdeki 2 hafta boş" : "";
                return;
            }
            bool live = next.Start <= now;
            CalHead.Text = live ? "Şu an" : "Sıradaki";
            CalTitle.Text = next.Title;
            CalWhen.Text = WhenText(next, now) + (next.Link != null ? " · bağlantı var" : "");
        }

        static string WhenText(CalEvent ev, DateTime now)
        {
            if (ev.Start <= now) return $"{ev.Start:HH:mm}–{ev.End:HH:mm} · {Math.Max(1, (int)Math.Ceiling((ev.End - now).TotalMinutes))} dk kaldı";
            var d = ev.Start - now;
            string rel = d.TotalMinutes < 60 ? $"{Math.Max(1, (int)Math.Ceiling(d.TotalMinutes))} dk sonra"
                       : ev.Start.Date == now.Date ? $"bugün {ev.Start:HH:mm}"
                       : ev.Start.Date == now.Date.AddDays(1) ? $"yarın {ev.Start:HH:mm}"
                       : ev.Start.ToString("d MMM ddd HH:mm", Tr);
            return d.TotalMinutes < 60 ? $"{rel} · {ev.Start:HH:mm}" : rel;
        }

        void CheckCalendar(DateTime now)
        {
            foreach (var ev in cal.Upcoming(now, 3))
            {
                var key = ev.Title + "|" + ev.Start.ToString("s");
                int lead = S.CalendarLeadMinutes;
                if (lead > 0 && ev.Start > now && ev.Start - now <= TimeSpan.FromMinutes(lead) && calNotified.Add("L|" + key))
                    CalendarToast(ev, $"{Math.Max(1, (int)Math.Ceiling((ev.Start - now).TotalMinutes))} dk sonra · {ev.Start:HH:mm}");
                else if (ev.Start <= now && now - ev.Start < TimeSpan.FromMinutes(2) && calNotified.Add("S|" + key))
                    CalendarToast(ev, $"Başlıyor · {ev.Start:HH:mm}–{ev.End:HH:mm}");
            }
            if (calNotified.Count > 200) calNotified.Clear();
        }

        void CalendarToast(CalEvent ev, string sub)
        {
            AddFeed("", ev.Title, sub);
            if (mode == Mode.Expanded && !ChatFocused) GoTo(Mode.Collapsed);
            var actions = ev.Link != null ? new[] { new ToastAction("", "Toplantı bağlantısını aç", () => OpenTarget(ev.Link)) } : null;
            Toast("", ev.Title, sub + (string.IsNullOrEmpty(ev.Location) || ev.Link == ev.Location ? "" : " · " + ev.Location),
                  seconds: 10, actions: actions, onClick: ev.Link != null ? () => OpenTarget(ev.Link) : null);
            Native.SetTopmost(hwnd);
        }

        void CalendarBox_Click(object sender, MouseButtonEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(S.CalendarUrl)) { Settings_Click(null, null); return; }
            var next = cal.Upcoming(DateTime.Now, 1).FirstOrDefault();
            if (next?.Link != null) { GoTo(Mode.Collapsed); OpenTarget(next.Link); }
            else _ = RefreshCalendar();
        }

        // ================================================================ kulaklık pili

        async System.Threading.Tasks.Task RefreshHeadsets()
        {
            if (headsetBusy) return;
            headsetBusy = true;
            List<Headset> list;
            try { list = await HeadsetBattery.GetAsync(); }
            finally { headsetBusy = false; }

            var now = list.ToDictionary(h => h.Name, h => h.Battery, StringComparer.OrdinalIgnoreCase);
            foreach (var h in list)
            {
                if (!headsets.ContainsKey(h.Name))
                {
                    headsetLowWarned.Remove(h.Name);
                    if (S.HeadsetToasts && mode != Mode.Expanded)
                        Toast("", $"{h.Name} bağlandı", null, progress: h.Battery / 100.0, right: $"%{h.Battery}", seconds: 3);
                }
                else if (h.Battery <= 20 && headsetLowWarned.Add(h.Name) && S.HeadsetToasts && mode != Mode.Expanded)
                    Toast("", $"{h.Name} pili azaldı", null, progress: h.Battery / 100.0, right: $"%{h.Battery}", seconds: 5,
                          leftBrush: new SolidColorBrush(Red));
            }
            headsets = now;
            HeadsetList.ItemsSource = list;
            HeadsetBox.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ================================================================ kamera / parlaklık

        /// <summary>CheckPrivacy'den: kamera açıldığında hangi programın açtığını bir kez göster.</summary>
        void OnCameraState(bool cam, string app)
        {
            camApp = app;
            if (cam && !camWasActive && S.CameraToasts && mode != Mode.Expanded)
                Toast("", "Kamera açık", string.IsNullOrEmpty(app) ? "Bir program kamerayı kullanıyor" : app + " kamerayı kullanıyor",
                      leftBrush: new SolidColorBrush(Color.FromRgb(0xF9, 0x73, 0x16)), seconds: 3);
            camWasActive = cam;
        }

        void OnBrightnessKey(int v)
        {
            // Karttaki parlaklık kaydırıcısı da olay üretir; kart açıkken bildirim zaten gösterilmez
            if (!S.BrightnessToasts || mode == Mode.Expanded) return;
            Toast("", "Parlaklık", null, v / 100.0, right: $"{v}%", seconds: 1.6);
        }

        // ================================================================ dosya rafı

        void UpdateShelfEmpty()
        {
            ShelfEmpty.Visibility = shelf.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShelfScroll.Visibility = shelf.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        static bool HasShelfable(IDataObject d) =>
            d.GetDataPresent(DataFormats.FileDrop) || d.GetDataPresent(DataFormats.Bitmap) || d.GetDataPresent("FileGroupDescriptorW") ||
            d.GetDataPresent(DataFormats.UnicodeText) || d.GetDataPresent(DataFormats.Text);

        /// <summary>Bırakılan öğeleri rafa ekler. Dosyalar yerinde kalır; metin/resim rantix'in "raf" klasörüne kaydedilir.</summary>
        int AddToShelf(IDataObject d)
        {
            var paths = new List<string>();
            if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] files) paths.AddRange(files);
            else
            {
                Directory.CreateDirectory(ShelfStore.TempDir);
                foreach (var it in DropExtractor.Extract(d))
                {
                    var stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
                    if (it.IsText)
                    {
                        var f = UniquePath(Path.Combine(ShelfStore.TempDir, $"Metin {stamp}.txt"));
                        File.WriteAllText(f, it.Text);
                        paths.Add(f);
                    }
                    else if (!string.IsNullOrEmpty(it.Path) && File.Exists(it.Path))
                    {
                        if (it.Temp)
                        {
                            var f = UniquePath(Path.Combine(ShelfStore.TempDir, it.Name ?? Path.GetFileName(it.Path)));
                            File.Copy(it.Path, f);
                            paths.Add(f);
                        }
                        else paths.Add(it.Path);
                    }
                }
            }
            return shelf.Add(paths);
        }

        static string UniquePath(string p)
        {
            if (!File.Exists(p)) return p;
            var dir = Path.GetDirectoryName(p); var name = Path.GetFileNameWithoutExtension(p); var ext = Path.GetExtension(p);
            for (int i = 2; ; i++) { var c = Path.Combine(dir, $"{name} ({i}){ext}"); if (!File.Exists(c)) return c; }
        }

        void DropToShelf(IDataObject d)
        {
            int n;
            try { n = AddToShelf(d); }
            catch (Exception ex) { GoTo(Mode.Collapsed); Toast("", "Rafa eklenemedi", ex.Message, seconds: 4); return; }
            GoTo(Mode.Collapsed);
            if (n == 0) { Toast("", "Rafa eklenecek bir şey bulunamadı"); return; }
            var first = shelf.Items.FirstOrDefault();
            Toast("", n == 1 ? "Rafa eklendi" : $"{n} öğe rafa eklendi", n == 1 ? first?.Name : "Kart → Araçlar", right: "Araçlar", seconds: 2.5,
                  onClick: () => { ShowTab("tools", animate: false); GoTo(Mode.Expanded); });
        }

        void ShelfTile_DragEnter(object sender, DragEventArgs e)
        {
            if (sender is Border b) { b.BorderBrush = TileHot; b.Background = new SolidColorBrush(Color.FromArgb(0x40, 0x3B, 0x82, 0xF6)); }
            Island_DragEnter(sender, e);
            e.Effects = HasShelfable(e.Data) && !shelfDragging ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void ShelfTile_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            dragTimer.Stop();
            if (sender is Border b) { b.BorderBrush = Brushes.Transparent; b.Background = Theme.FgA(0x1F); }
            DropToShelf(e.Data);
        }

        void ShelfArea_DragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;   // kart açıkken rafa doğrudan bırakılabilsin (çentik "gönder" görünümüne geçmesin)
            e.Effects = !shelfDragging && HasShelfable(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void ShelfArea_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (shelfDragging) return;
            try { AddToShelf(e.Data); } catch { }
        }

        void ShelfClear_Click(object sender, RoutedEventArgs e) => shelf.Clear();

        Point shelfDownPos;
        ShelfItem shelfDownItem;

        void ShelfItem_MouseDown(object sender, MouseButtonEventArgs e)
        {
            shelfDownItem = (sender as FrameworkElement)?.DataContext as ShelfItem;
            shelfDownPos = e.GetPosition(this);
            if (e.ClickCount == 2 && shelfDownItem != null)
            {
                e.Handled = true;
                var p = shelfDownItem.Path;
                shelfDownItem = null;
                GoTo(Mode.Collapsed);
                OpenTarget(p);
            }
        }

        void ShelfItem_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || shelfDownItem == null || shelfDragging) return;
            var d = e.GetPosition(this) - shelfDownPos;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var item = shelfDownItem;
            shelfDownItem = null;
            if (!File.Exists(item.Path) && !Directory.Exists(item.Path)) { shelf.Prune(); return; }
            var data = new DataObject(DataFormats.FileDrop, new[] { item.Path });
            shelfDragging = true;
            try { DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
            catch { }
            finally { shelfDragging = false; }
            shelf.Prune();   // taşındıysa raftan düşer
        }

        void ShelfItem_RightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.DataContext is not ShelfItem it) return;
            var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            void Add(string header, Action a)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (s, x) => a();
                menu.Items.Add(mi);
            }
            Add("Aç", () => { GoTo(Mode.Collapsed); OpenTarget(it.Path); });
            Add("Klasörde göster", () => { GoTo(Mode.Collapsed); ShowInFolder(it.Path); });
            Add("Kopyala", () =>
            {
                try { var col = new System.Collections.Specialized.StringCollection { it.Path }; Clipboard.SetFileDropList(col); } catch { }
            });
            if (Peers.Peers.Count > 0)
                Add("Gönder…", () => SendWithPicker(() => DropExtractor.Extract(new DataObject(DataFormats.FileDrop, new[] { it.Path }))));
            menu.Items.Add(new Separator());
            Add("Raftan kaldır", () => shelf.Remove(it));
            OpenMenu(menu);
        }

        // ================================================================ dürt / şarkı gönder

        void DevTile_RightClick(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.DataContext is not Peer p) return;
            var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
            menu.Items.Add(new MenuItem { Header = p.Name, IsEnabled = false });
            var labels = new Dictionary<string, string> { ["👋"] = "Dürt", ["❤️"] = "Kalp", ["😂"] = "Güldür", ["🔥"] = "Ateş", ["👍"] = "Beğen", ["🎉"] = "Kutla" };
            foreach (var emo in PeerService.Pokes)
            {
                var mi = new MenuItem { Header = $"{emo}  {labels.GetValueOrDefault(emo, "")}" };
                mi.Click += async (s, x) =>
                {
                    bool ok = await Peers.SendPoke(p, emo);
                    if (!ok) AddFeed("", $"{p.Name} dürtülemedi", "Bağlantı kurulamadı");
                };
                menu.Items.Add(mi);
            }
            menu.Items.Add(new Separator());
            bool hasSong = media.HasSession && !string.IsNullOrWhiteSpace(media.Title);
            var song = new MenuItem
            {
                Header = hasSong ? $"Çaldığım şarkıyı gönder: {Trunc(media.Title, 28)}" : "Çaldığım şarkıyı gönder (bir şey çalmıyor)",
                IsEnabled = hasSong
            };
            song.Click += async (s, x) =>
            {
                bool ok = await Peers.SendSong(p, media.Title, media.Artist);
                if (!ok) AddFeed("", $"Şarkı {p.Name} kişisine gönderilemedi", media.Title);
            };
            menu.Items.Add(song);
            OpenMenu(menu);
        }

        static string Trunc(string s, int n) => s == null ? "" : s.Length > n ? s[..(n - 1)] + "…" : s;

        void OnPoked(Peer p, string emoji)
        {
            string title = emoji == "👋" ? $"{p.Name} seni dürttü" : $"{p.Name} sana {emoji} gönderdi";
            AddFeed(emoji, title, "Dürtme");
            try { SystemSounds.Asterisk.Play(); } catch { }
            if (ChatFocused) return;
            if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
            Toast("", $"{emoji}  {title}", "Tıkla: mesajlaş", seconds: 4, onClick: () => OpenChat(p));
            Native.SetTopmost(hwnd);
            Shake();
        }

        void OnSongShared(Peer p, string title, string artist)
        {
            var text = string.IsNullOrWhiteSpace(artist) ? title : $"{title} — {artist}";
            AddFeed("", $"{p.Name} bir şarkı gönderdi", text);
            if (ChatFocused) return;
            if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
            Toast("", $"{p.Name} bir şarkı gönderdi", text, seconds: 10,
                  onClick: () => OpenSong(title, artist, "spotify"),
                  actions: new[]
                  {
                      new ToastAction("", "Spotify'da aç", () => OpenSong(title, artist, "spotify")),
                      new ToastAction("", "YouTube'da aç", () => OpenSong(title, artist, "youtube")),
                  });
            Native.SetTopmost(hwnd);
        }

        static void OpenSong(string title, string artist, string where)
        {
            var q = Uri.EscapeDataString($"{artist} {title}".Trim());
            var yt = "https://www.youtube.com/results?search_query=" + q;
            try { Process.Start(new ProcessStartInfo(where == "spotify" ? "spotify:search:" + q : yt) { UseShellExecute = true }); }
            catch { try { Process.Start(new ProcessStartInfo(yt) { UseShellExecute = true }); } catch { } }
        }

        /// <summary>Çentiği kısa bir süre sağa sola sallar (dürtme).</summary>
        void Shake()
        {
            if (Island.RenderTransform is not TranslateTransform tt) Island.RenderTransform = tt = new TranslateTransform();
            var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420) };
            double[] xs = { -7, 6, -5, 4, -2, 0 };
            for (int i = 0; i < xs.Length; i++)
                a.KeyFrames.Add(new EasingDoubleKeyFrame(xs[i], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70 * (i + 1)))));
            tt.BeginAnimation(TranslateTransform.XProperty, a);
        }

        // ================================================================ yerel API

        (int, string)? HandleApiTools(string route, JsonElement? body)
        {
            switch (route)
            {
                case "GET /tools":
                    return Dispatcher.Invoke(() =>
                    {
                        sys.Sample();
                        var now = DateTime.Now;
                        return ((int, string)?)(200, JsonSerializer.Serialize(new
                        {
                            cpu = sys.Cpu, ram = sys.Ram, down = Math.Round(sys.Down), up = Math.Round(sys.Up),
                            timer = timerEnd == null ? null : (object)new { minutes = timerMinutes, left = Math.Round((timerPaused ? timerLeftPaused : timerEnd.Value - now).TotalSeconds), paused = timerPaused },
                            stopwatch = Math.Round(StopwatchElapsed.TotalSeconds),
                            calendar = new
                            {
                                source = string.IsNullOrWhiteSpace(S.CalendarUrl) ? null : "set", error = cal.Error,
                                next = cal.Upcoming(now, 3).Select(e => new { e.Title, e.Start, e.End, e.Location, e.Link })
                            },
                            headsets = headsets.Select(h => new { name = h.Key, battery = h.Value }),
                            shelf = shelf.Items.Select(i => i.Path),
                            camera = camWasActive ? (camApp ?? "?") : null,
                        }));
                    });
                case "POST /timer":
                {
                    var m = Str(body, "minutes");
                    if (!int.TryParse(m, out var min) || min < 1 || min > 1440) return (400, "{\"error\":\"minutes 1-1440 olmalı\"}");
                    Dispatcher.Invoke(() => StartTimer(min));
                    return (200, "{\"ok\":true}");
                }
                case "POST /timer/stop":
                    Dispatcher.Invoke(() => { timerEnd = null; timerPaused = false; UpdateCollapsedContent(); });
                    return (200, "{\"ok\":true}");
                case "POST /shelf":
                {
                    var p = Str(body, "path");
                    if (string.IsNullOrWhiteSpace(p) || !(File.Exists(p) || Directory.Exists(p))) return (400, "{\"error\":\"path bulunamadı\"}");
                    int n = Dispatcher.Invoke(() => shelf.Add(new[] { Path.GetFullPath(p) }));
                    return (200, JsonSerializer.Serialize(new { ok = true, added = n }));
                }
            }
            return null;
        }
    }
}
