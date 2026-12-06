using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Rantix
{
    /// <summary>
    /// Ekranın üst ortasında duran çentik. Kapalıyken ince çubuk (çalan şarkı / yeni mesaj); üzerine gelince ya da
    /// tıklayınca kişiler ve mini sohbet açılır. Dosya sürüklenince kişiler kutucuk olarak açılır: bırakılan kişiye gider.
    /// </summary>
    public partial class NotchWindow : Window
    {
        enum Mode { Bar, Toast, Panel, Drop }

        readonly PeerService peers;
        readonly ObservableCollection<IConversation> convs = new();
        readonly ObservableCollection<Peer> tiles = new();
        Mode mode = Mode.Bar;
        IConversation chat;
        ObservableCollection<ChatMessage> chatList;
        int unread;
        IConversation toastConv, lastIncoming;
        bool pointerInside, hiddenForFullscreen;
        readonly DispatcherTimer hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
        readonly DispatcherTimer leaveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
        readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
        readonly DispatcherTimer dragLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        Mode beforeDrop;

        public NotchWindow() : this(App.Peers) { }

        public NotchWindow(PeerService peers)
        {
            this.peers = peers;
            InitializeComponent();
            Convs.ItemsSource = convs;
            Tiles.ItemsSource = tiles;
            Rebuild();
            peers.Peers.CollectionChanged += (s, e) => Rebuild();
            peers.Groups.CollectionChanged += (s, e) => Rebuild();
            peers.RelayChanged += () => Dispatcher.UIThread.Post(UpdateBar);
            App.ActivityScanned += OnScan;

            peers.Received += (p, path, text, isChat) => Dispatcher.UIThread.Post(() =>
                Incoming(p, text ?? (path != null ? "📎 " + Path.GetFileName(path) : null)));
            peers.GroupMessage += (g, m) => Dispatcher.UIThread.Post(() =>
                Incoming(g, (m.From != null ? m.From + ": " : "") + (m.Text ?? "📎 " + m.FileName)));
            peers.GroupJoined += (g, by) => Dispatcher.UIThread.Post(() => Toast(g, $"{by} sizi “{g.Name}” grubuna ekledi"));
            peers.PairRequested += r => Dispatcher.UIThread.Post(() => Toast(null, $"{r.FromName} eşleşmek istiyor · pencereye bakın"));

            hoverTimer.Tick += (s, e) =>
            {
                hoverTimer.Stop();
                if (!pointerInside || mode is not (Mode.Bar or Mode.Toast)) return;
                var t = toastConv ?? (unread > 0 ? lastIncoming : null);
                OpenPanel();
                if (t != null) OpenChat(t);
            };
            leaveTimer.Tick += (s, e) => { leaveTimer.Stop(); MaybeCollapse(); };
            toastTimer.Tick += (s, e) => { toastTimer.Stop(); if (mode == Mode.Toast) SetMode(Mode.Bar); };
            dragLeaveTimer.Tick += (s, e) => { dragLeaveTimer.Stop(); if (mode == Mode.Drop) SetMode(beforeDrop == Mode.Panel ? Mode.Panel : Mode.Bar); };

            PointerEntered += (s, e) => { pointerInside = true; leaveTimer.Stop(); if (Settings.Current.OpenOnHover) hoverTimer.Start(); };
            PointerExited += (s, e) => { pointerInside = false; hoverTimer.Stop(); leaveTimer.Start(); };
            Bar.PointerPressed += (s, e) => { if (mode is Mode.Bar or Mode.Toast) { var t = toastConv ?? (unread > 0 ? lastIncoming : null); OpenPanel(); if (t != null) OpenChat(t); Activate(); } };
            Deactivated += (s, e) => { if (!pointerInside) leaveTimer.Start(); };
            KeyDown += (s, e) => { if (e.Key == Key.Escape) SetMode(Mode.Bar); };
            Input.AddHandler(KeyDownEvent, Input_KeyDown, RoutingStrategies.Tunnel);

            AddHandler(DragDrop.DragEnterEvent, OnDragEnter);
            AddHandler(DragDrop.DragOverEvent, OnDragOver);
            AddHandler(DragDrop.DragLeaveEvent, (s, e) => dragLeaveTimer.Start());
            AddHandler(DragDrop.DropEvent, OnDrop);

            Opened += (s, e) => { SetMode(Mode.Bar); UpdateBar(); };
        }

        // ------------------------------------------------------------------ boyut ve konum

        void SetMode(Mode m)
        {
            mode = m;
            Panel.IsVisible = m == Mode.Panel;
            DropView.IsVisible = m == Mode.Drop;
            Bar.IsVisible = m is Mode.Bar or Mode.Toast;
            double w, h;
            switch (m)
            {
                case Mode.Panel: w = 440; h = 540; break;
                case Mode.Drop:
                    w = 440;
                    int rows = Math.Max(1, (int)Math.Ceiling(tiles.Count / 3.0));
                    h = 70 + Math.Min(rows, 4) * 100; break;
                case Mode.Toast: w = 400; h = 34; break;
                default: w = BarText.Text is { Length: > 12 } ? 340 : 240; h = 34; break;
            }
            if (m == Mode.Bar) { toastConv = null; UpdateBar(); }
            Shell.CornerRadius = m is Mode.Bar or Mode.Toast ? new CornerRadius(0, 0, 16, 16) : new CornerRadius(0, 0, 22, 22);
            Width = w; Height = h;
            Place();
        }

        void Place()
        {
            var sc = Screens.Primary ?? Screens.All.FirstOrDefault();
            if (sc == null) return;
            var b = sc.Bounds;
            int pw = (int)Math.Round(Width * sc.Scaling);
            Position = new PixelPoint(b.X + (b.Width - pw) / 2, b.Y);
        }

        // ------------------------------------------------------------------ çubuk

        void UpdateBar()
        {
            var c = peers.RelayConnected;
            BarDot.Fill = new SolidColorBrush(Color.Parse(c == true ? "#22C55E" : c == false ? "#F59E0B" : "#4B5068"));
            Badge.IsVisible = unread > 0;
            BadgeText.Text = unread > 9 ? "9+" : unread.ToString();
            if (mode != Mode.Bar) return;
            var m = LinuxActivity.LastMedia;
            BarText.Text = m == null ? "rantix"
                : (m.Kind == "watch" ? "▶ " : "♪ ") + m.Name + (string.IsNullOrEmpty(m.Detail) ? "" : " – " + m.Detail);
            double want = BarText.Text.Length > 12 ? 340 : 240;
            if (Math.Abs(Width - want) > 1) { Width = want; Place(); }
        }

        void OnScan()
        {
            // Tam ekran (oyun, video) sırasında çentik gizlenir
            bool full = LinuxActivity.LastFullscreen;
            if (full && mode == Mode.Bar && IsVisible) { hiddenForFullscreen = true; Hide(); }
            else if (!full && hiddenForFullscreen) { hiddenForFullscreen = false; Show(); SetMode(Mode.Bar); }
            UpdateBar();
        }

        void Incoming(IConversation c, string text)
        {
            if (c == null) return;
            if (mode == Mode.Panel && chat == c) return;          // zaten bu sohbet açık
            if (((App)Application.Current).Main?.Viewing(c) == true) return;
            unread++;
            lastIncoming = c;
            Toast(c, c.Name + ": " + (text ?? "yeni ileti"));
        }

        void Toast(IConversation c, string text)
        {
            if (mode is Mode.Panel or Mode.Drop) { UpdateBar(); return; }
            if (hiddenForFullscreen) { Desktop.Notify(c?.Name ?? "rantix", text); return; }
            toastConv = c;
            BarText.Text = text;
            SetMode(Mode.Toast);
            UpdateBar();
            toastTimer.Stop(); toastTimer.Start();
        }

        // ------------------------------------------------------------------ panel

        void Rebuild()
        {
            convs.Clear();
            foreach (var p in peers.Peers.OrderByDescending(p => p.Online == true).ThenBy(p => p.Name)) convs.Add(p);
            foreach (var g in peers.Groups.OrderBy(g => g.Name)) convs.Add(g);
            ListEmpty.IsVisible = convs.Count == 0;
            if (chat != null && !convs.Contains(chat)) ShowList();
        }

        void OpenPanel()
        {
            unread = 0;
            Rebuild();
            if (chat == null) ShowList();
            SetMode(Mode.Panel);
            UpdateBar();
        }

        void MaybeCollapse()
        {
            if (pointerInside || mode != Mode.Panel) return;
            if (IsActive && (Input.IsFocused && !string.IsNullOrEmpty(Input.Text))) return;   // yazarken kapanmasın
            SetMode(Mode.Bar);
        }

        void ShowList()
        {
            if (chat != null) chat.PropertyChanged -= OnChatChanged;
            if (chatList != null) chatList.CollectionChanged -= OnMessages;
            chat = null; chatList = null;
            Messages.ItemsSource = null;
            ListView.IsVisible = true; ChatView.IsVisible = false; BackBtn.IsVisible = false;
            PanelTitle.Text = peers.MyName;
            PanelSub.Text = "PC ID " + Settings.FormatId(peers.MyId);
        }

        void OpenChat(IConversation c)
        {
            if (chat != null) chat.PropertyChanged -= OnChatChanged;
            if (chatList != null) chatList.CollectionChanged -= OnMessages;
            chat = c;
            chat.PropertyChanged += OnChatChanged;
            chatList = peers.Chats.For(c.ChatKey);
            chatList.CollectionChanged += OnMessages;
            Messages.ItemsSource = chatList;
            ListView.IsVisible = false; ChatView.IsVisible = true; BackBtn.IsVisible = true;
            Status.IsVisible = false;
            UpdateChatHeader();
            Dispatcher.UIThread.Post(() => Scroller.ScrollToEnd(), DispatcherPriority.Background);
        }

        void OnChatChanged(object s, System.ComponentModel.PropertyChangedEventArgs e) => Dispatcher.UIThread.Post(UpdateChatHeader);
        void UpdateChatHeader()
        {
            if (chat == null) return;
            PanelTitle.Text = chat.Name;
            PanelSub.Text = string.IsNullOrEmpty(chat.Presence) ? chat.IdText : chat.Presence;
        }

        void OnMessages(object s, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == NotifyCollectionChangedAction.Add) Dispatcher.UIThread.Post(() => Scroller.ScrollToEnd(), DispatcherPriority.Background);
        }

        void Conv_Tapped(object sender, TappedEventArgs e)
        {
            if ((sender as Control)?.DataContext is IConversation c) { OpenChat(c); Activate(); Input.Focus(); }
        }

        void Back_Click(object sender, RoutedEventArgs e) => ShowList();

        void OpenWindow_Click(object sender, RoutedEventArgs e)
        {
            var c = chat;
            SetMode(Mode.Bar);
            if (c != null) ((App)Application.Current).OpenChat(c); else ((App)Application.Current).ShowMain();
        }

        void Pair_Click(object sender, RoutedEventArgs e)
        {
            SetMode(Mode.Bar);
            var app = (App)Application.Current;
            app.ShowMain();
            new PairWindow(peers, null).Show(app.Main);
        }

        void File_Tapped(object sender, TappedEventArgs e)
        {
            if ((sender as Control)?.DataContext is ChatMessage m && m.FilePath != null && File.Exists(m.FilePath)) Desktop.Open(m.FilePath);
        }

        // ------------------------------------------------------------------ gönderme

        void Input_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (e.KeyModifiers & KeyModifiers.Shift) == 0) { e.Handled = true; SendTyped(); }
        }

        void Send_Click(object sender, RoutedEventArgs e) => SendTyped();

        void SendTyped()
        {
            var t = Input.Text;
            if (chat == null || string.IsNullOrWhiteSpace(t)) return;
            Input.Text = "";
            _ = Send(chat, new List<SendItem> { new SendItem { Text = t.TrimEnd(), Chat = true } });
        }

        async Task<bool> Send(IConversation to, List<SendItem> items)
        {
            Status.IsVisible = false;
            try
            {
                var err = await peers.SendChatAsync(to, items);
                if (err == null) return true;
                if (mode == Mode.Panel && chat == to) { Status.Text = err; Status.IsVisible = true; }
                else Toast(to, err);
            }
            catch (Exception ex) { Toast(to, ex.Message); }
            return false;
        }

        // ------------------------------------------------------------------ sürükle-bırak

