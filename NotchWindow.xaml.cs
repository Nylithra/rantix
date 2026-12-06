using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Windows.Devices.Radios;

namespace Rantix
{
    public class FeedItem
    {
        public string Icon { get; set; }
        public string Title { get; set; }
        public string Text { get; set; }
        public DateTime Time { get; set; } = DateTime.Now;
        public string TimeText => Time.ToString("HH:mm");
    }

    public class TileItem : INotifyPropertyChanged
    {
        string title, value;
        public string Id { get; set; }
        public string Title { get => title; set { title = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title))); } }
        public string Value { get => this.value; set { this.value = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value))); } }
        string open;
        /// <summary>Tıklanınca açılacak adres ya da dosya/klasör yolu (betik kutucukları).</summary>
        public string Open
        {
            get => open;
            set
            {
                open = value;
                foreach (var n in new[] { nameof(Open), nameof(Clickable), nameof(Cursor), nameof(Tip) })
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
            }
        }
        /// <summary>Hatırlatıcı kutucuğuysa hatırlatıcının kimliği.</summary>
        public string ReminderId { get; set; }
        string tip;
        public string Tip { get => tip ?? (Clickable ? $"Tıkla: {Open} · sağ tık: kaldır" : "Sağ tık: kaldır"); set => tip = value; }
        public bool Clickable => !string.IsNullOrWhiteSpace(Open);
        public Cursor Cursor => Clickable ? Cursors.Hand : null;
        public event PropertyChangedEventHandler PropertyChanged;
    }

    public partial class NotchWindow : Window
    {
        enum Mode { Collapsed, Toast, Expanded, Drop }

        Mode mode = Mode.Collapsed;
        IntPtr hwnd;
        readonly MediaService media = new();
        readonly AudioService audio = new();
        public readonly ClipboardService Clipboard_ = new();
        public MediaService Media => media;
        public AudioService Audio => audio;
        readonly ApiServer api = new();
        readonly ScreenshotWatcher shots = new();
        public readonly PeerService Peers = new();
        readonly WinNotifyService winNotify = new();
        bool winNotifyWarned;
        readonly DispatcherTimer dragTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
        readonly ObservableCollection<FeedItem> feed = new();
        readonly ObservableCollection<TileItem> tiles = new();

        readonly DispatcherTimer hoverTimer = new(), leaveTimer = new(), toastTimer = new(),
                                 slowTimer = new() { Interval = TimeSpan.FromSeconds(1) },
                                 progressTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

        string tab = "home";
        bool fsHidden, micActive, camActive, suppressVol, suppressBright, seekDragging, eqRunning;
        string micApp;
        DateTime micSince;
        DateTime? focusEnd;
        int tick;
        double lastCollapsedW = -1, lastCollapsedH = -1;
        string lastToastTrack;
        Storyboard eqStory;
        Radio wifi, bt;

        static readonly Color Blue = Color.FromRgb(0x3B, 0x82, 0xF6);
        static readonly Color Red = Color.FromRgb(0xEF, 0x44, 0x44);
        static readonly Color Green = Color.FromRgb(0x22, 0xC5, 0x5E);
        static Settings S => Settings.Current;

        public NotchWindow()
        {
            InitializeComponent();
            ClipList.ItemsSource = Clipboard_.Items;
            FeedList.ItemsSource = feed;
            TileList.ItemsSource = tiles;
            InitExtras();

            hoverTimer.Tick += (s, e) =>
            {
                hoverTimer.Stop();
                // Ses çubuğunun üstündeyken (tekerlekle ses ayarlanırken) kart açılmasın
                if (MiniVolume.IsVisible && MiniVolume.IsMouseOver) return;
                if (!fsHidden) GoTo(Mode.Expanded);
            };
            leaveTimer.Tick += (s, e) => { leaveTimer.Stop(); if (!Island.IsMouseOver && mode == Mode.Expanded && !ChatFocused && !menuOpen && !HoldOpen) GoTo(Mode.Collapsed); };
            holdTimer.Tick += HoldTimer_Tick;
            // Çentikte yazışırken başka yere tıklanınca kapan
            Deactivated += (s, e) =>
            {
                if (mode == Mode.Expanded && tab == "chat" && !HoldOpen) GoTo(Mode.Collapsed);
                // Panoda ararken başka yere tıklandı: imleç de dışarıdaysa kapan
                else if (mode == Mode.Expanded && tab == "clip" && !Island.IsMouseOver && !HoldOpen) GoTo(Mode.Collapsed);
            };
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); if (mode == Mode.Toast) GoTo(Mode.Collapsed); };
            slowTimer.Tick += Slow_Tick;
            progressTimer.Tick += (s, e) => UpdateProgress();

            Clipboard_.Items.CollectionChanged += (s, e) => UpdateClipEmpty();
            feed.CollectionChanged += (s, e) => UpdateFeedEmpty();
            tiles.CollectionChanged += (s, e) => UpdateFeedEmpty();

            BuildEq();
            Loaded += OnLoaded;
        }

        // ------------------------------------------------------------------ kurulum

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            hwnd = new WindowInteropHelper(this).Handle;
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            HwndSource.FromHwnd(hwnd).AddHook(WndProc);
            Clipboard_.Attach(hwnd);
            UpdateClipEmpty();
        }

        async void OnLoaded(object sender, RoutedEventArgs e)
        {
            ApplySettings();

            audio.VolumeChanged += (lvl, muted, self) => Dispatcher.BeginInvoke(() => OnVolumeChanged(lvl, muted, self));
            audio.DefaultDeviceChanged += () => Dispatcher.BeginInvoke(async () => { await Task.Delay(300); audio.BindSpeaker(); });
            audio.Init();

            media.Changed += OnMediaChanged;
            media.TrackChanged += OnTrackChanged;
            await media.InitAsync(Dispatcher);

            shots.Captured += OnScreenshot;
            shots.FileSaved += path =>
            {
                if (mode != Mode.Toast || !toastBig) return;
                toastClick = () => OpenFile(path); Island.Cursor = Cursors.Hand; ToastText.Text = "Kaydedildi · açmak için tıklayın";
                // Düğmeler artık kaydedilen dosyayla çalışsın (Kopyala / Klasörde göster de görünsün)
                double old = ToastActionsWidth;
                SetToastActions(ScreenshotActions(path));
                if (old != ToastActionsWidth) GoTo(Mode.Toast);
            };
            shots.Start(Dispatcher);

            Peers.Error += msg => AddFeed("\uE783", "Gönderim", msg);
            Peers.PairRequested += OnPairRequested;
            Peers.Received += OnReceived;
            Peers.PeerOnline += OnPeerOnline;
            Peers.GroupMessage += OnGroupMessage;
            Peers.GroupJoined += (g, by) =>
            {
                AddFeed("\uE902", $"{by} sizi bir gruba ekledi", g.Name);
                if (mode == Mode.Expanded) return;
                Toast("\uE902", $"{by} sizi gruba ekledi", g.Name, right: "aç", seconds: 6, onClick: () => OpenChat(g));
                Native.SetTopmost(hwnd);
            };
            Peers.AdminPairRequested += id =>
            {
                AddFeed("\uE8EC", "Yönetici paneli eşleme başlattı", Settings.FormatId(id) + " · karşı tarafın onayı bekleniyor");
                ((App)Application.Current).ShowDevices().StartPair(id);
            };
            Peers.AdminPaired += p => AddFeed("\uE8EC", "Yönetici paneli eşledi", p.Name + " kişilerine eklendi");
            Peers.AccountChanged += () => AddFeed("\uE7F8", "Cihazlarım eşitlendi", "Kişiler, gruplar ve sohbetler güncellendi");
            DevicesWindow.NameChanged += () => DevMyName.Text = Peers.MyName + " · PC ID";
            Peers.Start(Dispatcher);
            StartExtras();
            DropTargets.ItemsSource = Peers.Peers;
            DevList.ItemsSource = Peers.Peers;
            GroupList.ItemsSource = Peers.Groups;
            Peers.Peers.CollectionChanged += (s2, e2) => UpdateDevEmpty();
            Peers.Groups.CollectionChanged += (s2, e2) =>
            {
                UpdateDevEmpty();
                // Açık grup sohbeti silindiyse (ayrıldım / çıkarıldım) cihazlara dön
                if (chatConv is Group cg && !Peers.Groups.Contains(cg) && tab == "chat") ShowTab("dev", animate: true);
            };
            ShowDevMyId();
            IdPrivacy.Changed += ShowDevMyId;
            DevMyName.Text = Peers.MyName + " · PC ID";
            UpdateDevEmpty();
            dragTimer.Tick += (s2, e2) => { dragTimer.Stop(); if (mode == Mode.Drop) GoTo(Mode.Collapsed); };

            BrowserBridge.Changed += () => Dispatcher.BeginInvoke(UpdateSuggestions);
            BrowserBridge.Start();

            api.Handler = HandleApi;
            if (!api.Start(S.ApiPort))
                AddFeed("", "API başlatılamadı", $"{S.ApiPort} portu kullanımda olabilir.");
            FeedHint.Text = $"rantix notify \"Derleme\" \"Bitti ✓\"\ncurl -X POST http://127.0.0.1:{S.ApiPort}/notify -H \"Content-Type: application/json\" -d \"{{\\\"title\\\":\\\"Merhaba\\\"}}\"";
            UpdateFeedEmpty();

            CheckPrivacy();
            UpdateCollapsedContent();
            slowTimer.Start();

            if (Settings.ReadOnly)
            {
                AddFeed("", "Ayarlar okunamadı", "rantix bu oturumda hiçbir şeyi kaydetmeyecek. Kapatıp yeniden açın.");
                Toast("", "rantix ayarlarını okuyamadı", "Eşli bilgisayarlar korunuyor · kapatıp yeniden açın", seconds: 10);
            }
        }

        public void ApplySettings()
        {
            Theme.Apply();
            bool island = S.Style == "island";
            edgeGap = island ? 8 : 0;
            // Yan kenarda algılama şeridi dikey, kapalı çentiğin içeriği de kenar boyunca döndürülmüş durur
            double strip = Math.Max(S.Width + 80, 220);
            HoverStrip.Width = Side ? 3 : strip;
            HoverStrip.Height = Side ? strip : 3;
            ArrangeCollapsed(Side);
            PlaceNotch();
            HoverStrip.Visibility = S.AutoHide ? Visibility.Visible : Visibility.Collapsed;
            RegisterHotkeys();
            UpdateWinNotify();
            lastCollapsedW = -1;
            suggestKey = "\0"; // ayar değişmiş olabilir
            UpdateSuggestions();
            lyricsKey = "\0";
            UpdateLyrics();
            GoTo(mode == Mode.Expanded ? Mode.Expanded : Mode.Collapsed);
        }

        void RegisterHotkeys()
        {
            if (hwnd == IntPtr.Zero) return;
            var keys = new[] { S.HotkeyMic, S.HotkeyColor, S.HotkeyToggle };
            for (int i = 0; i < keys.Length; i++)
            {
                Native.UnregisterHotKey(hwnd, i + 1);
                if (Native.ParseHotkey(keys[i], out var mods, out var vk))
                {
                    if (!Native.RegisterHotKey(hwnd, i + 1, mods | Native.MOD_NOREPEAT, vk))
                        AddFeed("", "Kısayol kullanımda", keys[i] + " başka bir uygulama tarafından alınmış.");
                }
            }
        }

        IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY)
            {
                switch (w.ToInt32())
                {
                    case 1: ToggleMic(); break;
                    case 2: PickColor(); break;
                    case 3: ToggleCard(); break;
                }
                handled = true;
            }
            else if (msg == Native.WM_CLIPBOARDUPDATE)
            {
                Clipboard_.OnUpdate();
                if (S.ScreenshotToasts) shots.OnClipboardChanged();
            }
            return IntPtr.Zero;
        }

        // ------------------------------------------------------------------ durumlar & animasyon

        (double w, double h) CollapsedSize()
        {
            bool rich = (media.HasSession && media.IsPlaying) || micActive || focusEnd != null;
            // "Sade" modda müzik çalarken ortada bir şey yok: çentik az genişlesin
            bool plain = S.CollapsedMusic == "none" && !micActive && focusEnd == null;
            double len = S.AutoHide ? S.Width : S.Width + (rich ? (plain ? 24 : 80) : 0) + (LyricsActive ? LyricsExtraWidth : 0);   // kenar boyunca uzunluk
            // kenardan dışarı kalınlık; yan kenarda yazılar düz durduğu için en az 44 px
            double thick = S.AutoHide ? 0 : Side ? Math.Max(S.Height, 44) : S.Height;
            return Side ? (thick, len) : (len, thick);
        }

        double ExpandedHeight()
        {
            if (tab == "chat") return 400;
            double h = 236;
            if (tab == "home" && micActive) h += 40;
            if (tab == "home" && SuggestPanel.Visibility == Visibility.Visible) h += SuggestHeight;
            if (tab == "home") h += RemotePanelHeight;
            if (tab == "clip") h += 34;   // arama satırı
            if (tab == "tools") return ToolsHeight();
            return h;
        }

        /// <summary>Çentik biçiminde yalnızca ekran kenarından uzak köşeler yuvarlanır.</summary>
        CornerRadius Corner(double r) =>
            S.Style == "island" ? new CornerRadius(r)
            : DockName == "left" ? new CornerRadius(0, r, r, 0)
            : DockName == "right" ? new CornerRadius(r, 0, 0, r)
            : new CornerRadius(0, 0, r, r);

        void GoTo(Mode m)
        {
            var prev = mode;
            mode = m;
            double w, h, r;
            bool island = S.Style == "island";
            switch (m)
            {
                case Mode.Toast:
                    w = (toastBig ? 440 : Math.Max(340, S.Width + 140)) + ToastActionsWidth;
                    h = toastBig ? 104 : Math.Max(58, S.Height + 26);
                    r = island ? (toastBig ? 28 : h / 2) : (toastBig ? 26 : 20);
                    break;
                case Mode.Expanded:
                    w = 524; h = ExpandedHeight(); r = 28;
                    break;
                case Mode.Drop:
                    w = Math.Clamp((Peers.Peers.Count + 1) * 106 + 60, 400, 540); h = 128; r = 28;
                    break;
                default:
                    (w, h) = CollapsedSize();
                    r = island ? Math.Min(w, h) / 2 : S.CornerRadius;
                    lastCollapsedW = w; lastCollapsedH = h;
                    break;
            }

            Animate(w, h);
            Island.CornerRadius = Corner(r);
            Island.Background = (S.AutoHide && m == Mode.Collapsed) ? Brushes.Transparent : Theme.Bg;

            Fade(CollapsedView, m == Mode.Collapsed && !(S.AutoHide));
            Fade(ToastView, m == Mode.Toast);
            Fade(ExpandedView, m == Mode.Expanded);
            Fade(DropView, m == Mode.Drop);

            // Kart kapanınca çentik yeniden odak çalmayan pencereye döner; sohbet bir sonraki açılışta kendiliğinden açılmasın
            if (m != Mode.Expanded && tab == "chat") { tab = "dev"; SetActivatable(false); }
            if (m != Mode.Expanded) { ResetClipSearch(); ResetNote(); }

            if (m == Mode.Expanded)
            {
                if (prev != Mode.Expanded) RefreshExpanded();
                progressTimer.Start();
            }
            else progressTimer.Stop();

            UpdateVisibility();
        }

        void Animate(double w, double h)
        {
            var d = TimeSpan.FromMilliseconds(340);
            IEasingFunction grow = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut };
            IEasingFunction shrink = new CubicEase { EasingMode = EasingMode.EaseOut };
            var wEase = w >= Island.ActualWidth ? grow : shrink;
            var hEase = h >= Island.ActualHeight ? grow : shrink;
            Island.BeginAnimation(WidthProperty, new DoubleAnimation(w, d) { EasingFunction = wEase });
            Island.BeginAnimation(HeightProperty, new DoubleAnimation(h, d) { EasingFunction = hEase });
            targetW = w; targetH = h;
            // Kenar boyunca kayma, o yöndeki boyutla aynı eğriyi izlesin ki kenara dayalı taraf sabit kalsın
            LayoutIsland(d, Side ? hEase : wEase);
        }

        static void Fade(FrameworkElement el, bool on)
        {
            if (on)
            {
                if (el.Visibility == Visibility.Visible) return;
                el.Visibility = Visibility.Visible;
                el.Opacity = 0;
                el.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)) { BeginTime = TimeSpan.FromMilliseconds(90) });
            }
            else
            {
                el.BeginAnimation(OpacityProperty, null);
                el.Opacity = 0;
                el.Visibility = Visibility.Collapsed;
            }
        }

        void UpdateVisibility()
        {
            bool hide = fsHidden && mode != Mode.Toast;
            Island.Visibility = hide ? Visibility.Hidden : Visibility.Visible;
            HoverStrip.IsHitTestVisible = !hide;
        }

        void ToggleCard()
        {
            if (mode == Mode.Expanded) { GoTo(Mode.Collapsed); return; }
            GoTo(Mode.Expanded);
            leaveTimer.Interval = TimeSpan.FromSeconds(5);
            if (!Island.IsMouseOver) leaveTimer.Start();
        }

        void Island_MouseEnter(object sender, MouseEventArgs e)
        {
            EndHold();   // dosya seçildikten sonra imleç geri geldi: artık normal davran
            leaveTimer.Stop();
            // Tıklanabilir bildirim (ekran görüntüsü) üzerindeyken kart açılmasın, bildirim de kaybolmasın
            if (mode == Mode.Toast && ToastInteractive) { toastTimer.Stop(); return; }
            if (mode != Mode.Expanded && !fsHidden && S.OpenOnHover && !dragArmed)
            {
                hoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, S.HoverDelayMs));
                hoverTimer.Start();
            }
        }

        void Island_MouseLeave(object sender, MouseEventArgs e)
        {
            hoverTimer.Stop();
            if (mode == Mode.Toast && ToastInteractive)
            {
                toastTimer.Interval = TimeSpan.FromSeconds(1.5);
                toastTimer.Start();
            }
            if (mode == Mode.Expanded && !ChatFocused && !dragArmed)
            {
                leaveTimer.Interval = TimeSpan.FromMilliseconds(350);
                leaveTimer.Start();
            }
        }

        void Island_Click(object sender, MouseButtonEventArgs e)
        {
            if (EndDrag()) { e.Handled = true; return; }
            if (mode == Mode.Collapsed && S.OpenOnHover && !fsHidden) { GoTo(Mode.Expanded); return; }
            if (mode != Mode.Toast || toastClick == null) return;
            var act = toastClick;
            toastClick = null;
            GoTo(Mode.Collapsed);
            act();
        }

        // ------------------------------------------------------------------ toast

        bool toastBig;
        Action toastClick;

        public void Toast(string icon, string title, string text = null, double? progress = null,
                          Brush leftBrush = null, string right = null, double seconds = 2.2,
                          ImageSource preview = null, Action onClick = null, IList<ToastAction> actions = null)
        {
            if (mode == Mode.Expanded) return;
            toastSeq++;
            bool big = preview != null;
            double oldExtra = ToastActionsWidth;
            SetToastActions(actions);
            bool resize = big != toastBig || oldExtra != ToastActionsWidth;
            toastBig = big;
            toastClick = onClick;
            Island.Cursor = onClick != null ? Cursors.Hand : null;
            ToastIconBox.Visibility = big ? Visibility.Collapsed : Visibility.Visible;
            ToastPreviewBox.Visibility = big ? Visibility.Visible : Visibility.Collapsed;
            ToastPreview.ImageSource = preview;
            if (big)
            {
                // Önizleme kutusunu görüntünün en-boy oranına uydur (dikey görüntüler taşmasın)
                double ar = preview.Width > 0 ? preview.Width / preview.Height : 16.0 / 9;
                ToastPreviewBox.Height = 76;
                ToastPreviewBox.Width = Math.Clamp(76 * ar, 48, 136);
            }
            if (resize && mode == Mode.Toast) GoTo(Mode.Toast);
            ToastIcon.Text = icon ?? "";
            ToastTitle.Text = title ?? "";
            ToastText.Text = text ?? "";
            ToastText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            ToastBarBox.Visibility = progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
            if (progress.HasValue) ToastBarScale.ScaleX = Math.Clamp(progress.Value, 0, 1);
            ToastSwatch.Visibility = leftBrush != null ? Visibility.Visible : Visibility.Collapsed;
            ToastSwatch.Background = leftBrush;
            ToastRight.Text = right ?? "";
            if (mode != Mode.Toast) GoTo(Mode.Toast); else UpdateVisibility();
            if (fsHidden) Native.SetTopmost(hwnd);
            toastTimer.Stop();
            toastTimer.Interval = TimeSpan.FromSeconds(seconds);
            toastTimer.Start();
        }

        // ------------------------------------------------------------------ bilgisayarlar arası gönderim

        void UpdateDevEmpty() =>
            DevEmpty.Visibility = Peers.Peers.Count == 0 && Peers.Groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        void NewGroup_Click(object sender, RoutedEventArgs e)
        {
            GoTo(Mode.Collapsed);
            ((App)Application.Current).ShowGroupEditor(null);
        }

        void GroupTile_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is Group g) OpenChat(g);
        }

        void OnGroupMessage(Group g, ChatMessage m)
        {
            var app = (App)Application.Current;
            bool inNotchChat = mode == Mode.Expanded && tab == "chat";
            AddFeed("\uE902", $"{g.Name} · {m.From}", m.Text);
            if (app.IsChatActive(g.ChatKey) || inNotchChat) return;
            if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
            Toast("\uE902", $"{m.From} · {g.Name}", m.Text, right: "yanıtla", seconds: 6, onClick: () => OpenChat(g));
            Native.SetTopmost(hwnd);
        }

        /// <summary>PC ID varsayılan olarak gizli; yanındaki göz düğmesi gösterir / gizler (kopyalama gerçek ID'yi kopyalar).</summary>
        void ShowDevMyId()
        {
            DevMyId.Text = Settings.ShownId(Peers.MyId);
            DevEyeBtn.Content = IdPrivacy.Glyph;
            DevEyeBtn.ToolTip = IdPrivacy.Tip;
        }

        void DevEye_Click(object sender, RoutedEventArgs e) { e.Handled = true; IdPrivacy.Toggle(); }

        void MyId_Click(object sender, MouseButtonEventArgs e)
        {
            try { Clipboard.SetText(Peers.MyId); } catch { }
        }

        void OpenDevices_Click(object sender, RoutedEventArgs e)
        {
            GoTo(Mode.Collapsed);
            ((App)Application.Current).ShowDevices();
        }

        void OpenReceived_Click(object sender, RoutedEventArgs e)
        {
            GoTo(Mode.Collapsed);
            OpenFile(Settings.Current.ReceiveDir);
        }

        void OnPairRequested(PairRequest r)
        {
            Toast("\uE71B", "Eşleme isteği", $"{r.FromName} · kod {r.Code}", seconds: 6);
            ((App)Application.Current).ShowDevices().ShowRequest(r);
        }

        static bool IsImageFile(string p) =>
            new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" }.Contains(System.IO.Path.GetExtension(p ?? "").ToLowerInvariant());

        void OnPeerOnline(Peer p, string reason)
        {
            var what = reason == "resume" ? "uykudan uyandı" : "açıldı";
            AddFeed("", $"{p.Name} {what}", DateTime.Now.ToString("HH:mm"));
            if (mode == Mode.Expanded && tab == "chat") return;   // yazışmayı bölme
            if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
            Toast("", $"{p.Name} {what}", "Mesaj göndermek için tıklayın", right: DateTime.Now.ToString("HH:mm"), seconds: 6,
                  onClick: () => OpenChat(p));
            Native.SetTopmost(hwnd);
        }

        void DevTile_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not Peer p) return;
            OpenChat(p);
        }

        void OnReceived(Peer peer, string path, string text, bool chat)
        {
            var from = peer.Name;
            var app = (App)Application.Current;
            bool inNotchChat = mode == Mode.Expanded && tab == "chat";
            bool watching = app.IsChatActive(peer.ChatKey) || (inNotchChat && chatConv == (IConversation)peer);

            // Sohbet dışı metin (eski sürüm ya da çentiğe sürüklenen metin): ayara göre panoya
            bool copy = text != null && !chat && S.CopyReceivedText;
            if (copy) try { Clipboard.SetText(text); } catch { }

            if (text != null || path == null)
            {
                text ??= "";
                AddFeed(copy ? "\uE8C8" : "\uE8BD", $"{from}: {(copy ? "metin" : "mesaj")}", text);
                if (watching || inNotchChat) return;   // sohbet zaten açık
                if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
                if (copy) Toast("\uE8C8", $"{from} metin gönderdi", text, right: "panoda", seconds: 5, onClick: () => OpenChat(peer));
                else Toast("\uE8BD", from, text, right: "yanıtla", seconds: 6, onClick: () => OpenChat(peer));
                Native.SetTopmost(hwnd);
                return;
            }

            var name = System.IO.Path.GetFileName(path);
            AddFeed("\uE896", $"{from}: {name}", path);
            if (watching || inNotchChat) return;
            if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
            var img = IsImageFile(path) ? ScreenshotWatcher.LoadFile(path) : null;
            if (img != null)
                Toast("", $"{from} bir fotoğraf gönderdi", name + " · açmak için tıklayın", preview: img, seconds: 6, onClick: () => OpenFile(path));
            else
                Toast("\uE896", $"{from} bir dosya gönderdi", name, seconds: 6,
                      onClick: () => { try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { } });
            Native.SetTopmost(hwnd);
        }

        // ------------------------------------------------------------------ Windows bildirimleri

        async void UpdateWinNotify()
        {
            if (!IsLoaded && hwnd == IntPtr.Zero) return;
            if (!S.MirrorNotifications) { winNotify.Stop(); return; }
            if (winNotify.Running) return;
            Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus st;
            try { st = await WinNotifyService.EnsureAccessAsync(); }
            catch { st = Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Denied; }
            if (st != Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Allowed)
            {
                if (!winNotifyWarned)
                    AddFeed("", "Windows bildirimleri okunamıyor",
                            "Ayarlar → Gizlilik ve güvenlik → Bildirimler bölümünde uygulamaların bildirimlere erişimine izin verin.");
                winNotifyWarned = true;
                return;
            }
            if (!S.MirrorNotifications || winNotify.Running) return;
            winNotify.Received -= OnWinNotification;
            winNotify.Received += OnWinNotification;
            winNotify.Start(Dispatcher);
        }

        void OnWinNotification(WinNotification n)
        {
            if (!S.MirrorNotifications) return;
            AddFeed("", $"{n.App}: {n.Title}", n.Body);
            if (fsHidden || mode == Mode.Expanded || mode == Mode.Drop) return;   // tam ekranda / kart açıkken yalnızca akışa
            Brush logo = n.Logo != null ? new ImageBrush(n.Logo) { Stretch = Stretch.Uniform } : null;
            var text = string.IsNullOrEmpty(n.Body) ? n.App : n.Body;
            Toast(logo == null ? "" : "", n.Title, text, leftBrush: logo,
                  right: string.IsNullOrEmpty(n.Body) ? null : Short(n.App, 18), seconds: 5,
                  onClick: () => { try { Process.Start(new ProcessStartInfo("ms-actioncenter:") { UseShellExecute = true }); } catch { } });
            Native.SetTopmost(hwnd);
        }

        static string Short(string s, int n) => s == null || s.Length <= n ? s : s[..(n - 1)] + "…";

        // ------------------------------------------------------------------ çentikte mesajlaşma

        IConversation chatConv;
        Peer chatPeer => chatConv as Peer;
        System.Collections.Specialized.INotifyCollectionChanged chatSource;
        bool dialogOpen;

        /// <summary>Sohbet açık ve yazma alanında odak var: imleç çıkınca kart kapanmasın.</summary>
        bool ChatFocused => mode == Mode.Expanded && (tab == "chat" || ClipSearchFocused || NoteFocused) && IsActive;

        /// <summary>Ayara göre çentikte ya da ayrı pencerede sohbeti açar.</summary>
        public void OpenChat(IConversation p)
        {
            if (p == null) return;
            if (!S.ChatInNotch || fsHidden)
            {
                if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
                ((App)Application.Current).ShowChat(p);
                return;
            }
            BindChat(p);
            hoverTimer.Stop(); leaveTimer.Stop(); toastTimer.Stop();
            tab = "chat";
            if (mode != Mode.Expanded) GoTo(Mode.Expanded);
            else { ShowTab("chat", animate: true); }
        }

        void BindChat(IConversation p)
        {
            if (chatSource != null) chatSource.CollectionChanged -= OnChatListChanged;
            if (chatConv != null) chatConv.PropertyChanged -= OnChatPeerChanged;
            chatConv = p;
            p.PropertyChanged += OnChatPeerChanged;
            var list = Peers.Chats.For(p.ChatKey);
            chatSource = list;
            list.CollectionChanged += OnChatListChanged;
            ChatList.ItemsSource = list;
            OnChatPeerChanged(null, null);
            SetChatStatus(null);
            UpdateChatEmpty();
            ScrollChatToEnd();
        }

        void OnChatPeerChanged(object s, PropertyChangedEventArgs e)
        {
            if (chatConv == null) return;
            ChatPeerName.Text = chatConv.Name;
            ChatHeader.DataContext = chatConv;
            ChatPeerId.Text = chatConv.IdText;
            ChatAttachBtn.Visibility = chatConv.IsGroup ? Visibility.Collapsed : Visibility.Visible;
            ChatGroupBtn.Visibility = chatConv.IsGroup ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnChatListChanged(object s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            UpdateChatEmpty();
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add) ScrollChatToEnd();
        }

        void UpdateChatEmpty() => ChatEmpty.Visibility = ChatList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        void ScrollChatToEnd() => Dispatcher.BeginInvoke(() => ChatScroll.ScrollToEnd(), DispatcherPriority.Background);

        void SetChatStatus(string s)
        {
            ChatStatus.Text = s ?? "";
            ChatStatus.Visibility = string.IsNullOrEmpty(s) ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>
        /// Çentik normalde odak almayan bir penceredir (tıklayınca çalıştığınız uygulama odağı kaybetmesin).
        /// Yazabilmek için sohbet açıkken bu geçici olarak kaldırılır.
        /// </summary>
        void SetActivatable(bool on)
        {
            if (hwnd == IntPtr.Zero) return;
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            int want = on ? ex & ~Native.WS_EX_NOACTIVATE : ex | Native.WS_EX_NOACTIVATE;
            if (want != ex) Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE, want);
        }

        void FocusChat()
        {
            if (chatConv == null) { ShowTab("dev", animate: false); return; }
            SetActivatable(true);
            Activate();
            Dispatcher.BeginInvoke(() => { ChatInput.Focus(); Keyboard.Focus(ChatInput); ScrollChatToEnd(); }, DispatcherPriority.Input);
        }

        void ChatBack_Click(object sender, RoutedEventArgs e) => ShowTab("dev", animate: true);

        void ChatPopOut_Click(object sender, RoutedEventArgs e)
        {
            var p = chatConv;
            GoTo(Mode.Collapsed);
            if (p != null) ((App)Application.Current).ShowChat(p);
        }

        void ChatGroup_Click(object sender, RoutedEventArgs e)
        {
            if (chatConv is not Group g) return;
            GoTo(Mode.Collapsed);
            ((App)Application.Current).ShowGroupEditor(g);
        }

        void ChatInput_TextChanged(object sender, TextChangedEventArgs e) =>
            ChatHint.Visibility = ChatInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        void ChatInput_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; GoTo(Mode.Collapsed); return; }
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; ChatSendTyped(); return; }
            bool paste = (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) ||
                         (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift);
            if (!paste) return;
            IDataObject d;
            try { d = Clipboard.GetDataObject(); } catch { return; }
            if (!HasFiles(d)) return;          // düz metin: normal yapıştır
            e.Handled = true;
            ChatSendData(d);
        }

        static bool HasFiles(IDataObject d) =>
            d != null && (d.GetDataPresent(DataFormats.FileDrop) || d.GetDataPresent(DataFormats.Bitmap) || d.GetDataPresent("FileGroupDescriptorW"));

        void ChatSend_Click(object sender, RoutedEventArgs e) { ChatSendTyped(); ChatInput.Focus(); }

        void ChatSendTyped()
        {
            var text = ChatInput.Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            ChatInput.Clear();
            _ = ChatSend(new List<SendItem> { new SendItem { Text = text.TrimEnd() } });
        }

        void ChatSendData(IDataObject d)
        {
            List<SendItem> items;
            try { items = DropExtractor.Extract(d); }
            catch (Exception ex) { SetChatStatus("Gönderilemedi: " + ex.Message); return; }
            if (items.Count > 0) _ = ChatSend(items);
        }

        async Task ChatSend(List<SendItem> items)
        {
            var p = chatConv;
            if (p == null) return;
            SetChatStatus(null);
            var err = await Peers.SendChatAsync(p, items);
            if (err != null && chatConv == p) SetChatStatus(err);
        }

        void ChatAttach_Click(object sender, RoutedEventArgs e)
        {
            var p = chatPeer;
            if (p == null) return;
            var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = $"{p.Name} bilgisayarına gönder" };
            dialogOpen = true;
            bool ok;
            try { ok = dlg.ShowDialog(this) == true; } finally { dialogOpen = false; }
            HoldAfterDialog();
            if (mode == Mode.Expanded && tab == "chat") FocusChat();
            if (ok) _ = ChatSend(dlg.FileNames.Select(f => new SendItem { Path = f, Name = System.IO.Path.GetFileName(f) }).ToList());
        }

        // ---- dosya seçme penceresinden sonra kartı açık tut
        // Dosya penceresi kapandığında imleç genelde çentiğin dışında kalır; kart hemen kapanmasın.
        // İmleç kısa süre (HoldSeconds) içinde çentiğe girerse normal davranışa dönülür; girmezse kart kapanır.

        const double HoldSeconds = 4;
        readonly DispatcherTimer holdTimer = new();
        DateTime holdUntil = DateTime.MinValue;

        /// <summary>Dosya penceresi açık ya da kapandıktan sonraki bekleme süresi içinde: kart kapanmasın.</summary>
        bool HoldOpen => dialogOpen || DateTime.Now < holdUntil;

        void HoldAfterDialog()
        {
            if (mode != Mode.Expanded || Island.IsMouseOver) return;
            leaveTimer.Stop();
            holdUntil = DateTime.Now.AddSeconds(HoldSeconds);
            holdTimer.Stop();
            holdTimer.Interval = TimeSpan.FromSeconds(HoldSeconds);
            holdTimer.Start();
        }

        void EndHold()
        {
            holdTimer.Stop();
            holdUntil = DateTime.MinValue;
        }

        void HoldTimer_Tick(object sender, EventArgs e)
        {
            EndHold();
            // İmleç hâlâ gelmediyse kapan (sohbet odakta olsa bile)
            if (mode == Mode.Expanded && !Island.IsMouseOver) GoTo(Mode.Collapsed);
        }

        void ChatPage_DragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;   // çentiğin "bilgisayar seç" görünümüne geçmesin
            e.Effects = HasSendable(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void ChatPage_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            ChatSendData(e.Data);
        }

        void ChatMsg_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ChatMessage m) return;
            e.Handled = true;
            if (m.IsFile)
            {
                if (m.FilePath != null && System.IO.File.Exists(m.FilePath)) OpenFile(m.FilePath);
                else SetChatStatus("Dosya bu bilgisayarda yok: " + m.FileName);
                return;
            }
            try { Clipboard.SetText(m.Text ?? ""); SetChatStatus("Kopyalandı."); } catch { }
        }

        void ChatMsg_RightClick(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not ChatMessage m) return;
            e.Handled = true;
            try
            {
                if (m.IsFile && m.FilePath != null && System.IO.File.Exists(m.FilePath))
                {
                    var col = new System.Collections.Specialized.StringCollection { m.FilePath };
                    Clipboard.SetFileDropList(col);
                    SetChatStatus("Dosya kopyalandı — Gezgin'de Ctrl+V ile yapıştırabilirsiniz.");
                }
                else if (m.HasText) { Clipboard.SetText(m.Text); SetChatStatus("Kopyalandı."); }
            }
            catch { }
        }

        // ------------------------------------------------------------------ konum, kenar ve sürükleyerek taşıma
        //
        // Çentik üst, sol ya da sağ kenarda durur (S.Dock). Kenar boyunca konum, çentiğin ortasının ekrandaki
        // koordinatı (pos: üstte x, yanlarda y) ile tutulur. Pencere (560×460) her zaman ekranın içinde ve kenara
        // dayalı kalır; çentik pencere içinde kenar boyunca kaydırılır: boyutu ne olursa olsun ortası pos'a
        // olabildiğince yakın ama ekrandan taşmadan. Böylece köşeye yapıştırılan küçük çentik, büyürken ekranın
        // içine doğru (boş tarafa) genişler. pos = 0 / kenar uzunluğu: o köşeye yapışık.

        bool dragArmed, dragging;
        double dragStart, dragPos0;
        double pos = -1;          // çentiğin ortasının kenar boyunca konumu (ekran, DIP)
        double targetW = 190, targetH = 32;   // çentiğin son hedef boyutu (animasyon bitince varacağı)
        double edgeGap;           // "ada" biçiminde kenardan boşluk

        string DockName => S.Dock == "left" || S.Dock == "right" ? S.Dock : "top";
        bool Side => DockName != "top";

        double ScreenW => SystemParameters.PrimaryScreenWidth;
        double ScreenH => SystemParameters.PrimaryScreenHeight;
        /// <summary>Çentiğin durduğu kenarın uzunluğu.</summary>
        double EdgeLen => Side ? ScreenH : ScreenW;
        /// <summary>Pencerenin kenar boyunca uzunluğu.</summary>
        double WinLen => Side ? Height : Width;
        /// <summary>Çentiğin kenar boyunca hedef uzunluğu.</summary>
        double TargetLen => Side ? targetH : targetW;

        double SavedPos()
        {
            double r = Side ? S.NotchY : S.NotchX;
            return r < 0 ? EdgeLen / 2 : r * EdgeLen;
        }

        void PlaceNotch()
        {
            pos = SavedPos();
            LayoutIsland(null, null);
        }

        /// <summary>Kenar boyunca len uzunluğundaki öğenin pencere içindeki başlangıç boşluğu.</summary>
        double OffsetFor(double len)
        {
            double start = Math.Clamp(pos - len / 2, 0, Math.Max(0, EdgeLen - len));
            return Math.Clamp(start - (Side ? Top : Left), 0, Math.Max(0, WinLen - len));
        }

        /// <summary>Pencereyi kenara yerleştirir ve çentiği hedef boyutuna göre konumlar (d verilirse kayarak).</summary>
        void LayoutIsland(Duration? d, IEasingFunction ease)
        {
            string dock = DockName;
            if (dock == "top")
            {
                Top = 0;
                Left = Math.Clamp(pos - Width / 2, 0, Math.Max(0, ScreenW - Width));
            }
            else
            {
                Left = dock == "left" ? 0 : ScreenW - Width;
                Top = Math.Clamp(pos - Height / 2, 0, Math.Max(0, ScreenH - Height));
            }

            var h = dock == "right" ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            Island.HorizontalAlignment = HoverStrip.HorizontalAlignment = h;
            Island.VerticalAlignment = HoverStrip.VerticalAlignment = VerticalAlignment.Top;

            Thickness At(double off, double gap) => dock switch
            {
                "left" => new Thickness(gap, off, 0, 0),
                "right" => new Thickness(0, off, gap, 0),
                _ => new Thickness(off, gap, 0, 0)
            };

            var m = At(OffsetFor(TargetLen), edgeGap);
            if (d == null)
            {
                Island.BeginAnimation(MarginProperty, null);
                Island.Margin = m;
            }
            else Island.BeginAnimation(MarginProperty, new ThicknessAnimation(m, d.Value) { EasingFunction = ease });

            HoverStrip.Margin = At(OffsetFor(Side ? HoverStrip.Height : HoverStrip.Width), 0);
        }

        static double CursorAlong(Visual v, bool vertical)
        {
            Native.GetCursorPos(out var p);
            var dpi = VisualTreeHelper.GetDpi(v);
            return vertical ? p.Y / dpi.DpiScaleY : p.X / dpi.DpiScaleX;
        }

        void Island_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // Kapalıyken çentiğin her yerinden, açıkken yalnızca üst şeritten (sekmelerin boş kısmı) tutulur
            bool fromHeader = e.OriginalSource is DependencyObject o && IsUnder(o, HeaderBar);
            // Kartın boş kenar payları (içeriğin dışı) da tutma yeridir. Kart imleçle açılınca imleç genelde
            // ekran kenarına bakan payın üstünde kalır (üstte 8 px, yanlarda 18 px): oradan da sürüklenebilsin.
            bool fromEdge = e.OriginalSource == Island;
            if (!(mode == Mode.Collapsed || (mode == Mode.Expanded && (fromHeader || fromEdge)))) return;
            dragArmed = true; dragging = false;
            dragStart = CursorAlong(this, Side);
            // Köşeye yapışıkken kayıtlı konum ekran kenarındadır: görünen ortadan başla
            dragPos0 = Math.Clamp(pos, TargetLen / 2, EdgeLen - TargetLen / 2);
            hoverTimer.Stop();
            Island.CaptureMouse();
        }

        void Island_MouseMove(object sender, MouseEventArgs e)
        {
            if (!dragArmed)
            {
                // Açık kartın boş kenar payı üstünde "taşı" imleci göster
                if (mode == Mode.Expanded)
                    Island.Cursor = Island.IsMouseDirectlyOver ? (Side ? Cursors.SizeNS : Cursors.SizeWE) : null;
                return;
            }
            if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
            double delta = CursorAlong(this, Side) - dragStart;
            if (!dragging && Math.Abs(delta) < 6) return;
            dragging = true;
            leaveTimer.Stop();
            Island.Cursor = Side ? Cursors.SizeNS : Cursors.SizeWE;
            double raw = dragPos0 + delta;
            double lo = TargetLen / 2, hi = EdgeLen - TargetLen / 2;
            // Köşeye değdiyse o köşeye "yapışık" say: kart küçülünce / büyüyünce çentik aynı köşede kalır
            if (raw <= lo) pos = 0;
            else if (raw >= hi) pos = EdgeLen;
            else pos = NearCenter(raw) ? EdgeLen / 2 : raw;   // ortaya yakınsa mıknatıs gibi yapışır
            LayoutIsland(null, null);
        }

        /// <summary>Çentiğin ortası kenarın ortasına bu kadar (px) yaklaşınca ortaya yapışır.</summary>
        const double SnapDistance = 40;

        bool NearCenter(double c) => Math.Abs(c - EdgeLen / 2) < SnapDistance;

        /// <summary>Sürükleme bittiyse konumu kaydeder; gerçekten taşındıysa true.</summary>
        bool EndDrag()
        {
            if (!dragArmed) return false;
            bool moved = dragging;
            dragArmed = dragging = false;
            Island.ReleaseMouseCapture();
            Island.Cursor = null;
            if (moved)
            {
                double r = NearCenter(pos) ? -1 : pos / EdgeLen;   // ortaya yakınsa tam ortala
                if (Side) S.NotchY = r; else S.NotchX = r;
                if (r < 0) PlaceNotch();
                Settings.Save();
                if (!Island.IsMouseOver && mode == Mode.Expanded && !ChatFocused) { leaveTimer.Interval = TimeSpan.FromMilliseconds(350); leaveTimer.Start(); }
            }
            return moved;
        }

        static bool IsUnder(DependencyObject o, DependencyObject parent)
        {
            for (; o != null; o = o is Visual || o is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o))
            {
                if (o == parent) return true;
                if (o is System.Windows.Controls.Primitives.ButtonBase) return false;   // sekme düğmeleri tıklanabilir kalsın
            }
            return false;
        }

        // --- sürükle-bırak

        static bool HasSendable(IDataObject d) =>
            d.GetDataPresent(DataFormats.FileDrop) || d.GetDataPresent(DataFormats.Bitmap) ||
            d.GetDataPresent("FileGroupDescriptorW") || d.GetDataPresent(DataFormats.UnicodeText) || d.GetDataPresent(DataFormats.Text);

        static string Describe(IDataObject d)
        {
            if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] f && f.Length > 0)
                return f.Length == 1 ? System.IO.Path.GetFileName(f[0].TrimEnd('\\')) : $"{f.Length} öğe";
            if (d.GetDataPresent(DataFormats.Bitmap) || d.GetDataPresent("FileGroupDescriptorW")) return "Resim";
            return "Metin";
        }

        void Island_DragEnter(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (!HasSendable(e.Data) || fsHidden || shelfDragging) { e.Effects = DragDropEffects.None; return; }
            dragTimer.Stop(); dragTimer.Start();
            if (mode != Mode.Drop)
            {
                hoverTimer.Stop(); leaveTimer.Stop(); toastTimer.Stop();
                bool any = Peers.Peers.Count > 0;
                DropTargets.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                DropEmpty.Visibility = Visibility.Collapsed;   // "Raf" kutusu her zaman var
                DropTitle.Text = !any ? "Rafa bırakın (eşli bilgisayar yok)"
                               : Peers.Peers.Count == 1 ? $"{Peers.Peers[0].Name} bilgisayarına göndermek ya da rafa koymak için bırakın"
                                                        : "Bir bilgisayarın ya da “Raf”ın üstüne bırakın";
                DropWhat.Text = Describe(e.Data);
                GoTo(Mode.Drop);
                Native.SetTopmost(hwnd);
            }
            e.Effects = DragDropEffects.Copy;
        }

        void Island_DragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            dragTimer.Stop(); dragTimer.Start();
            e.Effects = HasSendable(e.Data) && !shelfDragging ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void Island_DragLeave(object sender, DragEventArgs e) { dragTimer.Stop(); dragTimer.Start(); }

        void Island_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            dragTimer.Stop();
            if (shelfDragging) { GoTo(Mode.Collapsed); return; }
            if (Peers.Peers.Count == 0) { DropToShelf(e.Data); return; }
            if (Peers.Peers.Count == 1) { StartSend(Peers.Peers[0], e.Data); return; }
            GoTo(Mode.Collapsed);
            if (Peers.Peers.Count > 1) Toast("\uE977", "Bir bilgisayar seçin", "Öğeyi bir bilgisayar kutusunun üstüne bırakın");
        }

        static readonly Brush TileHot = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));

        void PeerTile_DragEnter(object sender, DragEventArgs e)
        {
            if (sender is Border b) { b.BorderBrush = TileHot; b.Background = new SolidColorBrush(Color.FromArgb(0x40, 0x3B, 0x82, 0xF6)); }
            Island_DragEnter(sender, e);
        }

        void PeerTile_DragOver(object sender, DragEventArgs e) => Island_DragOver(sender, e);

        void PeerTile_DragLeave(object sender, DragEventArgs e)
        {
            if (sender is Border b) { b.BorderBrush = Brushes.Transparent; b.Background = Theme.FgA(0x1F); }
            Island_DragLeave(sender, e);
        }

        void PeerTile_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            dragTimer.Stop();
            if (sender is Border b) { b.BorderBrush = Brushes.Transparent; b.Background = Theme.FgA(0x1F); }
            if ((sender as FrameworkElement)?.DataContext is Peer p) StartSend(p, e.Data);
        }

        void StartSend(Peer p, IDataObject data)
        {
            List<SendItem> items;
            try { items = DropExtractor.Extract(data); }
            catch (Exception ex) { GoTo(Mode.Collapsed); Toast("\uE783", "Gönderilemedi", ex.Message, seconds: 4); return; }
            if (items.Count == 0) { GoTo(Mode.Collapsed); Toast("\uE783", "Gönderilecek bir şey bulunamadı"); return; }
            _ = SendItems(p, items);
        }

        public async Task<bool> SendItems(Peer p, List<SendItem> items)
        {
            if (mode != Mode.Collapsed) GoTo(Mode.Collapsed);
            string what = items.Count == 1 ? (items[0].IsText ? "Metin" : items[0].Name) : $"{items.Count} öğe";
            ImageSource preview = items.Count == 1 && !items[0].IsText && IsImageFile(items[0].Path) ? ScreenshotWatcher.LoadFile(items[0].Path) : null;
            Toast("\uE724", $"{p.Name} bilgisayarına gönderiliyor", what, progress: 0, seconds: 120);
            var last = DateTime.MinValue;
            var prog = new Progress<(string name, double frac)>(x =>
            {
                if ((DateTime.Now - last).TotalMilliseconds < 120 && x.frac < 1) return;
                last = DateTime.Now;
                if (mode == Mode.Toast) ToastBarScale.ScaleX = Math.Clamp(x.frac, 0, 1);
                ToastRight.Text = $"%{Math.Round(x.frac * 100)}";
            });
            try
            {
                await Peers.SendAsync(p, items, prog);
                if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
                if (preview != null) Toast("", $"{p.Name} bilgisayarına gönderildi ✓", what, preview: preview, seconds: 3);
                else Toast("\uE73E", $"{p.Name} bilgisayarına gönderildi ✓", what, seconds: 3);
                AddFeed("\uE724", $"→ {p.Name}", what);
                return true;
            }
            catch (Exception ex)
            {
                if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
                Toast("\uE783", "Gönderilemedi", ex.Message, seconds: 6);
                AddFeed("\uE783", $"{p.Name}: gönderilemedi", ex.Message);
                return false;
            }
            finally
            {
                foreach (var it in items.Where(i => i.Temp)) try { System.IO.File.Delete(it.Path); } catch { }
            }
        }

        // ------------------------------------------------------------------ ekran görüntüsü

        async void OnScreenshot(ImageSource img, string path)
        {
            if (!S.ScreenshotToasts) return;
            // Win+Shift+S'in seçim katmanı tam ekran bir penceredir; "tam ekran" kontrolüne takılmasın,
            // katman kapansın diye kısa bir süre bekle ve en üste çık.
            await Task.Delay(350);
            if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
            Toast("", "Ekran görüntüsü alındı",
                  path != null ? "Kaydedildi · açmak için tıklayın" : "Panoya kopyalandı",
                  preview: img, seconds: 5,
                  onClick: path != null ? () => OpenFile(path) : null,
                  actions: ScreenshotActions(path));
            Native.SetTopmost(hwnd);
        }

        static void OpenFile(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
        }

        // ------------------------------------------------------------------ periyodik

        void Slow_Tick(object sender, EventArgs e)
        {
            tick++;
            bool fs = S.HideInFullscreen && Native.IsForegroundFullscreen(hwnd);
            if (fs != fsHidden)
            {
                fsHidden = fs;
                if (fs && mode == Mode.Expanded) GoTo(Mode.Collapsed);
                UpdateVisibility();
            }
            if (!fs && tick % 3 == 0) Native.SetTopmost(hwnd);
            if (tick % 2 == 0) CheckPrivacy();
            if (tick % 5 == 0 && S.ShareActivity) Peers.SetActivity(ActivityService.Detect(media, hwnd));

            if (focusEnd != null && DateTime.Now >= focusEnd)
            {
                focusEnd = null;
                Toast("", "Odak süresi bitti", "Kısa bir mola verin", seconds: 6);
                AddFeed("", "Odak süresi bitti", $"{(focusMin > 0 ? focusMin : S.FocusMinutes)} dakika tamamlandı");
            }
            ExtrasTick();

            UpdateCollapsedContent();
            if (mode == Mode.Expanded) { UpdateHeader(); RefreshTiles(); RefreshCall(); }
        }

        void CheckPrivacy()
        {
            var (mic, app) = PrivacyMonitor.Check("microphone");
            var (cam, camApp_) = PrivacyMonitor.Check("webcam");
            OnCameraState(cam, camApp_);
            if (mic && !micActive) { micSince = DateTime.Now; }
            bool changed = mic != micActive;
            micActive = mic; micApp = app; camActive = cam;
            if (changed && mode == Mode.Expanded) GoTo(Mode.Expanded);
        }

        static string Fmt(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        void UpdateCollapsedContent()
        {
            bool playing = media.HasSession && media.IsPlaying;

            MiniCoverBox.Visibility = playing && media.Cover != null ? Visibility.Visible : Visibility.Collapsed;
            MiniCover.ImageSource = media.Cover;

            MiniCallDot.Visibility = micActive ? Visibility.Visible : Visibility.Collapsed;
            MiniCallDot.Fill = new SolidColorBrush(audio.MicMuted == true ? Red : Green);

            if (micActive) MiniLeftText.Text = Fmt(DateTime.Now - micSince);
            else if (!playing) MiniLeftText.Text = DateTime.Now.ToString("HH:mm");
            else MiniLeftText.Text = "";

            MiniRightIcon.Text = ""; MiniRightText.Text = "";
            bool toolMini = ToolsMini(out var tIcon, out var tText);
            if (toolMini) { MiniRightIcon.Text = tIcon; MiniRightText.Text = tText; }
            else if (focusEnd != null) { MiniRightIcon.Text = ""; MiniRightText.Text = Fmt(focusEnd.Value - DateTime.Now); }
            else if (!playing)
            {
                var b = Battery.Get();
                if (b != null) { MiniRightIcon.Text = Battery.Glyph(b.Value.pct, b.Value.charging); MiniRightText.Text = b.Value.pct + "%"; }
            }

            // Ortada: süre çubuğu, şarkı sözü (yalnızca üst kenarda), ikisi birden ya da hiçbiri (ayara göre).
            // Zamanlı sözü olmayan şarkıda söz modları süre çubuğuna döner.
            bool lyr = LyricsActive;
            LyricBox.Visibility = lyr ? Visibility.Visible : Visibility.Collapsed;
            if (lyr && mode == Mode.Collapsed && !fsHidden) { if (!lyricTimer.IsEnabled) { lyricTimer.Start(); LyricTick(); } }
            else lyricTimer.Stop();
            UpdateMiniProgress(playing && !lyr && S.CollapsedMusic != "none");
            UpdateUnderBar(lyr && S.CollapsedMusic == "both");
            UpdateSideExtras(playing);

            EqBars.Visibility = playing && focusEnd == null && !toolMini ? Visibility.Visible : Visibility.Collapsed;
            SetEq(playing && mode == Mode.Collapsed && !S.AutoHide && !fsHidden);
            PrivacyDot.Visibility = camActive ? Visibility.Visible : Visibility.Collapsed;

            if (mode == Mode.Collapsed)
            {
                var (w, h) = CollapsedSize();
                if (w != lastCollapsedW || h != lastCollapsedH) GoTo(Mode.Collapsed);
            }
        }

        /// <summary>
        /// Kapalı çentiğin içeriğini dizer. Üst kenarda soldan sağa; yan kenarlarda (dikey şerit) yukarıdan aşağı:
        /// kapak/süre, ortada dikey ilerleme çubuğu, altta pil/ekolayzer. Yazılar her zaman düz durur.
        /// </summary>
        void ArrangeCollapsed(bool side)
        {
            var g = CollapsedView;
            g.ColumnDefinitions.Clear();
            g.RowDefinitions.Clear();
            var auto = new GridLength(1, GridUnitType.Auto);
            var star = new GridLength(1, GridUnitType.Star);
            var orient = side ? Orientation.Vertical : Orientation.Horizontal;
            var hCenter = side ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            double fs = side ? 10 : 12;

            if (side)
            {
                g.Margin = new Thickness(0, 12, 0, 12);
                g.RowDefinitions.Add(new RowDefinition { Height = auto });
                g.RowDefinitions.Add(new RowDefinition { Height = star });
                g.RowDefinitions.Add(new RowDefinition { Height = auto });
            }
            else
            {
                g.Margin = new Thickness(12, 0, 12, 0);
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = star });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = auto });
            }

            void Place(UIElement e, int i) { Grid.SetRow(e, side ? i : 0); Grid.SetColumn(e, side ? 0 : i); }
            Place(MiniLeft, 0); Place(MiniProgress, 1); Place(MiniVolume, 1); Place(MiniRight, 2);

            // Baş (kapak, arama noktası, saat)
            MiniLeft.Orientation = orient;
            MiniLeft.HorizontalAlignment = hCenter;
            MiniLeft.VerticalAlignment = side ? VerticalAlignment.Top : VerticalAlignment.Center;
            MiniCoverBox.Margin = side ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 6, 0);
            MiniCallDot.Margin = side ? new Thickness(0, 2, 0, 6) : new Thickness(2, 0, 6, 0);
            MiniCallDot.HorizontalAlignment = hCenter;
            MiniLeftText.FontSize = fs;
            MiniLeftText.HorizontalAlignment = hCenter;

            // Orta: geçen süre + ilerleme çubuğu (yanda dikey dolar)
            MiniProgress.Margin = side ? new Thickness(0, 6, 0, 6) : new Thickness(4, 0, 8, 0);
            MiniProgress.HorizontalAlignment = side ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            MiniProgress.VerticalAlignment = side ? VerticalAlignment.Stretch : VerticalAlignment.Center;
            DockPanel.SetDock(MiniPosText, side ? Dock.Top : Dock.Left);
            MiniPosText.Margin = side ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 6, 0);
            MiniPosText.HorizontalAlignment = hCenter;
            MiniBarTrack.Width = side ? 3 : double.NaN;
            MiniBarTrack.Height = side ? double.NaN : 3;
            MiniBarTrack.HorizontalAlignment = side ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            MiniBarTrack.VerticalAlignment = side ? VerticalAlignment.Stretch : VerticalAlignment.Center;
            MiniBarFill.RenderTransformOrigin = side ? new Point(0.5, 0) : new Point(0, 0.5);

            // Son (pil / odak sayacı, ekolayzer, gizlilik noktası)
            MiniRight.Orientation = orient;
            MiniRight.HorizontalAlignment = hCenter;
            MiniRight.VerticalAlignment = side ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            MiniRightIcon.Margin = side ? new Thickness(0, 0, 0, 2) : new Thickness(0, 0, 4, 0);
            MiniRightIcon.HorizontalAlignment = hCenter;
            MiniRightText.FontSize = fs;
            MiniRightText.HorizontalAlignment = hCenter;
            EqBars.Margin = side ? new Thickness(0, 6, 0, 0) : new Thickness(6, 0, 0, 0);
            EqBars.HorizontalAlignment = hCenter;
            PrivacyDot.Margin = side ? new Thickness(0, 6, 0, 0) : new Thickness(6, 0, 0, 0);
            PrivacyDot.HorizontalAlignment = hCenter;
        }

        static readonly System.Globalization.CultureInfo Tr = new("tr-TR");

        /// <summary>
        /// Yan kenarda, bir şey çalmıyorken boş kalan yerler: saatin altına tarih, ortaya dikey ses çubuğu.
        /// Müzik çalınca ortayı ilerleme çubuğu alır.
        /// </summary>
        void UpdateSideExtras(bool playing)
        {
            bool idle = Side && !playing && !micActive;
            MiniDateText.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
            if (idle)
            {
                var now = DateTime.Now;
                MiniDateText.Text = now.ToString("d MMM", Tr) + "\n" + now.ToString("ddd", Tr);
            }
            bool vol = Side && MiniProgress.Visibility != Visibility.Visible;
            MiniVolume.Visibility = vol ? Visibility.Visible : Visibility.Collapsed;
            if (vol) UpdateMiniVolume(audio.Volume, audio.SpeakerMuted);
        }

        void UpdateMiniVolume(float lvl, bool muted)
        {
            if (MiniVolume.Visibility != Visibility.Visible) return;
            MiniVolIcon.Text = VolGlyph(muted, lvl);
            MiniVolScale.ScaleY = Math.Clamp(lvl, 0, 1);
            MiniVolFill.Opacity = muted ? 0.35 : 1;
        }

        /// <summary>Ses çubuğunun üstünde tekerlek: her adımda %2 aç / kıs.</summary>
        void MiniVolume_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            hoverTimer.Stop();
            float v = Math.Clamp(audio.Volume + (e.Delta > 0 ? 0.02f : -0.02f) * Math.Max(1, Math.Abs(e.Delta) / 120), 0f, 1f);
            if (audio.SpeakerMuted && e.Delta > 0) audio.SetSpeakerMute(false);
            audio.SetVolume(v);
            UpdateMiniVolume(v, audio.SpeakerMuted);
            e.Handled = true;
        }

        /// <summary>Ses çubuğundan çentiğin başka yerine geçince, imleçle açılma normal işlesin.</summary>
        void MiniVolume_MouseLeave(object sender, MouseEventArgs e)
        {
            if (Island.IsMouseOver && mode != Mode.Expanded && !fsHidden && S.OpenOnHover && !dragArmed)
            {
                hoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, S.HoverDelayMs));
                hoverTimer.Start();
            }
        }

        /// <summary>Kapalı çentiğin ortası: geçen süre + ilerleme çubuğu (yalnızca süresi bilinen medya çalarken).</summary>
        void UpdateMiniProgress(bool playing)
        {
            var dur = media.Duration;
            bool show = playing && !micActive && dur.TotalSeconds >= 1;
            MiniProgress.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            var pos = media.Position;
            MiniPosText.Text = Fmt(pos);
            double frac = Math.Clamp(pos.TotalSeconds / dur.TotalSeconds, 0, 1);
            MiniBarScale.ScaleX = Side ? 1 : frac;   // yan kenarda çubuk yukarıdan aşağı dolar
            MiniBarScale.ScaleY = Side ? frac : 1;
        }

        /// <summary>"Sözler + süre" modunda sözlerin altındaki ince ilerleme çizgisi.</summary>
        void UpdateUnderBar(bool show)
        {
            var dur = media.Duration;
            show = show && dur.TotalSeconds >= 1;
            MiniUnderBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) MiniUnderScale.ScaleX = Math.Clamp(media.Position.TotalSeconds / dur.TotalSeconds, 0, 1);
        }

        void BuildEq()
        {
            eqStory = new Storyboard();
            Timeline.SetDesiredFrameRate(eqStory, 24);
            var bars = new[] { Eq1, Eq2, Eq3, Eq4 };
            var rnd = new Random(7);
            for (int i = 0; i < bars.Length; i++)
            {
                var a = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
                double t = 0;
                for (int k = 0; k < 5; k++)
                {
                    a.KeyFrames.Add(new EasingDoubleKeyFrame(0.25 + rnd.NextDouble() * 0.75, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(t))));
                    t += 0.18 + rnd.NextDouble() * 0.14;
                }
                Storyboard.SetTarget(a, bars[i]);
                Storyboard.SetTargetProperty(a, new PropertyPath("RenderTransform.ScaleY"));
                eqStory.Children.Add(a);
            }
        }

        void SetEq(bool run)
        {
            if (run == eqRunning) return;
            eqRunning = run;
            if (run) eqStory.Begin(this, true); else eqStory.Stop(this);
        }

        // ------------------------------------------------------------------ açık kart

        void RefreshExpanded()
        {
            UpdateHeader();
            ShowTab(tab, animate: false);
            RefreshMedia();
            suppressVol = true; VolSlider.Value = audio.Volume * 100; suppressVol = false;
            UpdateVolIcon(audio.SpeakerMuted, audio.Volume);
            RefreshTiles();
            RefreshCall();
            RefreshRadios();
            RefreshBrightness();
        }

        void UpdateHeader()
        {
            HeaderDate.Text = DateTime.Now.ToString("ddd d MMM · HH:mm");
            var b = Battery.Get();
            if (b != null)
            {
                BatteryIcon.Text = Battery.Glyph(b.Value.pct, b.Value.charging);
                BatteryText.Text = b.Value.pct + "%";
                BatteryIcon.Foreground = b.Value.pct <= 15 && !b.Value.charging ? new SolidColorBrush(Red) : Theme.Fg;
            }
            else { BatteryIcon.Text = ""; BatteryText.Text = ""; }
        }

        void Tab_Click(object sender, RoutedEventArgs e) => ShowTab((string)((Button)sender).Tag, animate: true);

        void ShowTab(string t, bool animate)
        {
            tab = t;
            HomePage.Visibility = t == "home" ? Visibility.Visible : Visibility.Collapsed;
            ClipPage.Visibility = t == "clip" ? Visibility.Visible : Visibility.Collapsed;
            FeedPage.Visibility = t == "feed" ? Visibility.Visible : Visibility.Collapsed;
            DevPage.Visibility = t == "dev" ? Visibility.Visible : Visibility.Collapsed;
            if (t != "tools") ResetNote();
            ToolsPage.Visibility = t == "tools" ? Visibility.Visible : Visibility.Collapsed;
            TabTools.Opacity = t == "tools" ? 1 : 0.5;
            if (t == "tools") OnToolsShown();
            ChatPage.Visibility = t == "chat" ? Visibility.Visible : Visibility.Collapsed;
            TabDev.Opacity = t == "dev" || t == "chat" ? 1 : 0.5;
            if (t == "chat") FocusChat(); else SetActivatable(false);
            TabHome.Opacity = t == "home" ? 1 : 0.5;
            TabClip.Opacity = t == "clip" ? 1 : 0.5;
            TabFeed.Opacity = t == "feed" ? 1 : 0.5;
            if (animate && mode == Mode.Expanded) Animate(524, ExpandedHeight());
        }

        void RefreshCall()
        {
            CallBanner.Visibility = micActive ? Visibility.Visible : Visibility.Collapsed;
            if (!micActive) return;
            bool muted = audio.MicMuted == true;
            CallText.Text = $"{(string.IsNullOrEmpty(micApp) ? "Mikrofon kullanımda" : micApp)} · {Fmt(DateTime.Now - micSince)}{(muted ? " · sessizde" : "")}{(camActive ? " · kamera açık" : "")}";
            CallDot.Fill = new SolidColorBrush(muted ? Red : Green);
            CallMuteBtn.Content = muted ? "" : "";
        }

        void RefreshTiles()
        {
            bool micMuted = audio.MicMuted == true;
            SetTile(MicTile, micMuted, Red);
            MicTileIcon.Text = micMuted ? "" : "";
            SetTile(FocusTile, focusEnd != null, Blue);
            FocusTileText.Text = focusEnd != null ? Fmt(focusEnd.Value - DateTime.Now) : $"Odak {S.FocusMinutes}dk";
            UpdateRemotePanel();
        }

        static void SetTile(Button b, bool active, Color c) =>
            b.Background = active ? new SolidColorBrush(c) : Theme.FgA(0x1F);

        // ------------------------------------------------------------------ medya

        void OnMediaChanged()
        {
            OnMediaChangedExtra();
            UpdateSuggestions();
            UpdateLyrics();
            UpdateCollapsedContent();
            if (mode == Mode.Expanded) RefreshMedia();
            var acc = media.Accent ?? Theme.Foreground;
            var brush = new SolidColorBrush(acc);
            foreach (var r in new[] { Eq1, Eq2, Eq3, Eq4 }) r.Fill = brush;
            SeekSlider.Foreground = brush;
        }

        void OnTrackChanged()
        {
            if (!S.TrackToasts || !media.IsPlaying || mode != Mode.Collapsed || fsHidden) return;
            var key = media.Title + "|" + media.Artist;
            if (key == lastToastTrack) return;
            lastToastTrack = key;
            Brush cover = media.Cover != null ? new ImageBrush(media.Cover) { Stretch = Stretch.UniformToFill } : null;
            Toast(cover == null ? "" : "", media.Title, media.Artist, leftBrush: cover, seconds: 3);
        }

        void RefreshMedia()
        {
            bool has = media.HasSession && !string.IsNullOrEmpty(media.Title);
            SongTitle.Text = has ? media.Title : "Şu an bir şey çalmıyor";
            SongArtist.Text = has ? media.Artist : "Spotify, tarayıcı ya da herhangi bir oynatıcıda bir şey başlatın";
            Cover.ImageSource = media.Cover;
            PlayBtn.Content = media.IsPlaying ? "" : "";
            UpdateProgress();
            UpdateLyricsToggle();
        }

        // ------------------------------------------------------------------ üst barda şarkı sözleri

        const double LyricsExtraWidth = 230;
        readonly DispatcherTimer lyricTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
        List<LyricLine> lyrics;
        string lyricsKey;
        int lyricsSeq, lyricIdx = -2;
        bool lyricOnA = true, lyricTimerHooked;

        /// <summary>Kapalı çentikte şarkı sözü gösteriliyor mu (ayar açık, çalıyor ve bu şarkının zamanlı sözü var).</summary>
        bool LyricsActive => WantsLyrics && !S.AutoHide && !Side && media.HasSession && media.IsPlaying && lyrics != null;

        /// <summary>Ayar söz gösteren modlardan biri mi ("lyrics" ya da "both").</summary>
        static bool WantsLyrics => S.CollapsedMusic == "lyrics" || S.CollapsedMusic == "both";

        /// <summary>Kartın ♪ düğmesi sözleri kapatırken hangi söz modundan çıkıldığı (yeniden açınca ona döner).</summary>
        string lastLyricsMode = "lyrics";

        async void UpdateLyrics()
        {
            if (!lyricTimerHooked) { lyricTimerHooked = true; lyricTimer.Tick += (s, e) => LyricTick(); }
            bool want = WantsLyrics && media.HasSession && !string.IsNullOrEmpty(media.Title);
            var key = want ? media.Title + "|" + media.Artist : null;
            if (key == lyricsKey) return;
            lyricsKey = key;
            int seq = ++lyricsSeq;
            lyrics = null; lyricIdx = -2;
            UpdateLyricsToggle();
            if (!want) { UpdateCollapsedContent(); return; }

            // Süre birkaç yüz ms sonra gelebilir (oynatıcı zaman çizelgesini geç bildirir)
            if (media.Duration.TotalSeconds < 1) await Task.Delay(700);
            if (seq != lyricsSeq) return;
            var found = await LyricsService.GetAsync(media.Title, media.Artist, media.Album, media.Duration);
            if (seq != lyricsSeq) return;
            lyrics = found;
            UpdateLyricsToggle();
            UpdateCollapsedContent();
        }

        void LyricTick()
        {
            if (lyrics == null) return;
            if (MiniUnderBar.Visibility == Visibility.Visible && media.Duration.TotalSeconds >= 1)
                MiniUnderScale.ScaleX = Math.Clamp(media.Position.TotalSeconds / media.Duration.TotalSeconds, 0, 1);
            int i = LyricsService.IndexAt(lyrics, media.Position + TimeSpan.FromMilliseconds(150));
            if (i == lyricIdx) return;
            bool first = lyricIdx == -2;
            lyricIdx = i;
            var text = i < 0 || string.IsNullOrWhiteSpace(lyrics[i].Text) ? "♪" : lyrics[i].Text;
            ShowLyric(text, animate: !first);
        }

        /// <summary>Eski satır yukarı kayıp söner, yenisi alttan gelir.</summary>
        void ShowLyric(string text, bool animate)
        {
            var incoming = lyricOnA ? LyricB : LyricA;
            var outgoing = lyricOnA ? LyricA : LyricB;
            lyricOnA = !lyricOnA;
            incoming.Text = text;
            var d = TimeSpan.FromMilliseconds(animate ? 260 : 1);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var tin = (TranslateTransform)incoming.RenderTransform;
            var tout = (TranslateTransform)outgoing.RenderTransform;
            tin.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(animate ? 14 : 0, 0, d) { EasingFunction = ease });
            incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(animate ? 0 : 1, 1, d));
            tout.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, animate ? -14 : 0, d) { EasingFunction = ease });
            outgoing.BeginAnimation(OpacityProperty, new DoubleAnimation(0, d));
        }

        void UpdateLyricsToggle()
        {
            LyricsToggle.IsChecked = WantsLyrics;
            LyricsToggle.ToolTip = !WantsLyrics ? "Üst barda şarkı sözlerini göster"
                : lyricsKey == null ? "Üst barda şarkı sözleri gösterilecek"
                : lyrics != null ? "Üst barda şarkı sözleri gösteriliyor · tıkla: süre çubuğuna dön"
                : "Bu şarkının zamanlı sözü bulunamadı (ya da aranıyor) · üst barda süre çubuğu gösteriliyor";
        }

        void LyricsToggle_Click(object sender, RoutedEventArgs e)
        {
            if (LyricsToggle.IsChecked == true) S.CollapsedMusic = lastLyricsMode;
            else { if (WantsLyrics) lastLyricsMode = S.CollapsedMusic; S.CollapsedMusic = "status"; }
            Settings.Save();
            lyricsKey = "\0";
            UpdateLyrics();
        }

        void UpdateProgress()
        {
            var dur = media.Duration;
            if (!media.HasSession || dur.TotalSeconds < 1) { SeekRow.Visibility = Visibility.Hidden; return; }
            SeekRow.Visibility = Visibility.Visible;
            var pos = media.Position;
            if (!seekDragging) SeekSlider.Value = pos.TotalSeconds / dur.TotalSeconds;
            PosText.Text = Fmt(seekDragging ? TimeSpan.FromSeconds(SeekSlider.Value * dur.TotalSeconds) : pos);
            DurText.Text = Fmt(dur);
        }

        // ------------------------------------------------------------------ önerilen şarkılar

        const double SuggestHeight = 126;
        string suggestKey;
        int suggestSeq;

        const int SuggestPageSize = 5;
        List<Suggestion> suggestAll;   // çalan şarkı için gelen tüm öneriler (karışık, sabit sıra)
        int suggestPage;

        async void UpdateSuggestions()
        {
            bool has = S.MusicSuggestions && media.HasSession && !string.IsNullOrEmpty(media.Title);
            // Eklenti bağlıysa: YouTube'un senin oturumunla gösterdiği yan öneriler (en doğru kaynak)
            var tab = has && !MusicSuggest.IsMusicApp(media.SourceApp) ? BrowserBridge.FindPlaying(media.Title) : null;
            var fromTab = tab?.CurrentRelated;
            if (fromTab?.Count > 0)
            {
                var bkey = "ext|" + tab.Id + "|" + tab.VideoId + "|" + fromTab.Count;
                if (bkey == suggestKey) return;
                suggestKey = bkey;
                ++suggestSeq;
                SetSuggestions(fromTab);
                return;
            }
            var key = has ? media.Title + "|" + media.Artist : null;
            if (key == suggestKey) return;
            suggestKey = key;
            int seq = ++suggestSeq;
            if (!has) { SetSuggestions(null); return; }

            string title = media.Title, artist = media.Artist, src = media.SourceApp;
            var list = await MusicSuggest.GetAsync(title, artist, count: int.MaxValue, sourceApp: src);
            // Ağ aksarsa boş kalmasın: birkaç kez daha dene
            for (int i = 0; i < 3 && list.Count == 0 && seq == suggestSeq; i++)
            {
                await Task.Delay(3000 * (i + 1));
                if (seq != suggestSeq) return;
                list = await MusicSuggest.GetAsync(title, artist, count: int.MaxValue, sourceApp: src);
            }
            if (seq != suggestSeq) return;
            SetSuggestions(list.Count > 0 ? list : null);
        }

        void SetSuggestions(List<Suggestion> list)
        {
            var vis = list == null ? Visibility.Collapsed : Visibility.Visible;
            suggestAll = list;
            suggestPage = 0;
            ShowSuggestPage();
            if (list != null) SuggestHeader.Text = list[0].VideoId != null
                ? "YouTube önerileri · sıradaki videolar"
                : $"Önerilenler · {MusicSuggest.CleanArtist(media.Artist) ?? "benzer şarkılar"} sevenler için";
            if (SuggestPanel.Visibility == vis) return;
            SuggestPanel.Visibility = vis;
            if (mode == Mode.Expanded && tab == "home") Animate(524, ExpandedHeight());
        }

        int SuggestPages => suggestAll == null ? 0 : (suggestAll.Count + SuggestPageSize - 1) / SuggestPageSize;

        /// <summary>Öneriler 5'erli sayfalar halinde; oklar sayfalar arasında gezer.</summary>
        void ShowSuggestPage()
        {
            int pages = SuggestPages;
            SuggestList.ItemsSource = suggestAll?.Skip(suggestPage * SuggestPageSize).Take(SuggestPageSize).ToList();
            SuggestPrevBtn.IsEnabled = suggestPage > 0;
            SuggestNextBtn.IsEnabled = suggestPage < pages - 1;
            SuggestPrevBtn.Visibility = SuggestNextBtn.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
            SuggestPage.Text = pages > 1 ? $"{suggestPage + 1}/{pages}" : "";
        }

        void SuggestPrev_Click(object sender, RoutedEventArgs e)
        {
            if (suggestPage > 0) { suggestPage--; ShowSuggestPage(); }
        }

        void SuggestNext_Click(object sender, RoutedEventArgs e)
        {
            if (suggestPage < SuggestPages - 1) { suggestPage++; ShowSuggestPage(); }
        }

        void Suggest_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is Suggestion s)
            {
                _ = MusicSuggest.Open(s, media.SourceApp, media.Title);
                GoTo(Mode.Collapsed);
            }
        }

        void Play_Click(object sender, RoutedEventArgs e) => media.PlayPause();
        void Next_Click(object sender, RoutedEventArgs e) => media.Next();
        void Prev_Click(object sender, RoutedEventArgs e) => media.Previous();
        void Seek_MouseDown(object sender, MouseButtonEventArgs e) => seekDragging = true;
        void Seek_MouseUp(object sender, MouseButtonEventArgs e)
        {
            Dispatcher.BeginInvoke(() =>
            {
                seekDragging = false;
                media.Seek(TimeSpan.FromSeconds(SeekSlider.Value * media.Duration.TotalSeconds));
            }, DispatcherPriority.Background);
        }

        // ------------------------------------------------------------------ ses / parlaklık / mikrofon

        void OnVolumeChanged(float lvl, bool muted, bool self)
        {
            UpdateMiniVolume(lvl, muted);
            if (mode == Mode.Expanded)
            {
                suppressVol = true; VolSlider.Value = lvl * 100; suppressVol = false;
                UpdateVolIcon(muted, lvl);
                return;
            }
            if (self) return;
            Toast(VolGlyph(muted, lvl), muted ? "Ses kapalı" : "Ses", null, muted ? 0 : lvl, right: muted ? "" : $"{Math.Round(lvl * 100)}%", seconds: 1.6);
        }

        static string VolGlyph(bool muted, float lvl) =>
            muted || lvl <= 0.001 ? "" : lvl < 0.34 ? "" : lvl < 0.67 ? "" : "";

        void UpdateVolIcon(bool muted, float lvl) => VolIcon.Content = VolGlyph(muted, lvl);

        void Vol_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (suppressVol) return;
            audio.SetVolume((float)(e.NewValue / 100));
            UpdateVolIcon(false, (float)(e.NewValue / 100));
        }

        void VolIcon_Click(object sender, RoutedEventArgs e)
        {
            bool m = !audio.SpeakerMuted;
            audio.SetSpeakerMute(m);
            UpdateVolIcon(m, audio.Volume);
        }

        async void RefreshBrightness()
        {
            var v = await Task.Run(Brightness.Get);
            BrightRow.Visibility = v == null ? Visibility.Hidden : Visibility.Visible;
            if (v != null) { suppressBright = true; BrightSlider.Value = v.Value; suppressBright = false; }
        }

        void Bright_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!suppressBright) Brightness.SetAsync((int)Math.Round(e.NewValue));
        }

        void MicToggle_Click(object sender, RoutedEventArgs e) => ToggleMic();

        void ToggleMic()
        {
            var muted = audio.ToggleMicMute();
            if (muted == null) { Toast("", "Mikrofon bulunamadı"); return; }
            RefreshTiles(); RefreshCall(); UpdateCollapsedContent();
            Toast(muted.Value ? "" : "", muted.Value ? "Mikrofon kapalı" : "Mikrofon açık", "Tüm uygulamalarda",
                  leftBrush: new SolidColorBrush(muted.Value ? Red : Green));
        }

        // ------------------------------------------------------------------ hızlı anahtarlar

        async void RefreshRadios()
        {
            try
            {
                var radios = await Radio.GetRadiosAsync();
                wifi = radios.FirstOrDefault(r => r.Kind == RadioKind.WiFi);
                bt = radios.FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
            }
            catch { }
            WifiTile.IsEnabled = wifi != null;
            BtTile.IsEnabled = bt != null;
            SetTile(WifiTile, wifi?.State == RadioState.On, Blue);
            SetTile(BtTile, bt?.State == RadioState.On, Blue);
        }

        async Task ToggleRadio(Radio r)
        {
            if (r == null) return;
            try
            {
                await Radio.RequestAccessAsync();
                await r.SetStateAsync(r.State == RadioState.On ? RadioState.Off : RadioState.On);
            }
            catch { }
            RefreshRadios();
        }

        async void Wifi_Click(object sender, RoutedEventArgs e) => await ToggleRadio(wifi);
        async void Bt_Click(object sender, RoutedEventArgs e) => await ToggleRadio(bt);

        async void Shot_Click(object sender, RoutedEventArgs e)
        {
            GoTo(Mode.Collapsed);
            await Task.Delay(250);
            try { Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true }); } catch { }
        }

        void ColorTile_Click(object sender, RoutedEventArgs e)
        {
            GoTo(Mode.Collapsed);
            Toast("", "Renk seçici", $"İmleci renge götürün, {S.HotkeyColor} ile alın", seconds: 3);
        }

        void PickColor()
        {
            Native.GetCursorPos(out var p);
            var dc = Native.GetDC(IntPtr.Zero);
            uint c = Native.GetPixel(dc, p.X, p.Y);
            Native.ReleaseDC(IntPtr.Zero, dc);
            byte r = (byte)(c & 0xFF), g = (byte)((c >> 8) & 0xFF), b = (byte)((c >> 16) & 0xFF);
            string hex = $"#{r:X2}{g:X2}{b:X2}";
            try { Clipboard.SetText(hex); } catch { }
            if (mode == Mode.Expanded) GoTo(Mode.Collapsed);
            Toast("", "Renk kopyalandı", hex, leftBrush: new SolidColorBrush(Color.FromRgb(r, g, b)), right: $"rgb({r}, {g}, {b})");
        }

        void FocusTile_Click(object sender, RoutedEventArgs e)
        {
            if (focusEnd == null) { StartFocus(S.FocusMinutes); return; }
            focusEnd = null;
            RefreshTiles();
            UpdateCollapsedContent();
        }

        void Settings_Click(object sender, RoutedEventArgs e)
        {
            GoTo(Mode.Collapsed);
            ((App)Application.Current).ShowSettings();
        }

        // ------------------------------------------------------------------ pano

        static ClipItem ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as ClipItem;

        void ClipRow_Click(object sender, MouseButtonEventArgs e)
        {
            var item = ItemOf(sender);
            if (item == null) return;
            Clipboard_.CopyBack(item);
            GoTo(Mode.Collapsed);
            Toast("", "Kopyalandı", item.Preview, seconds: 1.6);
        }

        void ClipPin_Click(object sender, RoutedEventArgs e) { var i = ItemOf(sender); if (i != null) Clipboard_.TogglePin(i); }
        void ClipDelete_Click(object sender, RoutedEventArgs e) { var i = ItemOf(sender); if (i != null) Clipboard_.Remove(i); }
        void ClipClear_Click(object sender, RoutedEventArgs e) => Clipboard_.ClearUnpinned();

        // ------------------------------------------------------------------ akış & API

        void UpdateFeedEmpty() =>
            FeedEmpty.Visibility = feed.Count == 0 && tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        public void AddFeed(string icon, string title, string text)
        {
            feed.Insert(0, new FeedItem { Icon = icon, Title = title, Text = text });
            while (feed.Count > 50) feed.RemoveAt(feed.Count - 1);
        }

        static string Str(JsonElement? b, string name)
        {
            if (b is JsonElement e && e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v))
                return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
            return null;
        }

        (int, string) HandleApi(string route, JsonElement? body)
        {
            switch (route)
            {
                case "GET /":
                case "GET /status":
                    return (200, "{\"ok\":true,\"app\":\"rantix\",\"version\":\"" + Updater.Current.ToString(3) + "\"}");

                case "POST /notify":
                {
                    var title = Str(body, "title");
                    if (string.IsNullOrEmpty(title)) return (400, "{\"error\":\"title gerekli\"}");
                    var text = Str(body, "text");
                    var icon = Str(body, "icon") ?? "";
                    var open = Str(body, "open");
                    double sec = double.TryParse(Str(body, "duration"), System.Globalization.NumberStyles.Any,
                                                 System.Globalization.CultureInfo.InvariantCulture, out var d) ? Math.Clamp(d, 1, 30) : 4;
                    Dispatcher.BeginInvoke(() =>
                    {
                        AddFeed(icon, title, text);
                        Toast(icon, title, text, seconds: sec,
                              onClick: string.IsNullOrWhiteSpace(open) ? null : () => OpenTarget(open));
                    });
                    return (200, "{\"ok\":true}");
                }

                case "POST /tile":
                {
                    var id = Str(body, "id");
                    if (string.IsNullOrEmpty(id)) return (400, "{\"error\":\"id gerekli\"}");
                    bool remove = Str(body, "remove") is string r && r.Equals("true", StringComparison.OrdinalIgnoreCase);
                    var title = Str(body, "title");
                    var value = Str(body, "value");
                    var open = Str(body, "open");
                    if (id.StartsWith("rem:")) return (400, "{\"error\":\"rem: ile başlayan kimlikler hatırlatıcılara ayrılmıştır\"}");
                    Dispatcher.BeginInvoke(() =>
                    {
                        var t = tiles.FirstOrDefault(x => x.Id == id);
                        if (remove) { if (t != null) tiles.Remove(t); return; }
                        if (t == null) tiles.Add(t = new TileItem { Id = id });
                        t.Title = title ?? t.Title ?? id;
                        t.Value = value ?? t.Value ?? "";
                        if (open != null) t.Open = open;   // "" = tıklama eylemini kaldır
                    });
                    return (200, "{\"ok\":true}");
                }

                case "GET /devices":
                {
                    var list = Dispatcher.Invoke(() => Peers.Peers.Select(p => new { id = p.Id, name = p.Name, online = p.Online, state = p.State, lastSeen = p.LastSeen, presence = p.Presence }).ToList());
                    return (200, JsonSerializer.Serialize(new { id = Peers.MyId, name = Peers.MyName, peers = list }));
                }

                case "POST /send":
                {
                    var to = Str(body, "to");
                    var path = Str(body, "path");
                    var text = Str(body, "text");
                    var peer = Dispatcher.Invoke(() => Peers.Find(to));
                    if (peer == null) return (404, "{\"error\":\"eşli bilgisayar bulunamadı\"}");
                    var items = new List<SendItem>();
                    bool asChat = Str(body, "chat") is string cs && cs.Equals("true", StringComparison.OrdinalIgnoreCase);
                    if (!string.IsNullOrEmpty(text)) items.Add(new SendItem { Text = text, Chat = asChat });
                    if (!string.IsNullOrEmpty(path))
                    {
                        if (System.IO.Directory.Exists(path)) items.Add(DropExtractor.ZipFolder(path));
                        else if (System.IO.File.Exists(path)) items.Add(new SendItem { Path = path, Name = System.IO.Path.GetFileName(path) });
                        else return (404, "{\"error\":\"dosya yok\"}");
                    }
                    if (items.Count == 0) return (400, "{\"error\":\"path ya da text gerekli\"}");
                    bool ok = Dispatcher.Invoke(() => SendItems(peer, items)).GetAwaiter().GetResult();
                    return ok ? (200, "{\"ok\":true}") : (502, "{\"error\":\"gönderilemedi\"}");
                }

                case "POST /chat":
                {
                    var peer = Dispatcher.Invoke(() => Peers.Find(Str(body, "to")));
                    if (peer == null) return (404, "{\"error\":\"eşli bilgisayar bulunamadı\"}");
                    Dispatcher.BeginInvoke(() => OpenChat(peer));
                    return (200, "{\"ok\":true}");
                }

                case "POST /pair":
                {
                    var id = Str(body, "id");
                    Dispatcher.BeginInvoke(() => ((App)Application.Current).ShowDevices().StartPair(id));
                    return (202, "{\"ok\":true}");
                }

                case "POST /pair/respond":
                {
                    bool accept = Str(body, "accept") is string a && a.Equals("true", StringComparison.OrdinalIgnoreCase);
                    Dispatcher.Invoke(() => ((App)Application.Current).ShowDevices().Respond(accept));
                    return (200, "{\"ok\":true}");
                }

                default:
                    return HandleApiTools(route, body) ?? HandleApiExtra(route, body)
                        ?? (404, "{\"error\":\"bilinmeyen uç nokta\",\"endpoints\":[\"GET /status\",\"POST /notify\",\"POST /tile\",\"POST /remind\",\"GET /reminders\",\"GET /devices\",\"POST /send\",\"GET /tools\",\"POST /timer\",\"POST /timer/stop\",\"POST /shelf\"]}");
            }
        }

        public void Shutdown()
        {
            api.Stop();
            shots.Stop();
            StopExtras();
            winNotify.Stop();
            Peers.Stop();
            Clipboard_.Save();
            for (int i = 1; i <= 3; i++) Native.UnregisterHotKey(hwnd, i);
            Native.RemoveClipboardFormatListener(hwnd);
        }
    }
}
