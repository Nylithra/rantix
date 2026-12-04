using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace Rantix
{
    /// <summary>Grup kurma (group == null) ya da bir grubu yönetme: üyeleri görme, üye ekleme (kurucu), ayrılma.</summary>
    public partial class GroupWindow : Window
    {
        public class Pick : INotifyPropertyChanged
        {
            bool picked;
            public Peer Peer { get; init; }
            public string Name => Peer.Name;
            public bool Picked { get => picked; set { picked = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picked))); } }
            public event PropertyChangedEventHandler PropertyChanged;
        }

        readonly PeerService peers;
        readonly Group group;
        List<Pick> picks;
        bool busy;

        public GroupWindow(PeerService peers, Group group)
        {
            this.peers = peers;
            this.group = group;
            InitializeComponent();
            Refresh();
            if (group != null)
            {
                group.PropertyChanged += OnGroupChanged;
                Closed += (s, e) => group.PropertyChanged -= OnGroupChanged;
            }
        }

        void OnGroupChanged(object s, PropertyChangedEventArgs e) => Dispatcher.BeginInvoke(Refresh);

        void Refresh()
        {
            var contacts = peers.Peers.Where(p => !p.Own).ToList();
            if (group == null)
            {
                Title = "rantix · Grup kur";
                picks = contacts.Select(p => new Pick { Peer = p }).ToList();
            }
            else
            {
                bool owner = peers.IsOwner(group);
                Title = "rantix · " + group.Name;
                Heading.Text = group.Name;
                NameBox.Text = group.Name;
                NameBox.IsReadOnly = true;
                MembersPanel.Visibility = Visibility.Visible;
                MemberList.ItemsSource = group.Members.Select(m => m.Name + (m.Id == group.Owner ? "  · kurucu" : "")).ToList();
                ChatBtn.Visibility = Visibility.Visible;
                LeaveBtn.Visibility = Visibility.Visible;
                picks = owner
                    ? contacts.Where(c => !group.Members.Any(m => m.AllIds.Any(c.Has))).Select(p => new Pick { Peer = p }).ToList()
                    : new List<Pick>();
                PickPanel.Visibility = owner ? Visibility.Visible : Visibility.Collapsed;
                PickTitle.Text = "Üye ekle";
                MainBtn.Content = "Üyeleri ekle";
                MainBtn.Visibility = owner ? Visibility.Visible : Visibility.Collapsed;
            }
            ContactList.ItemsSource = picks;
            NoContacts.Visibility = picks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (group != null && picks.Count == 0) NoContacts.Text = "Eklenebilecek başka eşli kişi yok.";
        }

        async void Main_Click(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            var chosen = picks.Where(p => p.Picked).Select(p => p.Peer).ToList();
            if (chosen.Count == 0) { Status.Text = "En az bir kişi seçin."; return; }
            busy = true;
            MainBtn.IsEnabled = false;
            Status.Text = group == null ? "Grup kuruluyor, davetler gönderiliyor…" : "Üyeler ekleniyor…";
            try
            {
                if (group == null)
                {
                    var name = NameBox.Text.Trim();
                    if (name.Length == 0) name = string.Join(", ", chosen.Select(c => c.Name).Take(3));
                    var (g, warn) = await peers.CreateGroupAsync(name, chosen);
                    if (warn != null) MessageBox.Show(this, warn, "rantix", MessageBoxButton.OK, MessageBoxImage.Warning);
                    ((App)Application.Current).OpenChat(g);
                    Close();
                    return;
                }
                var w = await peers.AddMembersAsync(group, chosen);
                Status.Text = w ?? "Eklendi ✓";
                Refresh();
            }
            catch (Exception ex) { Status.Text = ex.Message; }
            finally { busy = false; MainBtn.IsEnabled = true; }
        }

        void Chat_Click(object sender, RoutedEventArgs e)
        {
            if (group == null) return;
            ((App)Application.Current).OpenChat(group);
            Close();
        }

        async void Leave_Click(object sender, RoutedEventArgs e)
        {
            if (group == null) return;
            if (MessageBox.Show(this, $"\"{group.Name}\" grubundan ayrılınsın mı? Grup ve mesaj geçmişi bu hesabın bütün cihazlarından silinir.",
                                "rantix", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            await peers.LeaveGroupAsync(group);
            Close();
        }
    }
}
