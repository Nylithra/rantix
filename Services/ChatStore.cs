using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Threading;

namespace Rantix
{
    /// <summary>Sohbetteki bir satır: metin ya da dosya.</summary>
    public class ChatMessage : INotifyPropertyChanged
    {
        string status;
        public bool Mine { get; set; }
        public string Text { get; set; }
        public string FileName { get; set; }
        /// <summary>Diskteki yol (gelen dosyalar ve gönderilen gerçek dosyalar). Geçici dosyalarda null.</summary>
        public string FilePath { get; set; }
        public DateTime Time { get; set; } = DateTime.Now;

        /// <summary>"gönderiliyor…", "%40", "gönderilemedi" ya da boş.</summary>
        [JsonIgnore] public string Status { get => status; set { status = value; Raise(nameof(Status)); Raise(nameof(Footer)); } }
        bool failed;
        [JsonIgnore] public bool Failed { get => failed; set { failed = value; Raise(nameof(Failed)); } }
        [JsonIgnore] public bool IsFile => FileName != null;
        [JsonIgnore] public bool HasText => !string.IsNullOrEmpty(Text);
        [JsonIgnore] public string Footer => Time.ToString("HH:mm") + (string.IsNullOrEmpty(status) ? "" : " · " + status);

        ImageSource thumb; bool thumbTried;
        /// <summary>Resimse küçük önizleme (gönderilen geçici resimlerde bellekte tutulur).</summary>
        [JsonIgnore]
        public ImageSource Thumb
        {
            get
            {
                if (!thumbTried && thumb == null && FilePath != null && IsImage(FilePath) && File.Exists(FilePath))
                {
                    thumbTried = true;
                    thumb = ScreenshotWatcher.LoadFile(FilePath);
                }
                return thumb;
            }
            set { thumb = value; Raise(nameof(Thumb)); }
        }

        public static bool IsImage(string p) =>
            new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" }.Contains(Path.GetExtension(p ?? "").ToLowerInvariant());

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>Eşli bilgisayar başına sohbet geçmişi. Diskte DPAPI ile şifreli tutulur. Yalnızca UI iş parçacığından kullanılmalı.</summary>
    public class ChatStore
    {
        const int Keep = 300;
        static readonly byte[] Ent = Encoding.UTF8.GetBytes("rantix-chat");
        readonly Dictionary<string, ObservableCollection<ChatMessage>> map = new();
        readonly HashSet<string> dirty = new();
        readonly DispatcherTimer saveTimer;

        /// <summary>Yeni bir satır eklendi (bilgisayar kimliği, satır).</summary>
        public event Action<string, ChatMessage> Added;

        public ChatStore()
        {
            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); Flush(); };
        }

        static string Dir
        {
            get { var d = Path.Combine(Settings.Dir, "chats"); Directory.CreateDirectory(d); return d; }
        }

        static string FileFor(string id) => Path.Combine(Dir, id + ".dat");

        public ObservableCollection<ChatMessage> For(string peerId)
        {
            if (map.TryGetValue(peerId, out var list)) return list;
            list = new ObservableCollection<ChatMessage>();
            try
            {
                var f = FileFor(peerId);
                if (File.Exists(f))
                {
                    var json = ProtectedData.Unprotect(File.ReadAllBytes(f), Ent, DataProtectionScope.CurrentUser);
                    foreach (var m in JsonSerializer.Deserialize<List<ChatMessage>>(json) ?? new()) list.Add(m);
                }
            }
            catch { }
            map[peerId] = list;
            return list;
        }

        public ChatMessage Add(string peerId, ChatMessage m)
        {
            var list = For(peerId);
            list.Add(m);
            while (list.Count > Keep) list.RemoveAt(0);
            Touch(peerId);
            Added?.Invoke(peerId, m);
            return m;
        }

        public void Touch(string peerId) { dirty.Add(peerId); saveTimer.Stop(); saveTimer.Start(); }

        public void Clear(string peerId)
        {
            For(peerId).Clear();
            try { File.Delete(FileFor(peerId)); } catch { }
            dirty.Remove(peerId);
        }

        public void Flush()
        {
            foreach (var id in dirty.ToList())
            {
                try
                {
                    // Gönderilemeyenleri kaydetme
                    var keep = For(id).Where(m => !m.Failed).ToList();
                    var json = JsonSerializer.SerializeToUtf8Bytes(keep);
                    if (Settings.ReadOnly) continue;
                    File.WriteAllBytes(FileFor(id), ProtectedData.Protect(json, Ent, DataProtectionScope.CurrentUser));
                }
                catch { }
            }
            dirty.Clear();
        }
    }
}
