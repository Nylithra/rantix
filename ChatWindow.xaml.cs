using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;

namespace Rantix
{
    /// <summary>null → Collapsed (önizlemesi olmayan mesajlarda resim alanını gizler).</summary>
    public class NullToCollapsed : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c) => v == null ? Visibility.Collapsed : Visibility.Visible;
        public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>Eşli bir bilgisayarla mesajlaşma. Metin yazılır; dosya/resim Ctrl+V, sürükle-bırak ya da ataşla gönderilir.</summary>
    public partial class ChatWindow : Window
    {
        readonly PeerService peers;
        public Peer Peer { get; }
        readonly SemaphoreSlim sendLock = new(1, 1);   // sıra korunsun

        public ChatWindow(PeerService peers, Peer peer)
        {
            this.peers = peers;
            Peer = peer;
            InitializeComponent();
            UpdateHeader();
            peer.PropertyChanged += OnPeerChanged;

            var list = peers.Chats.For(peer.Id);
            List.ItemsSource = list;
            list.CollectionChanged += OnListChanged;
            UpdateEmpty();

            CommandManager.AddPreviewExecutedHandler(Input, OnInputCommand);
            PreviewKeyDown += Window_PreviewKeyDown;
            Loaded += (s, e) => { ScrollToEnd(); Input.Focus(); };
            Closed += (s, e) =>
            {
                peer.PropertyChanged -= OnPeerChanged;
                list.CollectionChanged -= OnListChanged;
            };
        }

        void OnPeerChanged(object s, System.ComponentModel.PropertyChangedEventArgs e) => Dispatcher.BeginInvoke(UpdateHeader);

        void UpdateHeader()
        {
            PeerName.Text = Peer.Name;
            PeerId.Text = "PC ID " + Peer.IdText;
            Title = $"rantix · {Peer.Name}";
        }

        void OnListChanged(object s, NotifyCollectionChangedEventArgs e)
        {
            UpdateEmpty();
            if (e.Action == NotifyCollectionChangedAction.Add) ScrollToEnd();
        }

        void UpdateEmpty() => Empty.Visibility = List.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        void ScrollToEnd()
        {
            if (List.Items.Count > 0) Dispatcher.BeginInvoke(() => { if (List.Items.Count > 0) List.ScrollIntoView(List.Items[^1]); },
                                                             System.Windows.Threading.DispatcherPriority.Background);
        }

        void SetStatus(string s)
        {
            Status.Text = s ?? "";
            Status.Visibility = string.IsNullOrEmpty(s) ? Visibility.Collapsed : Visibility.Visible;
        }

        // ------------------------------------------------------------------ gönderme

        void Send_Click(object sender, RoutedEventArgs e) => SendTyped();

        void Input_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                SendTyped();
            }
        }

        void SendTyped()
        {
            var text = Input.Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            Input.Clear();
            _ = Send(new List<SendItem> { new SendItem { Text = text.TrimEnd(), Chat = true } });
        }

        /// <summary>Panoda/bırakılan veride dosya ya da resim var mı (düz metin hariç)?</summary>
        static bool HasFiles(IDataObject d) =>
            d != null && (d.GetDataPresent(DataFormats.FileDrop) || d.GetDataPresent(DataFormats.Bitmap) || d.GetDataPresent("FileGroupDescriptorW"));

        /// <summary>Yazma alanında Ctrl+V: dosya/resim varsa gönder, düz metinse normal yapıştır.</summary>
        void OnInputCommand(object sender, ExecutedRoutedEventArgs e)
        {
            if (e.Command != ApplicationCommands.Paste) return;
            IDataObject d;
            try { d = Clipboard.GetDataObject(); } catch { return; }
            if (!HasFiles(d)) return;
            e.Handled = true;
            SendData(d);
        }

        /// <summary>
        /// Ctrl+V (ya da Shift+Insert): panoda dosya/resim varsa gönderir. Düz metin yazma alanına yapıştırılır.
        /// (TextBox, panoda metin yokken Yapıştır komutunu hiç çalıştırmadığı için tuş düzeyinde yakalanır.)
        /// </summary>
        void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool paste = (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) ||
                         (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift);
            if (!paste) return;
            IDataObject d;
            try { d = Clipboard.GetDataObject(); } catch { return; }
            if (HasFiles(d)) { e.Handled = true; SendData(d); return; }
            if (Input.IsKeyboardFocusWithin) return;   // normal metin yapıştırma
            e.Handled = true;
            Input.Focus();
            Input.Paste();
        }

        void SendData(IDataObject d)
        {
            List<SendItem> items;
            try { items = DropExtractor.Extract(d); }
            catch (Exception ex) { SetStatus("Gönderilemedi: " + ex.Message); return; }
            // Bırakılan/yapıştırılan düz metin de sohbet mesajıdır
            foreach (var it in items.Where(i => i.IsText)) it.Chat = true;
            if (items.Count > 0) _ = Send(items);
        }

        void Attach_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = $"{Peer.Name} bilgisayarına gönder" };
            if (dlg.ShowDialog(this) != true) return;
            _ = Send(dlg.FileNames.Select(f => new SendItem { Path = f, Name = Path.GetFileName(f) }).ToList());
        }

        void Window_DragOver(object sender, DragEventArgs e)
        {
            if (Input.IsKeyboardFocusWithin && e.OriginalSource is DependencyObject o && IsInside(o, Input) && !HasFiles(e.Data)) return; // metni kutuya bırakma
            e.Effects = HasFiles(e.Data) || e.Data.GetDataPresent(DataFormats.UnicodeText) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Handled) return;
            e.Handled = true;
            SendData(e.Data);
            Activate();
        }

        static bool IsInside(DependencyObject o, DependencyObject parent)
        {
            for (; o != null; o = System.Windows.Media.VisualTreeHelper.GetParent(o) ?? LogicalTreeHelper.GetParent(o))
                if (o == parent) return true;
            return false;
        }

        async Task Send(List<SendItem> items)
        {
            // Önce sohbette "gönderiliyor" olarak göster
            var rows = items.Select(it => it.IsText
                ? new ChatMessage { Mine = true, Text = it.Text, Status = "gönderiliyor…" }
                : new ChatMessage
                {
                    Mine = true, FileName = it.Name, FilePath = it.Temp ? null : it.Path, Status = "sırada…",
                    Thumb = ChatMessage.IsImage(it.Path) ? ScreenshotWatcher.LoadFile(it.Path) : null
                }).ToList();
            foreach (var r in rows) peers.Chats.Add(Peer.Id, r);
            SetStatus(null);

            await sendLock.WaitAsync();
            try
            {
                foreach (var r in rows) r.Status = "gönderiliyor…";
                var prog = new Progress<(string name, double frac)>(x =>
                {
                    if (items.Count == 1 && !items[0].IsText) rows[0].Status = $"%{Math.Round(x.frac * 100)}";
                });
                await peers.SendAsync(Peer, items, prog, log: false);
                foreach (var r in rows) r.Status = "";
                peers.Chats.Touch(Peer.Id);
            }
            catch (Exception ex)
            {
                foreach (var r in rows) { r.Status = "gönderilemedi"; r.Failed = true; }
                SetStatus(ex.Message);
            }
            finally
            {
                sendLock.Release();
                foreach (var it in items.Where(i => i.Temp)) try { File.Delete(it.Path); } catch { }
            }
        }

        // ------------------------------------------------------------------ kopyalama / açma

        List<ChatMessage> Selected() =>
            List.SelectedItems.Cast<ChatMessage>().OrderBy(m => List.Items.IndexOf(m)).ToList();

        void Copy_Executed(object sender, ExecutedRoutedEventArgs e) => CopySelected();
        void CopyMenu_Click(object sender, RoutedEventArgs e) => CopySelected();

        void CopySelected()
        {
            var sel = Selected();
            if (sel.Count == 0) return;
            var texts = sel.Where(m => m.HasText).Select(m => m.Text).ToList();
            var files = sel.Where(m => m.FilePath != null && File.Exists(m.FilePath)).Select(m => m.FilePath).ToList();
            try
            {
                var data = new DataObject();
                if (texts.Count > 0) data.SetText(string.Join(Environment.NewLine, texts));
                else if (files.Count == 0) data.SetText(string.Join(Environment.NewLine, sel.Select(m => m.FileName)));
                if (files.Count > 0)
                {
                    var col = new System.Collections.Specialized.StringCollection();
                    col.AddRange(files.ToArray());
                    data.SetFileDropList(col);
                }
                Clipboard.SetDataObject(data, true);
                SetStatus(files.Count > 0 && texts.Count == 0 ? $"{files.Count} dosya kopyalandı — Gezgin'de Ctrl+V ile yapıştırabilirsiniz." : "Kopyalandı.");
            }
            catch (Exception ex) { SetStatus("Kopyalanamadı: " + ex.Message); }
        }

        void List_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (List.SelectedItem is ChatMessage m && m.FilePath != null) Open(m.FilePath);
        }

        void OpenMenu_Click(object sender, RoutedEventArgs e)
        {
            foreach (var m in Selected().Where(m => m.FilePath != null)) Open(m.FilePath);
        }

        void ShowInFolder_Click(object sender, RoutedEventArgs e)
        {
            var m = Selected().FirstOrDefault(x => x.FilePath != null && File.Exists(x.FilePath));
            if (m != null) try { Process.Start("explorer.exe", $"/select,\"{m.FilePath}\""); } catch { }
        }

        void Open(string path)
        {
            if (!File.Exists(path)) { SetStatus("Dosya artık yok: " + Path.GetFileName(path)); return; }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { SetStatus(ex.Message); }
        }

        void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, $"{Peer.Name} ile mesaj geçmişi bu bilgisayardan silinsin mi? (Alınan dosyalar silinmez.)",
                                "rantix", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                peers.Chats.Clear(Peer.Id);
        }
    }
}