#pragma warning disable CS0618 // IDataObject (Avalonia 11)
        bool ChatAcceptsDrop => mode == Mode.Panel && chat is Peer;

        void OnDragEnter(object sender, DragEventArgs e)
        {
            dragLeaveTimer.Stop();
            if (!e.Data.Contains(DataFormats.Files)) return;
            if (ChatAcceptsDrop || mode == Mode.Drop) return;
            beforeDrop = mode;
            tiles.Clear();
            foreach (var p in peers.Peers.OrderByDescending(p => p.Online == true).ThenBy(p => p.Name)) tiles.Add(p);
            DropTitle.Text = tiles.Count == 0 ? "Önce bir bilgisayar eşleyin" : "Kime gönderilsin? Kişinin üstüne bırakın";
            SetMode(Mode.Drop);
        }

        Peer TileAt(DragEventArgs e)
        {
            var v = e.Source as Visual;
            while (v != null && !(v is Border b && b.Classes.Contains("tile"))) v = v.GetVisualParent();
            return (v as Control)?.DataContext as Peer;
        }

        void Highlight(Peer p)
        {
            foreach (var b in Tiles.GetVisualDescendants().OfType<Border>().Where(x => x.Classes.Contains("tile")))
                b.Classes.Set("hot", p != null && b.DataContext == p);
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            dragLeaveTimer.Stop();
            if (!e.Data.Contains(DataFormats.Files)) { e.DragEffects = DragDropEffects.None; return; }
            if (ChatAcceptsDrop) { e.DragEffects = DragDropEffects.Copy; return; }
            var p = TileAt(e);
            Highlight(p);
            e.DragEffects = p != null ? DragDropEffects.Copy : DragDropEffects.None;
        }

        async void OnDrop(object sender, DragEventArgs e)
        {
            dragLeaveTimer.Stop();
            var files = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(x => x != null).ToList() ?? new();
            IConversation to = ChatAcceptsDrop ? chat : TileAt(e);
            if (mode == Mode.Drop) SetMode(beforeDrop == Mode.Panel ? Mode.Panel : Mode.Bar);
            if (to == null || files.Count == 0) return;
            var items = new List<SendItem>();
            foreach (var f in files)
            {
                if (Directory.Exists(f))
                {
                    var zip = Path.Combine(Path.GetTempPath(), "rantix-" + Guid.NewGuid().ToString("n")[..8], Path.GetFileName(f.TrimEnd('/')) + ".zip");
                    Directory.CreateDirectory(Path.GetDirectoryName(zip));
                    try { await Task.Run(() => System.IO.Compression.ZipFile.CreateFromDirectory(f, zip)); }
                    catch (Exception ex) { Toast(to, "Klasör paketlenemedi: " + ex.Message); continue; }
                    items.Add(new SendItem { Path = zip, Name = Path.GetFileName(zip), Temp = true });
                }
                else if (File.Exists(f)) items.Add(new SendItem { Path = f, Name = Path.GetFileName(f) });
            }
            if (items.Count == 0) return;
            if (mode != Mode.Panel) Toast(to, $"{to.Name} kişisine gönderiliyor: " + (items.Count == 1 ? items[0].Name : $"{items.Count} dosya"));
            if (await Send(to, items) && mode != Mode.Panel) Toast(to, $"{to.Name} kişisine gönderildi ✓");
        }
#pragma warning restore CS0618
    }
}
