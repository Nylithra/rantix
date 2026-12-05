using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;

namespace Rantix
{
    public class ClipItem : INotifyPropertyChanged
    {
        bool pinned;
        public string Text { get; set; }
        public DateTime Time { get; set; }
        public bool Pinned
        {
            get => pinned;
            set { pinned = value; Raise(nameof(Pinned)); Raise(nameof(PinGlyph)); }
        }
        public string PinGlyph => Pinned ? "" : "";
        public string Preview
        {
            get
            {
                var t = Text.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
                return t.Length > 160 ? t[..160] + "…" : t;
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>Pano geçmişi. Diskte Windows hesabınıza bağlı DPAPI ile şifrelenir; parola yöneticisi kopyaları atlanır.</summary>
    public class ClipboardService
    {
        const int MaxUnpinned = 40;
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("rantix-clipboard");

        public ObservableCollection<ClipItem> Items { get; } = new();
        uint fmtExclude, fmtCanInclude, fmtIgnore;
        bool ignoreNext;
        DispatcherTimer saveTimer;
        string FilePath => Path.Combine(Settings.Dir, "clipboard.bin");

        public void Attach(IntPtr hwnd)
        {
            fmtExclude = Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
            fmtCanInclude = Native.RegisterClipboardFormat("CanIncludeInClipboardHistory");
            fmtIgnore = Native.RegisterClipboardFormat("Clipboard Viewer Ignore");
            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); Save(); };
            Load();
            Native.AddClipboardFormatListener(hwnd);
        }

        /// <summary>Bu bilgisayarda yeni bir metin kopyalandı (parola yöneticisi kopyaları ve rantix'in kendi yazdıkları hariç).</summary>
        public event Action<string> Copied;

        public void OnUpdate()
        {
            if (!Settings.Current.ClipboardEnabled && !Settings.Current.ClipboardSync) { ignoreNext = false; return; }
            if (ignoreNext) { ignoreNext = false; return; }
            if (Native.IsClipboardFormatAvailable(fmtExclude) || Native.IsClipboardFormatAvailable(fmtIgnore)) return;
            if (Native.IsClipboardFormatAvailable(fmtCanInclude))
            {
                try
                {
                    if (System.Windows.Clipboard.GetData("CanIncludeInClipboardHistory") is MemoryStream ms &&
                        ms.Length >= 4 && BitConverter.ToInt32(ms.ToArray(), 0) == 0) return;
                }
                catch { return; }
            }

            string text = null;
            for (int i = 0; i < 4 && text == null; i++)
            {
                try
                {
                    if (!System.Windows.Clipboard.ContainsText()) return;
                    text = System.Windows.Clipboard.GetText();
                }
                catch { Thread.Sleep(30); }
            }
            if (string.IsNullOrWhiteSpace(text)) return;
            if (text.Length > 20000) text = text[..20000];
            if (Settings.Current.ClipboardEnabled) Add(text);
            Copied?.Invoke(text);
        }

        /// <summary>Diğer cihazımdan gelen metni panoya yazar (geri gönderilmez) ve geçmişe ekler.</summary>
        public bool SetFromRemote(string text)
        {
            try
            {
                ignoreNext = true;
                System.Windows.Clipboard.SetText(text);
            }
            catch { ignoreNext = false; return false; }
            if (Settings.Current.ClipboardEnabled) Add(text);
            return true;
        }

        public static bool IsLink(string s) =>
            s != null && (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                          || s.StartsWith("www.", StringComparison.OrdinalIgnoreCase));

        int PinnedCount => Items.Count(x => x.Pinned);

        void Add(string text)
        {
            var existing = Items.FirstOrDefault(x => x.Text == text);
            if (existing != null)
            {
                if (existing.Pinned) return;
                Items.Remove(existing);
            }
            Items.Insert(PinnedCount, existing ?? new ClipItem { Text = text, Time = DateTime.Now });
            var unpinned = Items.Where(x => !x.Pinned).ToList();
            for (int i = MaxUnpinned; i < unpinned.Count; i++) Items.Remove(unpinned[i]);
            ScheduleSave();
        }

        public void CopyBack(ClipItem item)
        {
            try
            {
                ignoreNext = true;
                System.Windows.Clipboard.SetText(item.Text);
            }
            catch { ignoreNext = false; }
            if (!item.Pinned)
            {
                Items.Remove(item);
                Items.Insert(PinnedCount, item);
                ScheduleSave();
            }
        }

        public void TogglePin(ClipItem item)
        {
            item.Pinned = !item.Pinned;
            Items.Remove(item);
            Items.Insert(item.Pinned ? 0 : PinnedCount, item);
            ScheduleSave();
        }

        public void Remove(ClipItem item) { Items.Remove(item); ScheduleSave(); }

        public void ClearUnpinned()
        {
            foreach (var i in Items.Where(x => !x.Pinned).ToList()) Items.Remove(i);
            ScheduleSave();
        }

        void ScheduleSave() { saveTimer.Stop(); saveTimer.Start(); }

        class Dto { public string T { get; set; } public bool P { get; set; } public DateTime D { get; set; } }

        public void Save()
        {
            try
            {
                var list = Items.Select(x => new Dto { T = x.Text, P = x.Pinned, D = x.Time }).ToList();
                var raw = JsonSerializer.SerializeToUtf8Bytes(list);
                if (Settings.ReadOnly) return;
                File.WriteAllBytes(FilePath, ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser));
            }
            catch { }
        }

        void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var raw = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
                var list = JsonSerializer.Deserialize<List<Dto>>(raw);
                foreach (var d in list.OrderByDescending(x => x.P))
                    Items.Add(new ClipItem { Text = d.T, Pinned = d.P, Time = d.D });
            }
            catch { }
        }
    }
}
