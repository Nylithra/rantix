using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace Rantix
{
    public partial class DevicesWindow : Window
    {
        readonly PeerService peers;
        PairRequest request;
        bool pairing;

        public DevicesWindow(PeerService peers)
        {
            this.peers = peers;
            InitializeComponent();
            Theme.ApplyTo(this);
            ShowMyId();
            IdPrivacy.Changed += ShowMyId;
            Closed += (s, e) => IdPrivacy.Changed -= ShowMyId;
            NameBox.Text = peers.MyName;
            ReceiveDir.Text = Settings.Current.ReceiveDir;
            PeerList.ItemsSource = new System.Windows.Data.ListCollectionView(peers.Peers) { Filter = o => !((Peer)o).Own };
            OwnList.ItemsSource = new System.Windows.Data.ListCollectionView(peers.Peers) { Filter = o => ((Peer)o).Own };
            GroupList.ItemsSource = peers.Groups;
            peers.Peers.CollectionChanged += OnListsChanged;
            peers.Groups.CollectionChanged += OnListsChanged;
            Closed += (s, e) => { peers.Peers.CollectionChanged -= OnListsChanged; peers.Groups.CollectionChanged -= OnListsChanged; };
            UpdateEmpty();
            peers.RelayChanged += UpdateRelay;
            Closed += (s, e) => peers.RelayChanged -= UpdateRelay;
            UpdateRelay();
        }

        void UpdateRelay()
        {
            var c = peers.RelayConnected;
            RelayStatus.Text = c == null ? "Aktarma sunucusu ayarlı değil: yalnızca aynı ağdaki bilgisayarlar."
                : c == true ? "● İnternete bağlı: farklı ağlardaki eşli bilgisayarlar da gönderebilir."
                : "○ Aktarma sunucusuna bağlanılamıyor; şimdilik yalnızca aynı ağ.";
            RelayStatus.Opacity = c == true ? 0.9 : 0.65;
        }

        void OnListsChanged(object s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => UpdateEmpty();

        void UpdateEmpty()
        {
            NoPeers.Visibility = peers.Peers.Any(p => !p.Own) ? Visibility.Collapsed : Visibility.Visible;
            NoGroups.Visibility = peers.Groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public void ShowRequest(PairRequest r)
        {
            request = r;
            RequestTitle.Text = r.Link
                ? $"{r.FromName} ({Settings.FormatId(r.FromId)}) bu bilgisayarı kendi cihazı olarak eklemek istiyor"
                : $"{r.FromName} ({Settings.FormatId(r.FromId)}) bu bilgisayarla eşleşmek istiyor";
            RequestNote.Visibility = r.Link ? Visibility.Visible : Visibility.Collapsed;
            RequestCode.Text = r.Code;
            RequestPanel.Visibility = Visibility.Visible;
            // Zaman aşımı ya da diğer taraf vazgeçerse paneli kapat
            r.Decision.Task.ContinueWith(_ => Dispatcher.BeginInvoke(() =>
            {
                if (request == r) { request = null; RequestPanel.Visibility = Visibility.Collapsed; }
            }));
        }

        void Accept_Click(object sender, RoutedEventArgs e)
        {
            request?.Accept();
            PairStatus.Text = $"{request?.FromName} eşlendi ✓";
        }

        void Reject_Click(object sender, RoutedEventArgs e) => request?.Reject();

        /// <summary>Yerel API'den: eşleme başlat.</summary>
        public void StartPair(string id)
        {
            PeerIdBox.Text = id ?? "";
            Pair_Click(this, new RoutedEventArgs());
        }

        /// <summary>Yerel API'den: bekleyen isteği yanıtla.</summary>
        public void Respond(bool accept)
        {
            if (accept) Accept_Click(this, new RoutedEventArgs()); else request?.Reject();
        }

        void NameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
            SaveNameBtn.IsEnabled = !string.IsNullOrWhiteSpace(NameBox.Text) && NameBox.Text.Trim() != peers.MyName;

        void NameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && SaveNameBtn.IsEnabled) SaveName_Click(sender, e);
        }

        void SaveName_Click(object sender, RoutedEventArgs e)
        {
            var name = NameBox.Text.Trim();
            if (name.Length == 0) return;
            Settings.Current.DeviceName = name;
            Settings.Save();
            NameBox.Text = name;
            SaveNameBtn.IsEnabled = false;
            NameChanged?.Invoke();
            PairStatus.Text = $"Ad kaydedildi: {name}. Eşli bilgisayarlar bir sonraki gönderimde yeni adı görür.";
        }

        /// <summary>Bilgisayar adı değişti (çentik başlığı güncellensin).</summary>
        public static event Action NameChanged;

        void Chat_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is IConversation c) ((App)Application.Current).OpenChat(c);
        }

        void NewGroup_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).ShowGroupEditor(null);

        void ManageGroup_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is Group g) ((App)Application.Current).ShowGroupEditor(g);
        }

        async void Resync_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not Peer p || !p.Own) return;
            LinkStatus.Text = $"{p.Name} ile eşitleniyor…";
            await peers.SyncAccountAsync(p, reply: false);
            LinkStatus.Text = $"{p.Name} ile eşitleme gönderildi.";
        }

        void LinkIdBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Link_Click(sender, e);
        }

        async void Link_Click(object sender, RoutedEventArgs e)
        {
            if (pairing) return;
            pairing = true;
            LinkBtn.IsEnabled = PairBtn.IsEnabled = false;
            LinkCode.Visibility = Visibility.Collapsed;
            try
            {
                var peer = await peers.PairAsync(LinkIdBox.Text,
                    code => Dispatcher.Invoke(() => { LinkCode.Text = code; LinkCode.Visibility = Visibility.Visible; }),
                    status => Dispatcher.Invoke(() => LinkStatus.Text = status), own: true);
                LinkStatus.Text = $"{peer.Name} cihazlarınıza eklendi ✓  Kişiler, gruplar ve sohbetler eşitlendi.";
                LinkIdBox.Text = "";
            }
            catch (Exception ex)
            {
                LinkStatus.Text = ex is OperationCanceledException ? "Zaman aşımı: onay gelmedi." : ex.Message;
            }
            finally
            {
                LinkCode.Visibility = Visibility.Collapsed;
                LinkBtn.IsEnabled = PairBtn.IsEnabled = true;
                pairing = false;
            }
        }

        void Announce_Click(object sender, RoutedEventArgs e) => peers.Save();

        /// <summary>PC ID varsayılan olarak gizli; göz düğmesi gösterir / gizler.</summary>
        void ShowMyId()
        {
            MyId.Text = Settings.ShownId(peers.MyId);
            EyeBtn.Content = IdPrivacy.Glyph;
            EyeBtn.ToolTip = IdPrivacy.Tip;
        }

        void Eye_Click(object sender, RoutedEventArgs e) => IdPrivacy.Toggle();

        void CopyId_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(peers.MyId); } catch { }
        }

        void PeerIdBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Pair_Click(sender, e);
        }

        async void Pair_Click(object sender, RoutedEventArgs e)
        {
            if (pairing) return;
            // Gizli asistan: 000817 → normal eşleme yerine asistan kişisini ekle ve sohbeti aç
            var digits = new string((PeerIdBox.Text ?? "").Where(char.IsDigit).ToArray());
            if (digits == "000817")
            {
                var a = peers.EnableAssistant();
                PeerIdBox.Text = "";
                ((App)Application.Current).OpenChat(a);
                return;
            }
            pairing = true;
            PairBtn.IsEnabled = LinkBtn.IsEnabled = false;
            PairCode.Visibility = Visibility.Collapsed;
            try
            {
                var peer = await peers.PairAsync(PeerIdBox.Text,
                    code => Dispatcher.Invoke(() => { PairCode.Text = code; PairCode.Visibility = Visibility.Visible; }),
                    status => Dispatcher.Invoke(() => PairStatus.Text = status));
                PairStatus.Text = $"{peer.Name} eşlendi ✓  Artık çentiğe bıraktıklarınızı ona gönderebilirsiniz.";
                PeerIdBox.Text = "";
            }
            catch (Exception ex)
            {
                PairStatus.Text = ex is OperationCanceledException ? "Zaman aşımı: onay gelmedi." : ex.Message;
            }
            finally
            {
                PairCode.Visibility = Visibility.Collapsed;
                PairBtn.IsEnabled = LinkBtn.IsEnabled = true;
                pairing = false;
            }
        }

        void RemovePeer_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is Peer p &&
                MessageBox.Show(this, p.Own
                        ? $"{p.Name} cihazlarınızdan kaldırılsın mı? (Yalnızca bu bilgisayardan kaldırılır; diğer cihazda da kaldırın.)"
                        : $"{p.Name} eşlemesi kaldırılsın mı?", "rantix", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                peers.Remove(p);
        }

        void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(Settings.Current.ReceiveDir) { UseShellExecute = true }); } catch { }
        }
    }
}
