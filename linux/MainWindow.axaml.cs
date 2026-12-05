using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Rantix
{
    public static class Conv
    {
        public static readonly IValueConverter Align = new FuncValueConverter<bool, HorizontalAlignment>(m => m ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        public static readonly IValueConverter Bubble = new FuncValueConverter<bool, IBrush>(m => m ? MineBrush : OtherBrush);
        public static readonly IValueConverter Initial = new FuncValueConverter<string, string>(s => string.IsNullOrWhiteSpace(s) ? "?" : s.Trim()[..1].ToUpperInvariant());
        static readonly IBrush MineBrush = new SolidColorBrush(Color.Parse("#3B2F86"));
        static readonly IBrush OtherBrush = new SolidColorBrush(Color.Parse("#1B1E2C"));
    }

    public partial class MainWindow : Window
    {
        readonly PeerService peers;
        readonly ObservableCollection<IConversation> convs = new();
        IConversation current;
        ObservableCollection<ChatMessage> currentList;
        PairRequest request;
        bool quitting;

        public MainWindow() : this(App.Peers) { }

        public MainWindow(PeerService peers)
        {
            this.peers = peers;
            InitializeComponent();

            MyName.Text = peers.MyName + " · PC ID";
            MyId.Text = Settings.FormatId(peers.MyId);
            ConvList.ItemsSource = convs;
            RebuildConvs();
            peers.Peers.CollectionChanged += (s, e) => RebuildConvs();
            peers.Groups.CollectionChanged += (s, e) => RebuildConvs();

            peers.RelayChanged += UpdateRelay;
            UpdateRelay();
            peers.PairRequested += ShowRequest;
            peers.AdminPairRequested += id =>
            {
                Desktop.Notify("Yönetici paneli eşleme başlattı", Settings.FormatId(id) + " · karşı tarafın onayı bekleniyor");
                ShowPair(id);
            };
            peers.Error += msg => Dispatcher.UIThread.Post(() => SetStatus(msg));
            peers.Received += (p, path, text, chat) => Dispatcher.UIThread.Post(() =>
            {
                if (IsActive && current == p) return;
                Desktop.Notify(p.Name, text ?? (path != null ? "📎 " + Path.GetFileName(path) : "yeni ileti"));
            });
            peers.GroupMessage += (g, m) => Dispatcher.UIThread.Post(() =>
            {
                if (IsActive && current == g) return;
                Desktop.Notify(g.Name, (m.From != null ? m.From + ": " : "") + (m.Text ?? "📎 " + m.FileName));
            });
            peers.GroupJoined += (g, by) => Desktop.Notify($"{by} sizi bir gruba ekledi", g.Name);

            Input.AddHandler(KeyDownEvent, Input_KeyDown, RoutingStrategies.Tunnel);
            ChatArea.AddHandler(DragDrop.DragOverEvent, Chat_DragOver);
            ChatArea.AddHandler(DragDrop.DragLeaveEvent, (s, e) => DropHint.IsVisible = false);
            ChatArea.AddHandler(DragDrop.DropEvent, Chat_Drop);

            // "Ne yapıyor": 5 saniyede bir, arka planda (komut çalıştırır)
            var actTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            bool busy = false;
            actTimer.Tick += async (s, e) =>
            {
                if (busy || !Settings.Current.ShareActivity) return;
                busy = true;
                try { var a = await Task.Run(LinuxActivity.Detect); peers.SetActivity(a); }
                catch (Exception ex) { App.Log(ex); }
                finally { busy = false; }
            };
            actTimer.Start();

            // Kapatınca arka planda çalışmaya devam eder (mesaj ve dosya almak için); tamamen kapatmak için Ayarlar → Çıkış ya da sistem tepsisi
            Closing += (s, e) =>
            {
                if (quitting) return;
                e.Cancel = true;
                Hide();
                if (!Settings.Current.HideHintShown)
                {
                    Settings.Current.HideHintShown = true;
                    Settings.Save();
                    Desktop.Notify("rantix arka planda çalışıyor", "Mesaj ve dosya almaya devam eder. Açmak için rantix'i yeniden başlatın ya da tepsi simgesine tıklayın.");
                }
            };
        }

        public void ReallyClose() { quitting = true; Close(); }

        // ------------------------------------------------------------------ liste

        void RebuildConvs()
        {
            var sel = current;
            convs.Clear();
            foreach (var p in peers.Peers.OrderByDescending(p => p.Online == true).ThenBy(p => p.Name)) convs.Add(p);
            foreach (var g in peers.Groups.OrderBy(g => g.Name)) convs.Add(g);
            ListEmpty.IsVisible = convs.Count == 0;
            if (sel != null && convs.Contains(sel)) ConvList.SelectedItem = sel;
            else if (sel != null) Open(null);
        }

        void UpdateRelay()
        {
            Dispatcher.UIThread.Post(() =>
            {
                var c = peers.RelayConnected;
                RelayDot.Fill = new SolidColorBrush(Color.Parse(c == true ? "#22C55E" : c == false ? "#F59E0B" : "#4B5068"));
                RelayText.Text = c == true ? "Sunucuya bağlı" : c == false ? "Sunucuya bağlanıyor…" : "Yalnızca yerel ağ";
            });
        }

        void ConvList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ConvList.SelectedItem is IConversation c && c != current) Open(c);
        }

        void Open(IConversation c)
        {
            if (current != null) current.PropertyChanged -= OnConvChanged;
            if (currentList != null) currentList.CollectionChanged -= OnMessagesChanged;
            current = c;
            Welcome.IsVisible = c == null;
            Chat.IsVisible = c != null;
            SetStatus(null);
            if (c == null) { Messages.ItemsSource = null; currentList = null; return; }
            c.PropertyChanged += OnConvChanged;
            currentList = peers.Chats.For(c.ChatKey);
            currentList.CollectionChanged += OnMessagesChanged;
            Messages.ItemsSource = currentList;
            ChatEmpty.IsVisible = currentList.Count == 0;
            ManageGroupItem.IsVisible = c is Group g && peers.IsOwner(g);
            LeaveGroupItem.IsVisible = c is Group;
            AttachBtn.IsVisible = c is Peer;
            UpdateHeader();
            ScrollEnd();
            Input.Focus();
        }

        void OnConvChanged(object s, PropertyChangedEventArgs e) => Dispatcher.UIThread.Post(UpdateHeader);

        void UpdateHeader()
        {
            if (current == null) return;
            ChatName.Text = current.Name;
            ChatPresence.Text = current.IsGroup ? current.Presence
                : string.IsNullOrEmpty(current.Presence) ? "PC ID " + current.IdText : current.Presence + " · " + current.IdText;
            ChatDot.Fill = current.PresenceBrush?.Value;
            Title = "rantix · " + current.Name;
        }

        void OnMessagesChanged(object s, NotifyCollectionChangedEventArgs e)
        {
            ChatEmpty.IsVisible = currentList?.Count == 0;
            if (e.Action == NotifyCollectionChangedAction.Add) ScrollEnd();
        }

        void ScrollEnd() => Dispatcher.UIThread.Post(() => Scroller.ScrollToEnd(), DispatcherPriority.Background);

        void SetStatus(string s)
        {
            Status.Text = s ?? "";
            Status.IsVisible = !string.IsNullOrEmpty(s);
        }

        // ------------------------------------------------------------------ gönderme

        void Input_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (e.KeyModifiers & KeyModifiers.Shift) == 0)
            {
                e.Handled = true;
                SendTyped();
            }
        }

        void Send_Click(object sender, RoutedEventArgs e) => SendTyped();

        void SendTyped()
        {
            var text = Input.Text;
            if (current == null || string.IsNullOrWhiteSpace(text)) return;
            Input.Text = "";
            _ = Send(new List<SendItem> { new SendItem { Text = text.TrimEnd(), Chat = true } });
        }

        async Task Send(List<SendItem> items)
        {
            var to = current;
            if (to == null) return;
            SetStatus(null);
            try
            {
                var err = await peers.SendChatAsync(to, items);
                if (err != null && to == current) SetStatus(err);
            }
            catch (Exception ex) { SetStatus(ex.Message); }
        }

        async void Attach_Click(object sender, RoutedEventArgs e)
        {
            if (current is not Peer p) return;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = $"{p.Name} bilgisayarına gönder" });
            var items = files.Select(f => f.TryGetLocalPath()).Where(x => x != null)
                             .Select(f => new SendItem { Path = f, Name = Path.GetFileName(f) }).ToList();
            if (items.Count > 0) await Send(items);
        }

