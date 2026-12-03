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
    /// <summary>Eşlenmiş bir bilgisayar.</summary>
    public class Peer : INotifyPropertyChanged
    {
        string name, status = "";
        public string Id { get; set; }
        public string Name { get => name; set { name = value; Raise(nameof(Name)); } }
        public string Key { get; set; }            // DPAPI ile korunan ortak anahtar (base64)
        public string LastIp { get; set; }
        public int LastPort { get; set; }
        public DateTime PairedAt { get; set; }

        [System.Text.Json.Serialization.JsonIgnore] public string IdText => Settings.FormatId(Id);
        [System.Text.Json.Serialization.JsonIgnore] public string Status { get => status; set { status = value; Raise(nameof(Status)); } }

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

        internal byte[] RawKey() => ProtectedData.Unprotect(Convert.FromBase64String(Key), Ent, DataProtectionScope.CurrentUser);
        internal static string Protect(byte[] k) => Convert.ToBase64String(ProtectedData.Protect(k, Ent, DataProtectionScope.CurrentUser));
        static readonly byte[] Ent = Encoding.UTF8.GetBytes("rantix-peer");
    }

    public class SendItem
    {
        public bool IsText => Text != null;
        public string Text { get; set; }
        public string Path { get; set; }
        public string Name { get; set; }
        public bool Temp { get; set; }
    }

    /// <summary>Karşı taraftan gelen eşleme isteği; kullanıcı kodu karşılaştırıp karar verir.</summary>
    public class PairRequest
    {
        public string FromId { get; init; }
        public string FromName { get; init; }
        public string Code { get; init; }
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
    public class PeerService
    {
        const int MaxFrame = 4 * 1024 * 1024;
        const int Chunk = 512 * 1024;
        static readonly byte[] PairLabel = Encoding.UTF8.GetBytes("rantix-pair-v1");

        public ObservableCollection<Peer> Peers { get; } = new();
        public event Action<PairRequest> PairRequested;
        /// <summary>(gönderen adı, öğe yolu ya da null, metin ya da null)</summary>
        public event Action<string, string, string> Received;
        public event Action<string> Error;
        /// <summary>Aktarma sunucusu bağlantısı değişti.</summary>
        public event Action RelayChanged;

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
            Load();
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
                    relay.StatusChanged += () => ui.BeginInvoke(() => RelayChanged?.Invoke());
                    relay.Start();
                }
                catch (Exception ex) { relay = null; Error?.Invoke("Aktarma sunucusu adresi geçersiz: " + ex.Message); }
            }
        }

        public void Stop()
        {
            try { tcp?.Stop(); } catch { }
            try { udp?.Close(); } catch { }
            relay?.Stop();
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
            try { File.WriteAllText(PeersFile, JsonSerializer.Serialize(Peers.ToList(), new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }

        public void Remove(Peer p) { Peers.Remove(p); Save(); }

        public Peer Find(string idOrName)
        {
            var digits = new string((idOrName ?? "").Where(char.IsDigit).ToArray());
            return Peers.FirstOrDefault(p => p.Id == digits)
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
        public async Task<Peer> PairAsync(string rawId, Action<string> onCode, Action<string> onStatus)
        {
            var id = new string((rawId ?? "").Where(char.IsDigit).ToArray());
            if (id.Length != 9) throw new InvalidOperationException("PC ID 9 haneli olmalı.");
            if (id == MyId) throw new InvalidOperationException("Bu, bu bilgisayarın kendi kimliği.");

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
                ["t"] = "pair2", ["from"] = MyId, ["name"] = MyName, ["commit"] = Convert.ToBase64String(SHA256.HashData(myPub))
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

            var key = DeriveKey(ecdh, otherPub, transcript);
            return OnUi(() => Store(id, (string)resp["name"], key, link.Ep));
        }

        Peer Store(string id, string name, byte[] key, IPEndPoint ep)
        {
            var existing = Peers.FirstOrDefault(p => p.Id == id);
            if (existing != null) Peers.Remove(existing);
            var peer = new Peer
            {
                Id = id, Name = name, Key = Peer.Protect(key), PairedAt = DateTime.Now,
                LastIp = ep?.Address.ToString(), LastPort = ep?.Port ?? 0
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

            var request = new PairRequest { FromId = fromId, FromName = fromName };
            pendingIncoming = request;
            try
            {
                using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                var myPub = ecdh.ExportSubjectPublicKeyInfo();
                await WriteJson(s, new JsonObject { ["t"] = "pair-pending", ["id"] = MyId, ["name"] = MyName, ["pub"] = Convert.ToBase64String(myPub) }, Timeout(10));

                var reveal = await ReadJson(s, Timeout(15));
                if ((string)reveal["t"] != "pair-reveal") return;
                var otherPub = Convert.FromBase64String((string)reveal["pub"]);
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(otherPub), commit)) return; // taahhüt tutmadı

                var transcript = Transcript(otherPub, myPub);
                request = new PairRequest { FromId = fromId, FromName = fromName, Code = CodeFrom(transcript) };
                pendingIncoming = request;

                OnUi(() => PairRequested?.Invoke(request));
                var done = await Task.WhenAny(request.Decision.Task, Task.Delay(TimeSpan.FromSeconds(110)));
                bool ok = done == request.Decision.Task && request.Decision.Task.Result;
                await WriteJson(s, new JsonObject { ["t"] = ok ? "pair-ok" : "pair-no" }, Timeout(10));
                if (ok)
                {
                    var key = DeriveKey(ecdh, otherPub, transcript);
                    // Gelen bağlantının portu geçici; aktarım portu karşı taraf bizi aradığında öğrenilir.
                    OnUi(() => Store(fromId, fromName, key, null));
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
        public async Task SendAsync(Peer peer, IReadOnlyList<SendItem> items, IProgress<(string, double)> progress, CancellationToken ct = default)
        {
            await using var link = await Open(peer.Id, peer, null, ct)
                ?? throw new IOException(relay == null
                    ? $"{peer.Name} ağda bulunamadı (açık ve aynı ağda mı?)."
                    : $"{peer.Name} çevrimiçi değil (rantix açık ve internete bağlı mı?).");
            if (link.Ep != null)
                OnUi(() =>
                {
                    peer.LastIp = link.Ep.Address.ToString(); peer.LastPort = link.Ep.Port;
                    if (!string.IsNullOrEmpty(link.Name)) peer.Name = link.Name;
                    Save();
                });
            var s = link.S;
            var salt = RandomNumberGenerator.GetBytes(16);
            await WriteJson(s, new JsonObject { ["t"] = "hello", ["from"] = MyId, ["salt"] = Convert.ToBase64String(salt) }, Timeout(10));

            using var ch = new SecureChannel(s, peer.RawKey(), salt, initiator: true);
            JsonNode ready;
            try { ready = await ch.RecvJson(Timeout(15)); }
            catch (EndOfStreamException) { throw new IOException($"{peer.Name} bu bilgisayarı tanımıyor. Yeniden eşleyin."); }
            if ((string)ready["t"] != "ready" || (string)ready["id"] != peer.Id) throw new IOException("Karşı taraf doğrulanamadı.");
            var rname = (string)ready["name"];
            if (link.ViaRelay && !string.IsNullOrEmpty(rname) && rname != peer.Name) OnUi(() => { peer.Name = rname; Save(); });

            long total = items.Sum(i => i.IsText ? Encoding.UTF8.GetByteCount(i.Text) : new FileInfo(i.Path).Length);
            long sent = 0;
            var buf = new byte[Chunk];

            foreach (var it in items)
            {
                if (it.IsText)
                {
                    progress?.Report(("Metin", total == 0 ? 1 : (double)sent / total));
                    await ch.SendJson(new JsonObject { ["t"] = "text", ["text"] = it.Text }, Timeout(30));
                    sent += Encoding.UTF8.GetByteCount(it.Text);
                    continue;
                }
                var fi = new FileInfo(it.Path);
                await ch.SendJson(new JsonObject { ["t"] = "file", ["name"] = it.Name ?? fi.Name, ["size"] = fi.Length }, Timeout(30));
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
            var peer = OnUi(() => Peers.FirstOrDefault(p => p.Id == fromId));
            if (peer == null) return; // eşleşmemiş: sessizce kapat

            var salt = Convert.FromBase64String((string)hello["salt"]);
            using var ch = new SecureChannel(s, peer.RawKey(), salt, initiator: false);
            await ch.SendJson(new JsonObject { ["t"] = "ready", ["id"] = MyId, ["name"] = MyName }, Timeout(10));

            if (remote != null) OnUi(() => { peer.LastIp = remote.Address.ToString(); });
            var dir = Settings.Current.ReceiveDir;
            var buf = new List<(string path, string text)>();

            while (true)
            {
                var j = await ch.RecvJson(Timeout(120));
                switch ((string)j["t"])
                {
                    case "text":
                        buf.Add((null, (string)j["text"]));
                        break;

                    case "file":
                    {
                        long size = (long)j["size"];
                        var path = UniquePath(dir, SafeName((string)j["name"]));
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
                                }
                            }
                            buf.Add((path, null));
                        }
                        catch { try { File.Delete(path); } catch { } throw; }
                        break;
                    }

                    case "done":
                        await ch.SendJson(new JsonObject { ["t"] = "ok" }, Timeout(10));
                        var from = peer.Name;
                        foreach (var (path, text) in buf)
                            OnUi(() => Received?.Invoke(from, path, text));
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
