using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Rantix
{
    /// <summary>
    /// Eşlenmiş bir kişi (bilgisayar) ya da kendi cihazlarımdan biri (Own).
    /// Bir kişinin birden çok cihazı olabilir: Id ilk eşlenen cihaz, Devices diğerleri; hepsi aynı ortak anahtarı kullanır.
    /// </summary>
    public class Peer : IConversation
    {
        string name, status = "";
        bool own;
        public string Id { get; set; }
        /// <summary>Bu kişinin diğer cihazları (aynı hesaba bağlı). Mesajlar hepsine gider.</summary>
        public List<string> Devices { get; set; } = new();
        /// <summary>Benim cihazım (aynı hesap): kişiler, gruplar ve sohbetler bununla eşitlenir.</summary>
        public bool Own { get => own; set { own = value; Raise(nameof(Own)); Raise(nameof(Badge)); Raise(nameof(Glyph)); } }
        /// <summary>Karşı tarafın protokol sürümü (4: posta kutusu, hesap ve grup desteği). 0: bilinmiyor.</summary>
        public int Ver { get; set; }
        /// <summary>Gizli asistan kişisi (000817 koduyla eklenir). Mesajlar relay'in /ai/chat
        /// ucuna gider (Groq / GPT-OSS-120B); uçtan uca şifreli DEĞİLDİR. Ağ eşitlemesine,
        /// cihaz tanıtımına ve durum paylaşımına dahil edilmez.</summary>
        public bool Ai { get; set; }

        [System.Text.Json.Serialization.JsonIgnore] public string ChatKey => Id;
        [System.Text.Json.Serialization.JsonIgnore] public bool IsGroup => false;
        [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<string> AllIds => new[] { Id }.Concat(Devices ?? new()).Distinct();
        [System.Text.Json.Serialization.JsonIgnore] public string Badge => Ai ? "Asistan" : own ? "Cihazım" : null;
        [System.Text.Json.Serialization.JsonIgnore] public string Glyph => Ai ? "\uE99A" : own ? "\uE7F8" : "\uE977";
        public bool Has(string deviceId) => Id == deviceId || (Devices?.Contains(deviceId) ?? false);
        public string Name { get => name; set { name = value; Raise(nameof(Name)); } }
        public string Key { get; set; }            // DPAPI ile korunan ortak anahtar (base64)
        public string LastIp { get; set; }
        public int LastPort { get; set; }
        public DateTime PairedAt { get; set; }
        bool announce;
        /// <summary>Bu bilgisayar açılınca (ya da uykudan uyanınca) bu bilgisayara haber ver.</summary>
        public bool AnnounceOnline { get => announce; set { announce = value; Raise(nameof(AnnounceOnline)); } }

        [System.Text.Json.Serialization.JsonIgnore] public string IdText => Settings.ShownId(Id);
        internal void RaiseIdText() => Raise(nameof(IdText));

        // ---- çevrimiçi durumu (aktarma sunucusundan; iki taraf da birbirini eşli tutuyorsa) ----
        bool? online;
        string state;
        DateTime? lastSeen;
        /// <summary>null: bilinmiyor (sunucuya bağlı değil ya da henüz yanıt yok).</summary>
        [System.Text.Json.Serialization.JsonIgnore] public bool? Online { get => online; set { online = value; RaisePresence(); } }
        [System.Text.Json.Serialization.JsonIgnore] public string State { get => state; set { state = value; RaisePresence(); } }
        /// <summary>En son çevrimiçi görüldüğü an.</summary>
        public DateTime? LastSeen { get => lastSeen; set { lastSeen = value; RaisePresence(); } }

        [System.Text.Json.Serialization.JsonIgnore]
        public string Presence =>
            online == true ? (state == "idle" ? "Boşta" : activity?.Text ?? "Çevrimiçi")
            : online == false ? "Çevrimdışı" + (lastSeen is DateTime d ? " · son görülme " + FormatSeen(d) : "")
            : lastSeen is DateTime d2 ? "son görülme " + FormatSeen(d2) : "";

        /// <summary>Durum noktasının rengi: yeşil / sarı / gri / (bilinmiyorsa) şeffaf.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public System.Windows.Media.Brush PresenceBrush =>
            online == true ? (state == "idle" ? IdleBrush : OnlineBrush) : online == false ? OfflineBrush : UnknownBrush;

        static readonly System.Windows.Media.Brush OnlineBrush = Frozen(0x22, 0xC5, 0x5E);
        static readonly System.Windows.Media.Brush IdleBrush = Frozen(0xF5, 0x9E, 0x0B);
        static readonly System.Windows.Media.Brush OfflineBrush = Frozen(0x6B, 0x72, 0x80);
        static readonly System.Windows.Media.Brush UnknownBrush = System.Windows.Media.Brushes.Transparent;
        static System.Windows.Media.Brush Frozen(byte r, byte g, byte b)
        {
            var br = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        static string FormatSeen(DateTime d)
        {
            var l = d.ToLocalTime();
            if (l.Date == DateTime.Today) return l.ToString("HH:mm");
            if (l.Date == DateTime.Today.AddDays(-1)) return "dün " + l.ToString("HH:mm");
            return l.ToString("dd.MM.yyyy HH:mm");
        }

        // Cihaz başına durum; kişinin durumu bunların birleşimidir (biri çevrimiçiyse çevrimiçi).
        readonly Dictionary<string, (bool on, string st, Activity act)> devState = new();
        Activity activity;

        /// <summary>Şu an ne yaptığı ("Babydoll dinliyor"); bilinmiyorsa ya da paylaşmıyorsa null.</summary>
        [System.Text.Json.Serialization.JsonIgnore] public Activity Activity => activity;

        /// <summary>Bir cihazın durumunu işler; kişinin görünen durumu değiştiyse true.</summary>
        internal void SetDeviceState(string deviceId, bool? on, string st, Activity act = null)
        {
            if (on == null) devState.Remove(deviceId); else devState[deviceId] = (on.Value, st, on.Value ? act : null);
            bool? agg = devState.Count == 0 ? null : devState.Values.Any(v => v.on);
            string aggSt = agg == true ? (devState.Values.Any(v => v.on && v.st != "idle") ? "active" : "idle") : null;
            state = aggSt;
            // Etkin bir cihazın etkinliği öncelikli (ör. masaüstünde oyun, laptop boşta)
            activity = devState.Values.Where(v => v.on && v.act != null).OrderBy(v => v.st == "idle" ? 1 : 0).Select(v => v.act).FirstOrDefault();
            Online = agg;
        }

        internal void ClearDeviceStates() { devState.Clear(); state = null; activity = null; Online = null; }

        void RaisePresence() { Raise(nameof(Online)); Raise(nameof(State)); Raise(nameof(LastSeen)); Raise(nameof(Activity)); Raise(nameof(Presence)); Raise(nameof(PresenceBrush)); }
        [System.Text.Json.Serialization.JsonIgnore] public string Status { get => status; set { status = value; Raise(nameof(Status)); } }

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

        internal byte[] RawKey() => ProtectedData.Unprotect(Convert.FromBase64String(Key), Ent, DataProtectionScope.CurrentUser);
        internal static string Protect(byte[] k) => Convert.ToBase64String(ProtectedData.Protect(k, Ent, DataProtectionScope.CurrentUser));
        internal static byte[] Unprotect(string b64) => ProtectedData.Unprotect(Convert.FromBase64String(b64), Ent, DataProtectionScope.CurrentUser);
        static readonly byte[] Ent = Encoding.UTF8.GetBytes("rantix-peer");
    }

    /// <summary>Karşı bilgisayar çevrimiçi değil ya da bu bilgisayarı tanımıyor.</summary>
    public class PeerUnavailableException : InvalidOperationException
    {
        public PeerUnavailableException(string m) : base(m) { }
    }

    public class SendItem
    {
        public bool IsText => Text != null && Online == null && Sig == null;
        /// <summary>Mesaj kimliği (yoksa gönderilirken üretilir).</summary>
        public string Mid { get; set; }
        /// <summary>Veri yerine yapılandırılmış sinyal (cihaz listesi, eşitleme, grup daveti…). Yalnızca v4+ anlar.</summary>
        public JsonObject Sig { get; set; }
        public string Text { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public bool Temp { get; set; }
        /// <summary>Sohbet penceresinden yazılan metin (panoya kopyalanmaz, sohbette görünür).</summary>
        public bool Chat { get; set; }
        /// <summary>Veri yerine sinyal: "boot" / "resume" (bu bilgisayar açıldı).</summary>
        public string Online { get; set; }
        public bool IsSignal => Online != null || Sig != null;
    }

    /// <summary>Karşı taraftan gelen eşleme isteği; kullanıcı kodu karşılaştırıp karar verir.</summary>
    public class PairRequest
    {
        public string FromId { get; init; }
        public string FromName { get; init; }
        public string Code { get; init; }
        /// <summary>Karşı taraf bu bilgisayarı kendi cihazı olarak (aynı hesap) eklemek istiyor.</summary>
        public bool Link { get; init; }
        internal TaskCompletionSource<bool> Decision { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Accept() => Decision.TrySetResult(true);
        public void Reject() => Decision.TrySetResult(false);
    }

    /// <summary>
    /// Aynı yerel ağdaki rantix bilgisayarları arasında eşleme ve gönderim.
    ///  • Keşif: UDP yayını ("bu kimlik kimde?")
    ///  • Eşleme: ECDH P-256 + iki ekranda aynı 6 haneli doğrulama kodu + karşı tarafta onay
    ///  • Aktarım: TCP, oturum anahtarı = HMAC(ortak anahtar, rastgele tuz), AES-GCM çerçeveleri
    /// </summary>
    public partial class PeerService
    {
        /// <summary>Protokol sürümü: 4 = posta kutusu, kendi cihazlarım (hesap) ve gruplar.</summary>
        public const int ProtoVersion = 4;
        static readonly System.Text.RegularExpressions.Regex IdRx = new(@"^\d{9}$");
        public static bool ValidId(string id) => id != null && IdRx.IsMatch(id);

        const int MaxFrame = 4 * 1024 * 1024;
        const int Chunk = 512 * 1024;
        static readonly byte[] PairLabel = Encoding.UTF8.GetBytes("rantix-pair-v1");

        public ObservableCollection<Peer> Peers { get; } = new();
        public event Action<PairRequest> PairRequested;
        /// <summary>(gönderen, öğe yolu ya da null, metin ya da null, sohbet mesajı mı)</summary>
        public event Action<Peer, string, string, bool> Received;
        /// <summary>Eşli bir bilgisayar açıldığını bildirdi (bilgisayar, "boot" | "resume").</summary>
        public event Action<Peer, string> PeerOnline;
        /// <summary>Sohbet geçmişi (gönderilen ve gelen her şey).</summary>
        public ChatStore Chats { get; } = new();
        public event Action<string> Error;
        /// <summary>Aktarma sunucusu bağlantısı değişti.</summary>
        public event Action RelayChanged;
        /// <summary>Yönetici panelinden bu bilgisayar için bir kişi eşlemesi başlatıldı (yalnızca kişi; asla "kendi cihazım" değil).</summary>
        public event Action<string> AdminPairRequested;
        /// <summary>Yönetici panelinden verilen eşleme kendiliğinden tamamlandı.</summary>
        public event Action<Peer> AdminPaired;
        /// <summary>Yönetici eşlemesi: kimlik → (jeton, son geçerlilik). Bu jetonla gelen istek sorulmadan kabul edilir.</summary>
        readonly Dictionary<string, (string Tok, DateTime Until)> adminExpect = new();
        bool adminPairing;

        RelayClient relay;
        /// <summary>null: sunucu ayarlı değil; aksi halde bağlı olup olmadığı.</summary>
        public bool? RelayConnected => relay == null ? null : relay.Connected;
        public string RelayHost => relay?.Host;

        public string MyId => Settings.Current.DeviceId;
        public string MyName => Settings.Current.DeviceName;
        public bool Listening { get; private set; }

        Dispatcher ui;
        TcpListener tcp;
        UdpClient udp;
        PairRequest pendingIncoming;
        string PeersFile => Path.Combine(Settings.Dir, "peers.json");

        // ================================================================ başlatma

        public void Start(Dispatcher d)
        {
            ui = d;
            IdPrivacy.Changed += () => { foreach (var p in Peers) p.RaiseIdText(); };
            Load();
            LoadGroups();
            try
            {
                tcp = new TcpListener(IPAddress.Any, Settings.Current.TransferPort);
                tcp.Start();
                Listening = true;
                _ = AcceptLoop();
            }
            catch (Exception ex) { Error?.Invoke($"Aktarım portu ({Settings.Current.TransferPort}) açılamadı: {ex.Message}"); }

            try
            {
                udp = new UdpClient { ExclusiveAddressUse = false, EnableBroadcast = true };
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, Settings.Current.DiscoveryPort));
                _ = DiscoveryLoop();
            }
            catch (Exception ex) { Error?.Invoke($"Keşif portu açılamadı: {ex.Message}"); }

            var url = Settings.Current.EffectiveRelay;
            if (!string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    relay = new RelayClient(url, MyId, Settings.Current.RelaySecret);
                    relay.Incoming += s => HandleStream(s, null);
                    relay.StatusChanged += () => ui.BeginInvoke(() =>
                    {
                        if (relay.Connected != true) MarkPresenceUnknown();
                        RelayChanged?.Invoke();
                    });
                    relay.Presence += (id, on, st, act) => ui.BeginInvoke(() => OnPresence(id, on, st, act));
                    relay.Mail += (from, q, ts, data) => ui.BeginInvoke(() => OnMail(from, q, ts, data));
                    relay.AdminPair += (id, tok) => ui.BeginInvoke(() =>
                    {
                        if (!ValidId(id) || id == MyId) return;
                        if (Peers.Any(p => p.Has(id))) { if (tok != null) relay.AdminPairDone(id, true, null); return; }
                        if (tok == null) AdminPairRequested?.Invoke(id);
                        else _ = AdminPairAsync(id, tok);
                    });
                    relay.AdminExpect += (id, tok) => ui.BeginInvoke(() =>
                    {
                        if (ValidId(id) && id != MyId && tok?.Length is > 16 and < 100)
                            adminExpect[id] = (tok, DateTime.UtcNow.AddMinutes(3));
                    });
                    UpdatePresenceSharing();
                    relay.Start();
                }
                catch (Exception ex) { relay = null; Error?.Invoke("Aktarma sunucusu adresi geçersiz: " + ex.Message); }
            }

            // Bilgisayar yeni açıldıysa (rantix Windows ile başladıysa) eşlilere haber ver; uykudan uyanınca da.
            bool booted = Environment.TickCount64 < TimeSpan.FromMinutes(15).TotalMilliseconds
                          || Environment.GetEnvironmentVariable("RANTIX_ANNOUNCE") == "1";
            if (booted) _ = AnnounceAsync("boot");
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerMode;
        }

        void OnPowerMode(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Resume) _ = AnnounceAsync("resume");
        }

        int announceSeq;

        /// <summary>"Açılınca haber ver" seçili bilgisayarlara bu bilgisayarın açıldığını bildirir. Ağ geç gelebilir: birkaç kez dener.</summary>
        public async Task AnnounceAsync(string reason)
        {
            int seq = ++announceSeq;
            var targets = OnUi(() => Peers.Where(p => p.AnnounceOnline).ToList());
            if (targets.Count == 0) return;
            // İnternet/sunucu bağlantısının kurulmasını bekle (en fazla ~60 sn)
            for (int i = 0; i < 60 && relay != null && relay.Connected != true; i++) await Task.Delay(1000);
            if (relay == null) await Task.Delay(5000);

            var pending = targets;
            for (int attempt = 0; attempt < 4 && pending.Count > 0 && seq == announceSeq; attempt++)
            {
                if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(30));
                var failed = new List<Peer>();
                foreach (var p in pending)
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                        await SendAsync(p, new[] { new SendItem { Online = reason } }, null, cts.Token, log: false);
                    }
                    catch (InvalidOperationException) { }      // karşı taraf kapalı / tanımıyor: tekrar deneme
                    catch { failed.Add(p); }
                }
                pending = failed;
            }
        }

        // ================================================================ çevrimiçi durumu

        System.Windows.Threading.DispatcherTimer idleTimer;
        bool idle;

        /// <summary>Durumu izlenecek eşli listesini sunucuya gönderir. Ayar kapalıysa boş liste: kimse beni, ben de kimseyi görmem.</summary>
        public void UpdatePresenceSharing()
        {
            if (relay == null) return;
            bool share = Settings.Current.ShareOnlineStatus;
            relay.SetWatch(share ? Peers.Where(p => !p.Ai).SelectMany(p => p.AllIds).Distinct().ToList() : new List<string>());
            relay.SetAllow(Peers.Where(p => !p.Ai).SelectMany(p => p.AllIds).Concat(Groups.SelectMany(g => g.AllDeviceIds)).Where(x => x != MyId).Distinct().ToList());
            if (!share) MarkPresenceUnknown();
            PublishActivity(force: true);
            if (idleTimer == null)
            {
                Peers.CollectionChanged += (s, e) => UpdatePresenceSharing();
                Groups.CollectionChanged += (s, e) => UpdatePresenceSharing();
                idleTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, ui)
                { Interval = TimeSpan.FromSeconds(15) };
                idleTimer.Tick += (s, e) => CheckIdle();
                idleTimer.Start();
            }
        }

        /// <summary>5 dakikadır klavye/fare kullanılmadıysa "boşta".</summary>
        void CheckIdle()
        {
            bool now = IdleTime() > TimeSpan.FromMinutes(5);
            if (now == idle) return;
            idle = now;
            relay?.SetState(idle);
            PublishActivity();
        }

        // ================================================================ etkinlik ("… dinliyor")

        Activity myActivity;
        string sentActivity = "";

        /// <summary>Bu bilgisayarın etkinliği (çentik birkaç saniyede bir bildirir). Değiştiyse eşlilere gönderilir.</summary>
        public void SetActivity(Activity a)
        {
            myActivity = a;
            PublishActivity();
        }

        /// <summary>Ayar değişince: etkinliği hemen yeniden gönder (kapatıldıysa sil).</summary>
        public void RefreshActivity() => PublishActivity(force: true);

        /// <summary>
        /// Etkinliği her eşli cihaza o kişiyle paylaşılan anahtarla ayrı ayrı şifreleyip sunucuya bırakır.
        /// Sunucu yalnızca şifreli parçaları taşır; durum paylaşımı ya da etkinlik ayarı kapalıysa, ya da boştaysak boş gider.
        /// </summary>
        void PublishActivity(bool force = false)
        {
            if (relay == null) return;
            var a = Settings.Current.ShareOnlineStatus && Settings.Current.ShareActivity && !idle ? myActivity : null;
            var sig = a == null ? "" : a.ToJson().ToJsonString();
            if (!force && sig == sentActivity) return;
            sentActivity = sig;
            var blobs = new Dictionary<string, string>();
            if (a != null)
            {
                var payload = a.ToJson();
                foreach (var p in Peers)
                {
                    byte[] key;
                    try { key = p.RawKey(); } catch { continue; }
                    foreach (var dev in p.AllIds)
                        if (dev != MyId && blobs.Count < 250) blobs[dev] = Envelope.Seal(key, "a", null, (JsonObject)payload.DeepClone());
                }
            }
            relay.SetActivity(blobs);
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        static TimeSpan IdleTime()
        {
#if LINUX
            return LinuxIdle.Get();
#endif
            var li = new LASTINPUTINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref li)) return TimeSpan.Zero;
            return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.dwTime));
        }

        void OnPresence(string id, bool on, string st, string act)
        {
            var p = Peers.FirstOrDefault(x => x.Has(id));
            if (p == null || !Settings.Current.ShareOnlineStatus) return;
            bool wasOnline = p.Online == true;
            Activity a = null;
            if (on && act != null)
                try { a = Activity.FromJson(Envelope.Open(p.RawKey(), act)); } catch { }
            p.SetDeviceState(id, on, on ? st : null, a);
            on = p.Online == true;
            if (on) p.LastSeen = DateTime.UtcNow;
            else if (wasOnline) { p.LastSeen = DateTime.UtcNow; Save(); }
        }

        void MarkPresenceUnknown()
        {
            bool changed = false;
            foreach (var p in Peers)
            {
                if (p.Online == true) { p.LastSeen = DateTime.UtcNow; changed = true; }
                p.ClearDeviceStates();
            }
            if (changed) Save();
        }

        public void Stop()
        {
            try { tcp?.Stop(); } catch { }
            try { udp?.Close(); } catch { }
            relay?.Stop();
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerMode;
            try { OnUi(() => Chats.Flush()); } catch { }
        }

        void Load()
        {
            try
            {
                if (File.Exists(PeersFile))
                    foreach (var p in JsonSerializer.Deserialize<List<Peer>>(File.ReadAllText(PeersFile)) ?? new())
                        Peers.Add(p);
            }
            catch { }
        }

        public void Save()
        {
            if (Settings.ReadOnly) return;
            try { File.WriteAllText(PeersFile, JsonSerializer.Serialize(Peers.ToList(), new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }

        public void Remove(Peer p) { Peers.Remove(p); Save(); if (p.Own) AccountChanged?.Invoke(); }

        public Peer Find(string idOrName)
        {
            var digits = new string((idOrName ?? "").Where(char.IsDigit).ToArray());
            return Peers.FirstOrDefault(p => p.Id == digits)
                ?? Peers.FirstOrDefault(p => p.Has(digits))
                ?? Peers.FirstOrDefault(p => string.Equals(p.Name, idOrName, StringComparison.OrdinalIgnoreCase));
        }

        T OnUi<T>(Func<T> f) => ui.CheckAccess() ? f() : ui.Invoke(f);
        void OnUi(Action a) { if (ui.CheckAccess()) a(); else ui.Invoke(a); }

        // ================================================================ keşif (UDP)

        async Task DiscoveryLoop()
        {
            while (true)
            {
                UdpReceiveResult r;
                try { r = await udp.ReceiveAsync(); }
                catch (ObjectDisposedException) { return; }
                catch { continue; }
                try
                {
                    var j = JsonNode.Parse(r.Buffer);
                    if ((string)j?["t"] == "where" && (string)j["id"] == MyId)
                    {
                        var reply = Encoding.UTF8.GetBytes(new JsonObject
                        {
                            ["t"] = "here", ["id"] = MyId, ["name"] = MyName, ["port"] = Settings.Current.TransferPort
                        }.ToJsonString());
                        await udp.SendAsync(reply, reply.Length, r.RemoteEndPoint);
                    }
                }
                catch { }
            }
        }

        static IEnumerable<IPAddress> BroadcastAddresses()
        {
            yield return IPAddress.Broadcast;
            yield return IPAddress.Loopback;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    var ip = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    var b = new byte[4];
                    for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~mask[i]);
                    yield return new IPAddress(b);
                }
            }
        }

        /// <summary>Kimliği verilen bilgisayarı yerel ağda bulur.</summary>
        async Task<(IPEndPoint ep, string name)> Locate(string id, Peer known, CancellationToken ct, int attempts = 3)
        {
            // Önce bilinen adresi dene
            if (known?.LastIp != null && IPAddress.TryParse(known.LastIp, out var lip))
            {
                var ep = new IPEndPoint(lip, known.LastPort);
                if (await CanConnect(ep, 700)) return (ep, known.Name);
            }

            using var c = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
            var q = Encoding.UTF8.GetBytes(new JsonObject { ["t"] = "where", ["id"] = id }.ToJsonString());
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                foreach (var a in BroadcastAddresses().Distinct())
                {
                    try { await c.SendAsync(q, q.Length, new IPEndPoint(a, Settings.Current.DiscoveryPort)); } catch { }
                }
                var until = DateTime.UtcNow.AddMilliseconds(900);
                while (DateTime.UtcNow < until)
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(until - DateTime.UtcNow);
                    try
                    {
                        var r = await c.ReceiveAsync(cts.Token);
                        var j = JsonNode.Parse(r.Buffer);
                        if ((string)j?["t"] == "here" && (string)j["id"] == id)
                            return (new IPEndPoint(r.RemoteEndPoint.Address, (int)j["port"]), (string)j["name"]);
                    }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; break; }
                    catch { }
                }
            }
            return (null, null);
        }

        static async Task<bool> CanConnect(IPEndPoint ep, int ms)
        {
            try
            {
                using var c = new TcpClient();
                using var cts = new CancellationTokenSource(ms);
                await c.ConnectAsync(ep, cts.Token);
                return true;
            }
            catch { return false; }
        }

        static async Task<TcpClient> Connect(IPEndPoint ep, CancellationToken ct)
        {
            var c = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(4000);
            try { await c.ConnectAsync(ep, cts.Token); return c; }
            catch { c.Dispose(); throw new IOException("Bağlantı kurulamadı."); }
        }

        /// <summary>Açık bir bağlantı: aynı ağdan (TCP) ya da sunucu üzerinden.</summary>
        sealed class Link : IAsyncDisposable
        {
            public Stream S;
            public IPEndPoint Ep;       // yalnızca yerel ağda
            public string Name;         // yerel ağ keşfinden
            public TcpClient Tcp;
            public bool ViaRelay => Tcp == null;
            public async ValueTask DisposeAsync()
            {
                if (Tcp != null) Tcp.Dispose();
                else if (S != null) await S.DisposeAsync();
            }
        }

        /// <summary>Önce yerel ağda arar, bulamazsa aktarma sunucusunu dener. Bulunamazsa null.</summary>
        async Task<Link> Open(string id, Peer known, Action<string> onStatus, CancellationToken ct)
        {
            bool relayUp = relay?.Connected == true;
            // RANTIX_NO_LAN=1: yalnızca sunucu yolunu denemek için (test)
            var (ep, name) = Environment.GetEnvironmentVariable("RANTIX_NO_LAN") == "1"
                ? (null, null) : await Locate(id, known, ct, relayUp ? 1 : 3);
            if (ep != null)
            {
                onStatus?.Invoke($"{name ?? id} yerel ağda bulundu, bağlanılıyor…");
                var c = await Connect(ep, ct);
                return new Link { S = c.GetStream(), Ep = ep, Name = name, Tcp = c };
            }
            if (relay == null) return null;
            if (!relayUp) throw new IOException("Aynı ağda bulunamadı ve aktarma sunucusuna bağlı değilsiniz (internet bağlantısını kontrol edin).");
            onStatus?.Invoke("İnternet üzerinden bağlanılıyor…");
            try { return new Link { S = await relay.DialAsync(id, ct) }; }
            catch (PeerOfflineException) { return null; }
        }

        // ================================================================ çerçeveler

        static async Task WriteFrame(Stream s, byte[] data, CancellationToken ct)
        {
            var b = new byte[data.Length + 4];
            BitConverter.TryWriteBytes(b, data.Length);
            data.CopyTo(b, 4);
            await s.WriteAsync(b, ct);
            await s.FlushAsync(ct);
        }

        static async Task<byte[]> ReadFrame(Stream s, CancellationToken ct)
        {
            var lb = new byte[4];
            await s.ReadExactlyAsync(lb, ct);
            int n = BitConverter.ToInt32(lb);
            if (n < 0 || n > MaxFrame) throw new IOException("Geçersiz çerçeve.");
            var b = new byte[n];
            await s.ReadExactlyAsync(b, ct);
            return b;
        }

        static Task WriteJson(Stream s, JsonObject j, CancellationToken ct) => WriteFrame(s, Encoding.UTF8.GetBytes(j.ToJsonString()), ct);
        static async Task<JsonNode> ReadJson(Stream s, CancellationToken ct) => JsonNode.Parse(await ReadFrame(s, ct));

        /// <summary>AES-GCM şifreli kanal. Her yönün kendi sayaç tabanlı nonce'u var; tekrar/yeniden sıralama tespit edilir.</summary>
        sealed class SecureChannel : IDisposable
        {
            readonly AesGcm aes;
            readonly byte dirSend, dirRecv;
            ulong sendCtr, recvCtr;
            readonly Stream s;

            public SecureChannel(Stream s, byte[] key, byte[] salt, bool initiator)
            {
                this.s = s;
                aes = new AesGcm(HMACSHA256.HashData(key, salt), 16);
                dirSend = initiator ? (byte)1 : (byte)2;
                dirRecv = initiator ? (byte)2 : (byte)1;
            }

            static byte[] Nonce(byte dir, ulong c)
            {
                var n = new byte[12];
                n[0] = dir;
                BitConverter.GetBytes(c).CopyTo(n, 4);
                return n;
            }

            public async Task Send(byte kind, ReadOnlyMemory<byte> payload, CancellationToken ct)
            {
                var plain = new byte[payload.Length + 1];
                plain[0] = kind;
                payload.CopyTo(plain.AsMemory(1));
                var buf = new byte[plain.Length + 16];
                aes.Encrypt(Nonce(dirSend, sendCtr++), plain, buf.AsSpan(0, plain.Length), buf.AsSpan(plain.Length));
                await WriteFrame(s, buf, ct);
            }

            public Task SendJson(JsonObject j, CancellationToken ct) => Send(0, Encoding.UTF8.GetBytes(j.ToJsonString()), ct);

            public async Task<(byte kind, byte[] data)> Recv(CancellationToken ct)
            {
                var buf = await ReadFrame(s, ct);
                if (buf.Length < 17) throw new IOException("Geçersiz çerçeve.");
                var plain = new byte[buf.Length - 16];
                try { aes.Decrypt(Nonce(dirRecv, recvCtr++), buf.AsSpan(0, plain.Length), buf.AsSpan(plain.Length), plain); }
                catch (CryptographicException) { throw new IOException("Şifre doğrulanamadı (anahtarlar eşleşmiyor)."); }
                return (plain[0], plain[1..]);
            }

            public async Task<JsonNode> RecvJson(CancellationToken ct)
            {
                var (k, d) = await Recv(ct);
                if (k != 0) throw new IOException("Beklenmeyen veri.");
                return JsonNode.Parse(d);
            }

            public void Dispose() => aes.Dispose();
        }

        static CancellationToken Timeout(int seconds) => new CancellationTokenSource(TimeSpan.FromSeconds(seconds)).Token;

        // ================================================================ eşleme

        static string CodeFrom(byte[] transcript)
        {
            uint v = BitConverter.ToUInt32(transcript, 0) % 1_000_000;
            var s = v.ToString("D6");
            return s[..3] + " " + s[3..];
        }

        static byte[] Transcript(byte[] pubInit, byte[] pubResp) => SHA256.HashData(pubInit.Concat(pubResp).ToArray());

        static byte[] DeriveKey(ECDiffieHellman mine, byte[] otherPub, byte[] transcript)
        {
            using var other = ECDiffieHellman.Create();
            other.ImportSubjectPublicKeyInfo(otherPub, out _);
            return mine.DeriveKeyFromHash(other.PublicKey, HashAlgorithmName.SHA256, PairLabel, transcript);
        }

        /// <summary>
        /// Bu bilgisayardan eşleme başlatır. onCode: iki ekranda karşılaştırılacak kod.
        /// Başlatan önce açık anahtarının özetini gönderir, karşı tarafın anahtarını aldıktan sonra kendisininkini açar;
        /// böylece aradaki biri (ör. sunucu) kodu tutturacak anahtar seçemez.
        /// </summary>
        /// <param name="own">Karşı bilgisayarı kendi cihazım olarak ekle: kişiler, gruplar ve sohbetler iki cihazda ortak olur.</param>
        /// <summary>Yönetici panelinin verdiği eşleme: ekranda bir şey sormadan kişi olarak eşler, sonucu sunucuya bildirir.</summary>
        async Task AdminPairAsync(string id, string tok)
        {
            if (adminPairing) return;   // sunucu 2 dakika sonra yeniden dener
            adminPairing = true;
            try
            {
                var peer = await PairAsync(id, null, null, false, tok);
                relay?.AdminPairDone(id, true, null);
                OnUi(() => AdminPaired?.Invoke(peer));
            }
            catch (Exception ex) { relay?.AdminPairDone(id, false, ex.Message); }
            finally { adminPairing = false; }
        }

        public async Task<Peer> PairAsync(string rawId, Action<string> onCode, Action<string> onStatus, bool own = false, string adminTok = null)
        {
            var id = new string((rawId ?? "").Where(char.IsDigit).ToArray());
            if (id.Length != 9) throw new InvalidOperationException("PC ID 9 haneli olmalı.");
            if (id == MyId) throw new InvalidOperationException("Bu, bu bilgisayarın kendi kimliği.");

            bool linkAsOwn = own;
            onStatus?.Invoke("Aranıyor…");
            await using var link = await Open(id, null, onStatus, Timeout(15))
                ?? throw new InvalidOperationException(relay == null
                    ? "Bu kimlik ağda bulunamadı. Diğer bilgisayarda rantix açık mı, aynı ağda mısınız?"
                    : "Bu kimlik bulunamadı. Diğer bilgisayarda rantix açık ve internete bağlı mı?");
            var s = link.S;
            using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var myPub = ecdh.ExportSubjectPublicKeyInfo();

            await WriteJson(s, new JsonObject
            {
                ["t"] = "pair2", ["from"] = MyId, ["name"] = MyName, ["commit"] = Convert.ToBase64String(SHA256.HashData(myPub)),
                ["link"] = linkAsOwn, ["v"] = ProtoVersion, ["atok"] = adminTok
            }, Timeout(10));
            JsonNode resp;
            try { resp = await ReadJson(s, Timeout(15)); }
            catch (EndOfStreamException) { throw new IOException("Karşı taraf bağlantıyı kapattı (rantix sürümleri farklı olabilir)."); }
            if ((string)resp["t"] == "pair-busy") throw new InvalidOperationException("Diğer bilgisayarda başka bir eşleme isteği bekliyor.");
            if ((string)resp["t"] != "pair-pending" || (string)resp["id"] != id) throw new IOException("Beklenmeyen yanıt.");

            var otherPub = Convert.FromBase64String((string)resp["pub"]);
            await WriteJson(s, new JsonObject { ["t"] = "pair-reveal", ["pub"] = Convert.ToBase64String(myPub) }, Timeout(10));

            var transcript = Transcript(myPub, otherPub);
            onCode?.Invoke(CodeFrom(transcript));
            onStatus?.Invoke($"{(string)resp["name"]} ekranında aynı kodu görüp onaylamasını bekliyor…");

            var decision = await ReadJson(s, Timeout(120));
            if ((string)decision["t"] != "pair-ok") throw new InvalidOperationException("Eşleme reddedildi.");
            if (linkAsOwn && (int?)resp["v"] < ProtoVersion)
                throw new InvalidOperationException("Diğer bilgisayardaki rantix eski; önce onu güncelleyin.");

            var key = DeriveKey(ecdh, otherPub, transcript);
            var peer = OnUi(() => Store(id, (string)resp["name"], key, link.Ep, linkAsOwn, (int?)resp["v"] ?? 0));
            if (linkAsOwn)
            {
                onStatus?.Invoke("Hesap bilgileri eşitleniyor…");
                await link.DisposeAsync();
                await SyncAccountAsync(peer, reply: false, key);
            }
            return peer;
        }

        Peer Store(string id, string name, byte[] key, IPEndPoint ep, bool own = false, int ver = 0)
        {
            var existing = Peers.FirstOrDefault(p => p.Id == id) ?? (own ? null : Peers.FirstOrDefault(p => !p.Own && p.Has(id)));
            if (existing != null) Peers.Remove(existing);
            var peer = new Peer
            {
                Id = id, Name = name, Key = Peer.Protect(key), PairedAt = DateTime.Now, Own = own, Ver = ver,
                LastIp = ep?.Address.ToString(), LastPort = ep?.Port ?? 0,
                Devices = own ? new() : existing?.Devices?.Where(d => d != id).ToList() ?? new(),
                AnnounceOnline = existing?.AnnounceOnline ?? false
            };
            Peers.Add(peer);
            Save();
            return peer;
        }

        async Task HandlePair(Stream s, JsonNode req)
        {
            if (pendingIncoming != null)
            {
                await WriteJson(s, new JsonObject { ["t"] = "pair-busy" }, Timeout(5));
                return;
            }
            string fromId = (string)req["from"], fromName = (string)req["name"];
            var commit = Convert.FromBase64String((string)req["commit"]);
            if (fromId == null || fromId.Length != 9 || commit.Length != 32) return;

            bool linkReq = (bool?)req["link"] == true;
            int ver = (int?)req["v"] ?? 0;
            var request = new PairRequest { FromId = fromId, FromName = fromName, Link = linkReq };
            pendingIncoming = request;
            try
            {
                using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                var myPub = ecdh.ExportSubjectPublicKeyInfo();
                await WriteJson(s, new JsonObject { ["t"] = "pair-pending", ["id"] = MyId, ["name"] = MyName, ["pub"] = Convert.ToBase64String(myPub), ["v"] = ProtoVersion }, Timeout(10));

                var reveal = await ReadJson(s, Timeout(15));
                if ((string)reveal["t"] != "pair-reveal") return;
                var otherPub = Convert.FromBase64String((string)reveal["pub"]);
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(otherPub), commit)) return; // taahhüt tutmadı

                var transcript = Transcript(otherPub, myPub);
                request = new PairRequest { FromId = fromId, FromName = fromName, Code = CodeFrom(transcript), Link = linkReq };
                pendingIncoming = request;

                // Yönetici panelinden verilen eşleme: sunucunun önceden bildirdiği jetonla geldiyse sormadan kabul et.
                var atok = (string)req["atok"];
                bool admin = !linkReq && atok != null && OnUi(() =>
                {
                    if (!adminExpect.TryGetValue(fromId, out var e) || e.Until < DateTime.UtcNow) return false;
                    if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(e.Tok), Encoding.UTF8.GetBytes(atok))) return false;
                    adminExpect.Remove(fromId);
                    return true;
                });
                bool ok;
                if (admin) ok = true;
                else
                {
                    OnUi(() => PairRequested?.Invoke(request));
                    var done = await Task.WhenAny(request.Decision.Task, Task.Delay(TimeSpan.FromSeconds(110)));
                    ok = done == request.Decision.Task && request.Decision.Task.Result;
                }
                await WriteJson(s, new JsonObject { ["t"] = ok ? "pair-ok" : "pair-no" }, Timeout(10));
                if (ok)
                {
                    var key = DeriveKey(ecdh, otherPub, transcript);
                    // Gelen bağlantının portu geçici; aktarım portu karşı taraf bizi aradığında öğrenilir.
                    // Hesap eşitlemesini başlatan taraf gönderir; bu taraf gelen hesap bilgisine yanıt verir.
                    var stored = OnUi(() => Store(fromId, fromName, key, null, linkReq, ver));
                    if (admin) OnUi(() => AdminPaired?.Invoke(stored));
                }
            }
            finally
            {
                request.Reject(); // zaman aşımında pencereyi kapatmak için
                pendingIncoming = null;
            }
        }

        // ================================================================ gönderme

        /// <param name="progress">(öğe adı, 0..1 genel ilerleme)</param>
        /// <param name="log">Başarılı olunca sohbet geçmişine yaz.</param>
        /// <param name="key">Ortak anahtar yerine bunu kullan (hesap eşitlemesinde anahtar değişmeden önceki anahtar).</param>
        /// <param name="device">Yalnızca bu cihaza gönder (null: kişinin cihazlarını sırayla dene).</param>
        public async Task SendAsync(Peer peer, IReadOnlyList<SendItem> items, IProgress<(string, double)> progress, CancellationToken ct = default,
                                    bool log = true, byte[] key = null, string device = null)
        {
            Link link = null;
            string usedDev = null;
            foreach (var dev in device != null ? new[] { device } : peer.AllIds.ToArray())
            {
                link = await Open(dev, dev == peer.Id ? peer : null, null, ct);
                if (link != null) { usedDev = dev; break; }
            }
            await using var _ = link;
            if (link == null)
                throw new PeerUnavailableException(relay == null
                    ? $"{peer.Name} ağda bulunamadı (açık ve aynı ağda mı?)."
                    : $"{peer.Name} çevrimiçi değil (rantix açık ve internete bağlı mı?).");
            if (link.Ep != null && usedDev == peer.Id)
                OnUi(() =>
                {
                    peer.LastIp = link.Ep.Address.ToString(); peer.LastPort = link.Ep.Port;
                    if (!string.IsNullOrEmpty(link.Name)) peer.Name = link.Name;
                    Save();
                });
            var s = link.S;
            var salt = RandomNumberGenerator.GetBytes(16);
            await WriteJson(s, new JsonObject
            {
                ["t"] = "hello", ["from"] = MyId, ["name"] = MyName, ["salt"] = Convert.ToBase64String(salt), ["v"] = ProtoVersion,
                // Karşı taraf beni başka cihazımdan tanıyor olabilir: hesabımdaki cihazlar
                ["as"] = new JsonArray(OnUi(() => AccountDeviceIds()).Select(x => (JsonNode)x).ToArray())
            }, Timeout(10));

            using var ch = new SecureChannel(s, key ?? peer.RawKey(), salt, initiator: true);
            JsonNode ready;
            try { ready = await ch.RecvJson(Timeout(15)); }
            catch (EndOfStreamException) { throw new PeerUnavailableException($"{peer.Name} bu bilgisayarı tanımıyor. Yeniden eşleyin."); }
            var rid = (string)ready["id"];
            if ((string)ready["t"] != "ready" || !(peer.Has(rid) || rid == device)) throw new IOException("Karşı taraf doğrulanamadı.");
            var rname = (string)ready["name"];
            int rver = (int?)ready["v"] ?? 0;
            OnUi(() =>
            {
                if (rver > peer.Ver) { peer.Ver = rver; Save(); }
                // Kişinin birden çok cihazı varsa ad, ilk eşlenen cihazdan gelir
                if (link.ViaRelay && rid == peer.Id && !string.IsNullOrEmpty(rname) && rname != peer.Name) { peer.Name = rname; Save(); }
            });

            long total = items.Sum(i => i.IsSignal ? 0 : i.IsText ? Encoding.UTF8.GetByteCount(i.Text) : new FileInfo(i.Path).Length);
            long sent = 0;
            var buf = new byte[Chunk];

            foreach (var it in items)
            {
                if (it.Sig != null)
                {
                    await ch.SendJson(new JsonObject { ["t"] = "sig", ["data"] = it.Sig.DeepClone() }, Timeout(60));
                    continue;
                }
                if (it.IsSignal)
                {
                    await ch.SendJson(new JsonObject { ["t"] = "online", ["reason"] = it.Online }, Timeout(30));
                    continue;
                }
                it.Mid ??= ChatMessage.NewMid();
                if (it.IsText)
                {
                    progress?.Report(("Metin", total == 0 ? 1 : (double)sent / total));
                    var tj = new JsonObject { ["t"] = "text", ["text"] = it.Text, ["mid"] = it.Mid };
                    if (it.Chat) tj["chat"] = true;   // eski sürümler bu alanı yok sayar (panoya kopyalar)
                    await ch.SendJson(tj, Timeout(30));
                    sent += Encoding.UTF8.GetByteCount(it.Text);
                    continue;
                }
                var fi = new FileInfo(it.Path);
                await ch.SendJson(new JsonObject { ["t"] = "file", ["name"] = it.Name ?? fi.Name, ["size"] = fi.Length, ["mid"] = it.Mid }, Timeout(30));
                using var fs = new FileStream(it.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                int n;
                while ((n = await fs.ReadAsync(buf, ct)) > 0)
                {
                    await ch.Send(1, buf.AsMemory(0, n), Timeout(60));
                    sent += n;
                    progress?.Report((it.Name ?? fi.Name, total == 0 ? 1 : (double)sent / total));
                }
            }
            await ch.SendJson(new JsonObject { ["t"] = "done" }, Timeout(30));
            var ack = await ch.RecvJson(Timeout(60));
            if ((string)ack["t"] != "ok") throw new IOException((string)ack["msg"] ?? "Karşı taraf alamadı.");

            if (log)
                OnUi(() =>
                {
                    foreach (var it in items.Where(i => !i.IsSignal))
                    {
                        var m = it.IsText
                            ? new ChatMessage { Mid = it.Mid, Mine = true, Text = it.Text }
                            : new ChatMessage { Mid = it.Mid, Mine = true, FileName = it.Name ?? Path.GetFileName(it.Path), FilePath = it.Temp ? null : it.Path,
                                                Thumb = it.Temp && ChatMessage.IsImage(it.Path) ? ScreenshotWatcher.LoadFile(it.Path) : null };
                        if (Chats.AddUnique(peer.ChatKey, m) && !peer.Own) MirrorToOwn(peer.ChatKey, m);
                    }
                });
        }

        readonly Dictionary<string, SemaphoreSlim> chatLocks = new();

        /// <summary>
        /// Sohbetten gönderir: satırları önce "gönderiliyor" olarak geçmişe ekler, sonra sırayla yollar.
        /// Hata olursa mesajı döndürür (yoksa null). UI iş parçacığından çağrılmalı.
        /// </summary>
        public Task<string> SendChatAsync(IConversation conv, List<SendItem> items) =>
            conv is Group g ? SendGroupAsync(g, items) : SendChatAsync((Peer)conv, items);

        public async Task<string> SendChatAsync(Peer peer, List<SendItem> items)
        {
            if (peer.Ai) return await SendToAssistantAsync(peer, items);
            foreach (var it in items.Where(i => i.IsText)) it.Chat = true;
            foreach (var it in items) it.Mid ??= ChatMessage.NewMid();
            var rows = items.Select(it => it.IsText
                ? new ChatMessage { Mid = it.Mid, Mine = true, Text = it.Text, Status = "gönderiliyor…" }
                : new ChatMessage
                {
                    Mid = it.Mid, Mine = true, FileName = it.Name, FilePath = it.Temp ? null : it.Path, Status = "sırada…",
                    Thumb = ChatMessage.IsImage(it.Path) ? ScreenshotWatcher.LoadFile(it.Path) : null
                }).ToList();
            foreach (var r in rows) Chats.Add(peer.ChatKey, r);

            if (!chatLocks.TryGetValue(peer.Id, out var gate)) chatLocks[peer.Id] = gate = new SemaphoreSlim(1, 1);
            await gate.WaitAsync();
            try
            {
                foreach (var r in rows) r.Status = "gönderiliyor…";
                // Yalnızca metinse: posta kutusu (karşı taraf çevrimdışıysa da iletilir, bütün cihazlarına gider)
                bool mailed = items.All(i => i.IsText) && await TryMailChat(peer, items);
                if (!mailed)
                {
                    var prog = new Progress<(string name, double frac)>(x =>
                    {
                        if (items.Count == 1 && !items[0].IsText) rows[0].Status = $"%{Math.Round(x.frac * 100)}";
                    });
                    await SendAsync(peer, items, prog, log: false);
                }
                foreach (var r in rows) r.Status = "";
                Chats.Touch(peer.ChatKey);
                if (!peer.Own) foreach (var r in rows) MirrorToOwn(peer.ChatKey, r);
                return null;
            }
            catch (Exception ex)
            {
                foreach (var r in rows) { r.Status = "gönderilemedi"; r.Failed = true; }
                return ex.Message;
            }
            finally
            {
                gate.Release();
                foreach (var it in items.Where(i => i.Temp)) try { File.Delete(it.Path); } catch { }
            }
        }

        // ================================================================ gizli asistan

        /// <summary>Gizli asistan kişisi (000817 koduyla eklenir). id sabit: 000000817.</summary>
        public const string AiId = "000000817";

        /// <summary>Asistan kişisini ekle (ya da varsa bul) ve döndür. Yalnızca bu cihazda tutulur;
        /// ağ eşitlemesine, cihaz tanıtımına, durum paylaşımına dahil değildir.</summary>
        public Peer EnableAssistant()
        {
            var p = Peers.FirstOrDefault(x => x.Id == AiId);
            if (p == null)
            {
                p = new Peer { Id = AiId, Name = "Asistan", Ai = true, Own = false, Ver = ProtoVersion, PairedAt = DateTime.Now };
                OnUi(() => Peers.Add(p));
                Save();
            }
            p.Online = true;   // her zaman "çevrimiçi" görünsün
            return p;
        }

        /// <summary>Asistana mesaj: metni relay'in /ai/chat ucuna iletir (Groq / GPT-OSS-120B),
        /// yanıtı sohbete ekler. Uçtan uca şifreli DEĞİLDİR.</summary>
        async Task<string> SendToAssistantAsync(Peer peer, List<SendItem> items)
        {
            var text = string.Join("\n", items.Where(i => i.IsText).Select(i => i.Text)).Trim();
            if (text.Length == 0) return null;
            Chats.Add(peer.ChatKey, new ChatMessage { Mid = ChatMessage.NewMid(), Mine = true, Text = text });
            var typing = Chats.Add(peer.ChatKey, new ChatMessage { Mid = ChatMessage.NewMid(), Mine = false, From = peer.Name, Text = "", Status = "yazıyor…" });
            Chats.Touch(peer.ChatKey);

            var msgs = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = "Sen Rantix uygulamasının içinde çalışan yardımcı bir yapay zeka asistanısın. Kullanıcıya kısa, net ve samimi Türkçe yanıtlar ver." }
            };
            foreach (var m in Chats.For(peer.ChatKey).Where(m => !string.IsNullOrEmpty(m.Text) && m != typing).TakeLast(24))
                msgs.Add(new JsonObject { ["role"] = m.Mine ? "user" : "assistant", ["content"] = m.Text });

            void Replace(string body, bool failed)
            {
                OnUi(() => Chats.For(peer.ChatKey).Remove(typing));
                Chats.Add(peer.ChatKey, new ChatMessage { Mid = ChatMessage.NewMid(), Mine = false, From = peer.Name, Text = body, Failed = failed });
                Chats.Touch(peer.ChatKey);
            }
            try
            {
                if (relay == null) throw new IOException("ai-no-relay");
                var reply = await relay.AiChatAsync(msgs);
                Replace(reply, false);
                return null;
            }
            catch (Exception ex)
            {
                Replace(ex.Message switch
                {
                    "ai-disabled"  => "Asistan henüz açık değil — relay'de GROQ_API_KEY tanımlı değil.",
                    "ai-upstream"  => "Groq yanıt vermedi (anahtar/model hatası olabilir).",
                    "ai-empty"     => "Boş yanıt geldi.",
                    "ai-no-relay"  => "Aktarma sunucusuna bağlı değil.",
                    _              => "Yanıt alınamadı."
                }, true);
                return null;
            }
        }

        // ================================================================ alma

        async Task AcceptLoop()
        {
            while (true)
            {
                TcpClient c;
                try { c = await tcp.AcceptTcpClientAsync(); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { return; }
                _ = Task.Run(() => Handle(c));
            }
        }

        async Task Handle(TcpClient c)
        {
            using (c)
            {
                c.NoDelay = true;
                await HandleStream(c.GetStream(), c.Client.RemoteEndPoint as IPEndPoint);
            }
        }

        /// <summary>Gelen bağlantı (yerel TCP ya da sunucu borusu).</summary>
        async Task HandleStream(Stream s, IPEndPoint remote)
        {
            try
            {
                var first = await ReadJson(s, Timeout(15));
                switch ((string)first?["t"])
                {
                    case "pair2": await HandlePair(s, first); break;
                    case "hello": await HandleTransfer(s, first, remote); break;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is OperationCanceledException || ex is SocketException
                                       || ex is JsonException || ex is FormatException || ex is InvalidOperationException) { }
            catch (Exception ex) { OnUi(() => Error?.Invoke(ex.Message)); }
        }

        async Task HandleTransfer(Stream s, JsonNode hello, IPEndPoint remote)
        {
            var fromId = (string)hello["from"];
            if (!ValidId(fromId)) return;
            var claimed = (hello["as"] as JsonArray)?.Select(x => (string)x).Where(ValidId).Take(16).ToList() ?? new List<string>();
            var peer = OnUi(() => Peers.FirstOrDefault(p => p.Has(fromId)));
            // Tanımadığım cihaz, tanıdığım bir kişinin hesabına ait olduğunu söylüyor: o kişinin anahtarıyla dene.
            // Anahtarı bilmiyorsa ilk çerçevenin şifresi çözülemez ve bağlantı kapanır.
            bool learn = false;
            if (peer == null)
            {
                peer = OnUi(() => Peers.FirstOrDefault(p => claimed.Any(p.Has)));
                learn = peer != null;
            }
            if (peer == null) return; // eşleşmemiş: sessizce kapat
            int hver = (int?)hello["v"] ?? 0;

            var salt = Convert.FromBase64String((string)hello["salt"]);
            using var ch = new SecureChannel(s, peer.RawKey(), salt, initiator: false);
            await ch.SendJson(new JsonObject { ["t"] = "ready", ["id"] = MyId, ["name"] = MyName, ["v"] = ProtoVersion }, Timeout(10));

            var hname = (string)hello["name"];
            bool first = true;
            var dir = Settings.Current.ReceiveDir;
            var buf = new List<(string path, string text, bool chat, string online, string mid, JsonObject sig)>();

            while (true)
            {
                var j = await ch.RecvJson(Timeout(120));
                if (first)
                {
                    // İlk çerçeve doğrulandı: karşı taraf gerçekten bu kişinin anahtarını biliyor
                    first = false;
                    OnUi(() =>
                    {
                        if (learn && !peer.Has(fromId)) { peer.Devices.Add(fromId); Save(); UpdatePresenceSharing(); }
                        if (hver > peer.Ver) { peer.Ver = hver; Save(); }
                        if (remote != null && fromId == peer.Id) peer.LastIp = remote.Address.ToString();
                        // Karşı taraf adını değiştirdiyse güncelle (kişinin adı ilk eşlenen cihazından gelir)
                        if (fromId == peer.Id && !string.IsNullOrWhiteSpace(hname) && hname != peer.Name) { peer.Name = hname.Length > 40 ? hname[..40] : hname; Save(); }
                    });
                }
                switch ((string)j["t"])
                {
                    case "text":
                        buf.Add((null, (string)j["text"], (bool?)j["chat"] == true, null, (string)j["mid"], null));
                        break;

                    case "online":
                        buf.Add((null, null, false, (string)j["reason"] ?? "boot", null, null));
                        break;

                    case "sig":
                        if (j["data"] is JsonObject sj) buf.Add((null, null, false, null, null, (JsonObject)sj.DeepClone()));
                        break;

                    case "file":
                    {
                        long size = (long)j["size"];
                        var path = UniquePath(dir, SafeName((string)j["name"]));
                        var shown = Path.GetFileName(path);
                        long got = 0;
                        try
                        {
                            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                            {
                                while (got < size)
                                {
                                    var (k, data) = await ch.Recv(Timeout(120));
                                    if (k != 1) throw new IOException("Dosya verisi bekleniyordu.");
                                    if (got + data.Length > size) throw new IOException("Dosya beklenenden büyük.");
                                    await fs.WriteAsync(data);
                                    got += data.Length;
                                    ReportReceiving(peer, shown, got, size);
                                }
                            }
                            buf.Add((path, null, false, null, (string)j["mid"], null));
                        }
                        catch { ReportReceiving(peer, shown, got, size, failed: true); try { File.Delete(path); } catch { } throw; }
                        break;
                    }

                    case "done":
                        await ch.SendJson(new JsonObject { ["t"] = "ok" }, Timeout(10));
                        foreach (var (path, text, chat, online, mid, sig) in buf)
                            OnUi(() =>
                            {
                                if (online != null) { PeerOnline?.Invoke(peer, online); return; }
                                if (sig != null) { HandlePayload(peer, fromId, null, sig); return; }
                                var m = text != null
                                    ? new ChatMessage { Mid = mid, Mine = false, Text = text }
                                    : new ChatMessage { Mid = mid, Mine = false, FileName = Path.GetFileName(path), FilePath = path };
                                // Aynı mesaj başka yoldan (posta kutusu / diğer cihazım) zaten geldiyse tekrar gösterme
                                if (!Chats.AddUnique(peer.ChatKey, m)) return;
                                if (!peer.Own) MirrorToOwn(peer.ChatKey, m);
                                Received?.Invoke(peer, path, text, chat);
                            });
                        return;

                    default:
                        throw new IOException("Bilinmeyen mesaj.");
                }
            }
        }

        static string SafeName(string name)
        {
            name = Path.GetFileName(name ?? "");
            foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
            name = name.Trim().TrimStart('.');
            return string.IsNullOrEmpty(name) ? "dosya" : (name.Length > 150 ? name[..150] : name);
        }

        static string UniquePath(string dir, string name)
        {
            var path = Path.Combine(dir, name);
            var stem = Path.GetFileNameWithoutExtension(name);
            var ext = Path.GetExtension(name);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{stem} ({i}){ext}");
            return path;
        }
    }
}