#pragma warning disable CS0618 // IDataObject (Avalonia 11)
        static List<string> DroppedFiles(DragEventArgs e) =>
            e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(x => x != null && (File.Exists(x) || Directory.Exists(x))).ToList() ?? new();

        void Chat_DragOver(object sender, DragEventArgs e)
        {
            bool files = e.Data.Contains(DataFormats.Files);
            if (current is Peer p && files)
            {
                e.DragEffects = DragDropEffects.Copy;
                DropText.Text = $"{p.Name} bilgisayarına gönder";
                DropHint.IsVisible = true;
            }
            else
            {
                e.DragEffects = DragDropEffects.None;
                if (files) { DropText.Text = current == null ? "Önce bir kişi seçin" : "Gruplara şimdilik yalnızca metin"; DropHint.IsVisible = true; }
            }
            e.Handled = true;
        }

        async void Chat_Drop(object sender, DragEventArgs e)
        {
            DropHint.IsVisible = false;
            if (current is not Peer) return;
            var files = DroppedFiles(e);
            var items = new List<SendItem>();
            foreach (var f in files)
            {
                if (Directory.Exists(f))
                {
                    // Klasör: zip'leyip gönder
                    var zip = Path.Combine(Path.GetTempPath(), "rantix-" + Guid.NewGuid().ToString("n")[..8], Path.GetFileName(f.TrimEnd('/')) + ".zip");
                    Directory.CreateDirectory(Path.GetDirectoryName(zip));
                    try { await Task.Run(() => System.IO.Compression.ZipFile.CreateFromDirectory(f, zip)); }
                    catch (Exception ex) { SetStatus("Klasör paketlenemedi: " + ex.Message); continue; }
                    items.Add(new SendItem { Path = zip, Name = Path.GetFileName(zip), Temp = true });
                }
                else items.Add(new SendItem { Path = f, Name = Path.GetFileName(f) });
            }
            if (items.Count > 0) await Send(items);
        }
#pragma warning restore CS0618

        // ------------------------------------------------------------------ dosyalar

        void File_Click(object sender, RoutedEventArgs e) => OpenFileOf((sender as Control)?.DataContext as ChatMessage);
        void File_Tapped(object sender, TappedEventArgs e) => OpenFileOf((sender as Control)?.DataContext as ChatMessage);

        void OpenFileOf(ChatMessage m)
        {
            if (m?.FilePath == null) return;
            if (!File.Exists(m.FilePath)) { SetStatus("Dosya artık yok: " + m.FileName); return; }
            Desktop.Open(m.FilePath);
        }

        void OpenFolder_Click(object sender, RoutedEventArgs e) => Desktop.Open(Settings.Current.ReceiveDir);

        async void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (current == null) return;
            if (await Dialogs.Confirm(this, $"{current.Name} ile mesaj geçmişi bu bilgisayardan silinsin mi? (Alınan dosyalar silinmez.)"))
                peers.Chats.Clear(current.ChatKey);
        }

        // ------------------------------------------------------------------ kişiler, gruplar, eşleme

        async void RemovePeer_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Control)?.DataContext is not Peer p) return;
            var msg = p.Own
                ? $"{p.Name} cihazlarınızdan kaldırılsın mı? (Yalnızca bu bilgisayardan kaldırılır; diğer cihazda da kaldırın.)"
                : $"{p.Name} ({p.IdText}) eşlemesi kaldırılsın mı?";
            if (await Dialogs.Confirm(this, msg)) peers.Remove(p);
        }

        void Pair_Click(object sender, RoutedEventArgs e) => ShowPair(null);

        void ShowPair(string id)
        {
            var w = new PairWindow(peers, id);
            w.Show(this);
        }

        void NewGroup_Click(object sender, RoutedEventArgs e) => new GroupWindow(peers, null).Show(this);

        void ManageGroup_Click(object sender, RoutedEventArgs e)
        {
            if (current is Group g) new GroupWindow(peers, g).Show(this);
        }

        async void LeaveGroup_Click(object sender, RoutedEventArgs e)
        {
            if (current is not Group g) return;
            if (await Dialogs.Confirm(this, $"“{g.Name}” grubundan ayrılınsın mı? Grup bu bilgisayardan silinir."))
                await peers.LeaveGroupAsync(g);
        }

        void Settings_Click(object sender, RoutedEventArgs e) => new SettingsWindow(peers, this).ShowDialog(this);

        async void CopyId_Click(object sender, RoutedEventArgs e)
        {
            try { await Clipboard.SetTextAsync(peers.MyId); RelayText.Text = "PC ID kopyalandı"; } catch { }
        }

        public void RefreshMe() => MyName.Text = peers.MyName + " · PC ID";

        // ------------------------------------------------------------------ gelen eşleme isteği

        void ShowRequest(PairRequest r)
        {
            request = r;
            RequestTitle.Text = r.Link
                ? $"{r.FromName} ({Settings.FormatId(r.FromId)}) bu bilgisayarı kendi cihazı olarak eklemek istiyor"
                : $"{r.FromName} ({Settings.FormatId(r.FromId)}) bu bilgisayarla eşleşmek istiyor";
            RequestNote.IsVisible = r.Link;
            RequestCode.Text = r.Code;
            RequestPanel.IsVisible = true;
            Desktop.Notify("Eşleme isteği", RequestTitle.Text + " · kod " + r.Code);
            ((App)Application.Current).ShowMain();
            r.Decision.Task.ContinueWith(_ => Dispatcher.UIThread.Post(() =>
            {
                if (request == r) { request = null; RequestPanel.IsVisible = false; }
            }));
        }

        void Accept_Click(object sender, RoutedEventArgs e) { request?.Accept(); RequestPanel.IsVisible = false; }
        void Reject_Click(object sender, RoutedEventArgs e) { request?.Reject(); RequestPanel.IsVisible = false; }
    }
}
