using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Rantix
{
    /// <summary>
    /// Hesap (kendi cihazlarım), posta kutusu ve gruplar.
    ///
    ///  • Kendi cihazım: "Cihazlarım"dan eklenen bilgisayar aynı hesaba girer. İki cihaz hesap anahtarını, kişileri (ortak
    ///    anahtarlarıyla), grupları ve sohbet geçmişini eşitler; kişilere yeni cihaz listesi bildirilir. Böylece bir kişiyle
    ///    yazışma hangi cihazdan devam edilirse edilsin aynı sohbette görünür.
    ///  • Posta kutusu: küçük şifreli iletiler aktarma sunucusunda alıcı bağlanana kadar bekler (sohbet metni, grup mesajı,
    ///    cihazlar arası yansıtma). Sunucu içerikleri göremez.
    ///  • Grup: kurucunun ürettiği anahtarla şifrelenen mesajlar her üyenin her cihazına posta kutusundan gider.
    /// </summary>
    public partial class PeerService
    {
        public ObservableCollection<Group> Groups { get; } = new();

        /// <summary>Gruba mesaj geldi (grup, mesaj). Benim diğer cihazımdan gelen kendi mesajlarım için çağrılmaz.</summary>
        public event Action<Group, ChatMessage> GroupMessage;
        /// <summary>Biri beni bir gruba ekledi (grup, ekleyenin adı).</summary>
        public event Action<Group, string> GroupJoined;
        /// <summary>Kendi cihazlarım ya da kişiler eşitlendi.</summary>
        public event Action AccountChanged;

        string GroupsFile => Path.Combine(Settings.Dir, "groups.json");

        /// <summary>Posta kutusu kullanılabilir mi (sunucuya bağlı ve sunucu v2).</summary>
        bool CanMail => relay?.Connected == true && relay.Mailbox;

        /// <summary>Bu hesabın bütün cihazları (bu bilgisayar dahil).</summary>
        public List<string> AccountDeviceIds() =>
            new[] { MyId }.Concat(Peers.Where(p => p.Own).SelectMany(p => p.AllIds)).Distinct().ToList();

        bool IsMine(string deviceId) => deviceId == MyId || Peers.Any(p => p.Own && p.Has(deviceId));
        bool IsMe(GroupMember m) => m.AllIds.Any(IsMine);
        string OwnDeviceName(string deviceId) =>
            deviceId == MyId ? MyName : Peers.FirstOrDefault(p => p.Own && p.Has(deviceId))?.Name;

        void LoadGroups()
        {
            try
            {
                if (File.Exists(GroupsFile))
                    foreach (var g in JsonSerializer.Deserialize<List<Group>>(File.ReadAllText(GroupsFile)) ?? new())
                        Groups.Add(g);
            }
            catch { }
        }

        public void SaveGroups()
        {
            if (Settings.ReadOnly) return;
            try { File.WriteAllText(GroupsFile, JsonSerializer.Serialize(Groups.ToList(), new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }

        // ================================================================ hesap anahtarı

        byte[] AccountKey()
        {
            var s = Settings.Current;
            if (!string.IsNullOrEmpty(s.AccountKey))
                try { return Peer.Unprotect(s.AccountKey); } catch { }
            var k = RandomNumberGenerator.GetBytes(32);
            s.AccountKey = Peer.Protect(k);
            s.AccountKeyTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Settings.Save();
            return k;
        }

        // ================================================================ posta kutusu: alma

        void OnMail(string from, string q, long ts, string data)
        {
            try { HandleMail(from, ts, data); }
            catch (Exception ex) { App.Log(ex); }
            finally { relay?.Ack(new[] { q }); }
        }

        void HandleMail(string from, long ts, string data)
        {
            if (!ValidId(from) || !Envelope.TryHead(data, out var kind, out var gid)) return;
            JsonObject j;
            switch (kind)
            {
                case "g":
                {
                    var g = Groups.FirstOrDefault(x => x.Id == gid);
                    if (g == null || (g.MemberOf(from) == null && !IsMine(from))) return;
                    j = Envelope.Open(g.RawKey(), data);
                    if (j == null) return;
                    HandleGroupPayload(g, from, j);
                    return;
                }
                case "o":
                {
                    var p = Peers.FirstOrDefault(x => x.Own && x.Has(from));
                    if (p == null) return;
                    j = Envelope.Open(p.RawKey(), data);
                    if (j == null) return;
                    if (p.Ver < ProtoVersion) { p.Ver = ProtoVersion; Save(); }
                    HandlePayload(p, from, ts, j);
                    return;
                }
                case "p":
                {
                    var p = Peers.FirstOrDefault(x => !x.Own && x.Has(from));
                    if (p == null) return;
                    j = Envelope.Open(p.RawKey(), data);
                    if (j == null) return;
                    if (p.Ver < ProtoVersion) { p.Ver = ProtoVersion; Save(); }
                    HandlePayload(p, from, ts, j);
                    return;
                }
            }
        }

        static DateTime TimeOf(JsonNode j, long fallbackMs)
        {
            long ms = (long?)j?["time"] ?? fallbackMs;
            if (ms <= 0) return DateTime.Now;
            var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
            return t > DateTime.Now.AddMinutes(5) ? DateTime.Now : t;
        }

        static long Ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();

        static string Clip(string s, int n) => s == null ? null : s.Length > n ? s[..n] : s;

        /// <summary>Bir kişiden ya da kendi cihazımdan gelen yapılandırılmış ileti (posta kutusu ya da doğrudan "sig").</summary>
        void HandlePayload(Peer peer, string from, long? ts, JsonObject j)
        {
            switch ((string)j["t"])
            {
                case "chat":
                {
                    var m = new ChatMessage { Mid = Clip((string)j["mid"], 64), Mine = false, Text = Clip((string)j["text"], 100_000), Time = TimeOf(j, ts ?? 0) };
                    if (string.IsNullOrEmpty(m.Text) || !Chats.AddUnique(peer.ChatKey, m)) return;
                    if (!peer.Own) MirrorToOwn(peer.ChatKey, m);
                    Received?.Invoke(peer, null, m.Text, true);
                    return;
                }
                case "mirror":
                    if (peer.Own) HandleMirror(j);
                    return;
                case "devices":
                    if (peer.Own) return;
                    var ids = (j["ids"] as JsonArray)?.Select(x => (string)x).Where(ValidId).Distinct().Take(16).ToList();
                    if (ids == null || !ids.Contains(from)) return;
                    peer.Devices = ids.Where(x => x != peer.Id && !IsMine(x)).ToList();
                    Save();
                    UpdatePresenceSharing();
                    // Kişinin yeni cihazı bulunduğum gruplarda da görünsün
                    foreach (var g in Groups)
                    {
                        var mem = g.Members.FirstOrDefault(x => x.AllIds.Any(peer.Has));
                        if (mem == null) continue;
                        mem.Devices = mem.Devices.Union(peer.AllIds).Where(x => x != mem.Id).Distinct().ToList();
                        g.Changed();
                    }
                    SaveGroups();
                    return;
                case "acct":
                    if (peer.Own) _ = Guard(MergeAccountAsync(peer, j));
                    return;
                case "group":
                    if (j["group"] is JsonObject gj) HandleGroupDescriptor(peer, from, gj);
                    return;
                default:
                    if (!HandleSocialPayload(peer, ts, j))   // dürtme / şarkı (eşli herkes)
                        HandleSyncPayload(peer, ts, j);      // pano / medya (yalnızca kendi cihazlarımdan)
                    return;
            }
        }

        static async Task Guard(Task t)
        {
            try { await t; } catch (Exception ex) { App.Log(ex); }
        }

        /// <summary>Diğer cihazımda gönderilen ya da alınan bir mesajın kopyası.</summary>
        void HandleMirror(JsonObject j)
        {
            var conv = (string)j["conv"];
            if (conv == null) return;
            Peer contact = null;
            Group group = null;
            if (conv.StartsWith("g-")) { group = Groups.FirstOrDefault(g => g.ChatKey == conv); if (group == null) return; }
            else { contact = Peers.FirstOrDefault(p => !p.Own && p.Id == conv); if (contact == null) return; }

            bool mine = (bool?)j["mine"] == true;
            var m = new ChatMessage
            {
                Mid = Clip((string)j["mid"], 64), Mine = mine, Text = Clip((string)j["text"], 100_000), FileName = Clip((string)j["file"], 200),
                Time = TimeOf(j, 0), From = mine ? null : Clip((string)j["from"], 40), Via = mine ? Clip((string)j["via"], 40) : null
            };
            if (m.Mid == null || (m.Text == null && m.FileName == null) || !Chats.AddUnique(conv, m)) return;
            if (mine) return;
            if (contact != null) Received?.Invoke(contact, null, m.Text ?? ("📎 " + m.FileName), true);
            else GroupMessage?.Invoke(group, m);
        }

        // ================================================================ posta kutusu: gönderme

        /// <summary>
        /// Bir kişiye ya da kendi cihazıma yapılandırılmış ileti: önce posta kutusu (bütün cihazlarına), kabul etmeyen
        /// (eski sürüm ya da beni henüz tanımayan) cihazlara doğrudan bağlantıyla. En az biri aldıysa true.
        /// </summary>
        async Task<bool> SendSignal(Peer peer, JsonObject payload, byte[] key = null)
        {
            var targets = peer.AllIds.ToList();
            bool any = false;
            if (CanMail)
            {
                try
                {
                    var data = Envelope.Seal(key ?? peer.RawKey(), peer.Own ? "o" : "p", null, payload);
                    var (ok, no) = await relay.PostAsync(targets, data);
                    any = ok.Count > 0;
                    targets = no;
                }
                catch { }
            }
            foreach (var dev in targets)
            {
                try
                {
                    using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(40));
                    await SendAsync(peer, new[] { new SendItem { Sig = payload } }, null, cts.Token, log: false, key: key, device: dev);
                    any = true;
                }
                catch { }
            }
            return any;
        }

        /// <summary>Sohbet metnini posta kutusuyla gönderir. Kimse kabul etmediyse (eski sürüm) false: doğrudan gönderilsin.</summary>
        async Task<bool> TryMailChat(Peer peer, List<SendItem> items)
        {
            if (!CanMail) return false;
            var targets = peer.AllIds.ToList();
            foreach (var it in items)
            {
                var data = Envelope.Seal(peer.RawKey(), peer.Own ? "o" : "p", null, new JsonObject
                {
                    ["t"] = "chat", ["mid"] = it.Mid, ["text"] = it.Text, ["time"] = Ms(DateTime.Now)
                });
                if (data.Length > 60_000) return false;   // çok uzun: doğrudan bağlantıyla
                List<string> ok;
                try { (ok, _) = await relay.PostAsync(targets, data); }
                catch { return false; }
                if (ok.Count == 0) return false;
            }
            return true;
        }

        /// <summary>Kişiyle (ya da grupta) yazışılan mesajın kopyasını diğer cihazlarıma gönderir.</summary>
        void MirrorToOwn(string conv, ChatMessage m)
        {
            var own = Peers.Where(p => p.Own).ToList();
            if (own.Count == 0) return;
            var j = new JsonObject
            {
                ["t"] = "mirror", ["conv"] = conv, ["mid"] = m.Mid, ["mine"] = m.Mine, ["time"] = Ms(m.Time),
                ["text"] = m.Text, ["file"] = m.FileName, ["from"] = m.From, ["via"] = m.Mine ? MyName : null
            };
            foreach (var p in own) _ = SendSignal(p, j);
        }

        // ================================================================ hesap eşitleme

        /// <summary>Bu cihazın hesap bilgisini (anahtar, cihazlar, kişiler, gruplar, sohbetler) kendi cihazıma gönderir.</summary>
        public async Task SyncAccountAsync(Peer target, bool reply, byte[] key = null)
        {
            var state = OnUi(() => BuildAccountState(reply));
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(90));
                await SendAsync(target, new[] { new SendItem { Sig = state } }, null, cts.Token, log: false, key: key);
            }
            catch (Exception ex) { OnUi(() => Error?.Invoke($"{target.Name} ile hesap eşitlenemedi: {ex.Message}")); }
        }

        JsonObject BuildAccountState(bool reply)
        {
            var ak = AccountKey();
            var devices = new JsonArray(new JsonObject { ["id"] = MyId, ["name"] = MyName });
            foreach (var p in Peers.Where(p => p.Own)) devices.Add(new JsonObject { ["id"] = p.Id, ["name"] = p.Name });
            var contacts = new JsonArray();
            foreach (var p in Peers.Where(p => !p.Own && !p.Ai))
            {
                byte[] k;
                try { k = p.RawKey(); } catch { continue; }
                contacts.Add(new JsonObject
                {
                    ["id"] = p.Id, ["name"] = p.Name, ["key"] = Convert.ToBase64String(k), ["ver"] = p.Ver,
                    ["devices"] = new JsonArray(p.Devices.Select(d => (JsonNode)d).ToArray())
                });
            }
            var groups = new JsonArray();
            foreach (var g in Groups) try { groups.Add(g.ToJson(withKey: true)); } catch { }

            // Sohbet geçmişi: kişiler ve gruplar (kendi cihazlarımla olan yazışmalar hariç), metin ve dosya adları
            var chats = new JsonObject();
            long budget = 3_000_000;
            foreach (var key in Peers.Where(p => !p.Own && !p.Ai).Select(p => p.ChatKey).Concat(Groups.Select(g => g.ChatKey)))
            {
                var arr = new JsonArray();
                foreach (var m in Chats.For(key).Where(m => !m.Failed).TakeLast(200))
                {
                    var text = Clip(m.Text, 4000);
                    budget -= (text?.Length ?? 0) + 120;
                    arr.Add(new JsonObject
                    {
                        ["mid"] = m.Mid, ["mine"] = m.Mine, ["time"] = Ms(m.Time), ["text"] = text,
                        ["file"] = m.FileName, ["from"] = m.From, ["via"] = m.Mine ? (m.Via ?? MyName) : null
                    });
                }
                if (budget < 0) break;
                if (arr.Count > 0) chats[key] = arr;
            }

            return new JsonObject
            {
                ["t"] = "acct", ["reply"] = reply,
                ["ak"] = Convert.ToBase64String(ak), ["akTs"] = Settings.Current.AccountKeyTs,
                ["devices"] = devices, ["contacts"] = contacts, ["groups"] = groups, ["chats"] = chats
            };
        }

        /// <summary>Kendi cihazımdan gelen hesap bilgisini birleştirir; gerekirse yanıtlar ve diğer cihazlarıma yayar.</summary>
        async Task MergeAccountAsync(Peer from, JsonObject j)
        {
            // Birleştirmeden önceki anahtarlar: yanıt ve yayın bunlarla şifrelenir (karşı taraf henüz yenisini bilmiyor)
            var oldKeys = Peers.Where(p => p.Own).ToDictionary(p => p.Id, p => { try { return p.RawKey(); } catch { return null; } });
            var beforeOwn = AccountDeviceIds().ToHashSet();
            bool changed = false;

            // 1) Hesap anahtarı: daha önce oluşturulmuş olan kazanır (eşitlikte küçük olan)
            byte[] theirAk = null;
            try { theirAk = Convert.FromBase64String((string)j["ak"]); } catch { }
            long theirTs = (long?)j["akTs"] ?? 0;
            if (theirAk?.Length != 32) return;
            var s = Settings.Current;
            bool haveMine = !string.IsNullOrEmpty(s.AccountKey);
            var myAk = AccountKey();
            bool adopt = !haveMine || theirTs < s.AccountKeyTs
                         || (theirTs == s.AccountKeyTs && string.CompareOrdinal(Convert.ToBase64String(theirAk), Convert.ToBase64String(myAk)) < 0);
            if (adopt && !theirAk.AsSpan().SequenceEqual(myAk))
            {
                s.AccountKey = Peer.Protect(theirAk);
                s.AccountKeyTs = theirTs;
                Settings.Save();
                myAk = theirAk;
                changed = true;
            }

            // 2) Cihazlar
            foreach (var d in (j["devices"] as JsonArray ?? new JsonArray()).Take(16))
            {
                var id = (string)d?["id"];
                var name = Clip((string)d?["name"], 40) ?? id;
                if (!ValidId(id) || id == MyId) continue;
                var p = Peers.FirstOrDefault(x => x.Id == id);
                if (p == null)
                {
                    Peers.Add(new Peer { Id = id, Name = name, Own = true, Key = Peer.Protect(myAk), PairedAt = DateTime.Now, Ver = ProtoVersion });
                    changed = true;
                }
                else if (!p.Own)
                {
                    // Daha önce kişi olarak eşliydi: artık kendi cihazım
                    Peers.Remove(p);
                    Peers.Add(new Peer { Id = id, Name = name, Own = true, Key = Peer.Protect(myAk), PairedAt = DateTime.Now, Ver = ProtoVersion });
                    changed = true;
                }
            }
            foreach (var p in Peers.Where(p => p.Own)) p.Key = Peer.Protect(myAk);

            // 3) Kişiler (ortak anahtarlarıyla)
            var mine = AccountDeviceIds().ToHashSet();
            foreach (var c in (j["contacts"] as JsonArray ?? new JsonArray()).Take(500))
            {
                var id = (string)c?["id"];
                if (!ValidId(id) || mine.Contains(id)) continue;
                var devs = (c["devices"] as JsonArray)?.Select(x => (string)x).Where(x => ValidId(x) && x != id && !mine.Contains(x)).Distinct().Take(16).ToList() ?? new();
                var existing = Peers.FirstOrDefault(p => !p.Own && (p.Has(id) || devs.Any(p.Has)));
                if (existing != null)
                {
                    var union = existing.Devices.Union(devs).Append(id).Where(x => x != existing.Id).Distinct().ToList();
                    if (union.Count != existing.Devices.Count) { existing.Devices = union; changed = true; }
                    continue;
                }
                byte[] k;
                try { k = Convert.FromBase64String((string)c["key"]); } catch { continue; }
                if (k.Length != 32) continue;
                Peers.Add(new Peer
                {
                    Id = id, Name = Clip((string)c["name"], 40) ?? id, Key = Peer.Protect(k), Devices = devs,
                    Ver = (int?)c["ver"] ?? 0, PairedAt = DateTime.Now
                });
                changed = true;
            }

            // 4) Gruplar
            foreach (var gj in (j["groups"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(200))
                if (MergeGroup(gj, trustedOwner: true) != null) changed = true;

            // 5) Sohbet geçmişi (yalnızca bende de olan sohbetler)
            if (j["chats"] is JsonObject chats)
                foreach (var kv in chats)
                {
                    bool known = kv.Key.StartsWith("g-") ? Groups.Any(g => g.ChatKey == kv.Key) : Peers.Any(p => !p.Own && p.Id == kv.Key);
                    if (!known || kv.Value is not JsonArray arr) continue;
                    foreach (var mj in arr.Take(300))
                    {
                        bool mm = (bool?)mj?["mine"] == true;
                        var m = new ChatMessage
                        {
                            Mid = Clip((string)mj?["mid"], 64), Mine = mm, Text = Clip((string)mj?["text"], 100_000), FileName = Clip((string)mj?["file"], 200),
                            Time = TimeOf(mj, 0), From = mm ? null : Clip((string)mj?["from"], 40), Via = mm ? Clip((string)mj?["via"], 40) : null
                        };
                        if (m.Mid == null || (m.Text == null && m.FileName == null)) continue;
                        if (m.Via == MyName && mm) m.Via = null;
                        Chats.AddUnique(kv.Key, m, notify: false);
                    }
                }

            Save();
            SaveGroups();
            UpdatePresenceSharing();
            AccountChanged?.Invoke();

            // Yanıt: ilk bağlantıda karşı taraf da benim bilgilerimi alsın
            if ((bool?)j["reply"] != true)
                await SyncAccountAsync(from, reply: true, oldKeys.GetValueOrDefault(from.Id));

            // Yeni bir şey öğrendiysem diğer cihazlarıma da yay (onlar da öğrendikleri yeni bir şey olursa yayar; birleşim sonlu)
            if (changed)
                foreach (var p in Peers.Where(p => p.Own && p.Id != from.Id).ToList())
                    _ = SyncAccountAsync(p, reply: true, oldKeys.GetValueOrDefault(p.Id));

            // Cihaz listem değiştiyse kişilere ve gruplara bildir
            if (!beforeOwn.SetEquals(AccountDeviceIds())) AnnounceDevices();
        }

        /// <summary>Kişilerime ve gruplarıma hesabımdaki cihazların listesini bildirir (yeni cihazımdan da yazabileyim diye).</summary>
        public void AnnounceDevices()
        {
            var ids = new JsonArray(AccountDeviceIds().Select(x => (JsonNode)x).ToArray());
            foreach (var p in Peers.Where(p => !p.Own && !p.Ai).ToList())
                _ = SendSignal(p, new JsonObject { ["t"] = "devices", ["ids"] = ids.DeepClone() });

            var me = AccountDeviceIds();
            foreach (var g in Groups.ToList())
            {
                var mem = g.Members.FirstOrDefault(IsMe);
                if (mem != null) { mem.Devices = me.Where(x => x != mem.Id).ToList(); g.Changed(); }
                _ = PostGroup(g, new JsonObject { ["t"] = "gdev", ["ids"] = ids.DeepClone() });
            }
            SaveGroups();
        }

        // ================================================================ gruplar

        async Task<(List<string> ok, List<string> no)> PostGroup(Group g, JsonObject payload)
        {
            if (!CanMail) throw new IOException("Gruplar internet üzerinden (aktarma sunucusu) çalışır; şu an sunucuya bağlı değilsiniz.");
            var to = g.AllDeviceIds.Where(x => x != MyId).ToList();
            if (to.Count == 0) return (new(), new());
            return await relay.PostAsync(to, Envelope.Seal(g.RawKey(), "g", g.Id, payload));
        }

        async Task<string> SendGroupAsync(Group g, List<SendItem> items)
        {
            if (items.Any(i => !i.IsText)) return "Gruplara şimdilik yalnızca metin gönderilebilir.";
            foreach (var it in items) it.Mid ??= ChatMessage.NewMid();
            var rows = items.Select(it => new ChatMessage { Mid = it.Mid, Mine = true, Text = it.Text, Status = "gönderiliyor…" }).ToList();
            foreach (var r in rows) Chats.Add(g.ChatKey, r);
            var missed = new HashSet<string>();
            try
            {
                foreach (var (it, r) in items.Zip(rows))
                {
                    var (ok, no) = await PostGroup(g, new JsonObject
                    {
                        ["t"] = "gmsg", ["mid"] = it.Mid, ["text"] = it.Text, ["time"] = Ms(r.Time), ["name"] = MyName
                    });
                    r.Status = "";
                    foreach (var m in g.Members.Where(m => !IsMe(m) && m.AllIds.All(no.Contains))) missed.Add(m.Name);
                }
                Chats.Touch(g.ChatKey);
                return missed.Count == 0 ? null
                    : $"Şu üyelere ulaşılamadı: {string.Join(", ", missed)} (rantix sürümleri eski olabilir ya da grubu henüz almadılar).";
            }
            catch (Exception ex)
            {
                foreach (var r in rows) { r.Status = "gönderilemedi"; r.Failed = true; }
                return ex.Message;
            }
        }

        /// <summary>Gruptan gelen ileti (gönderen üye ya da kendi cihazım).</summary>
        void HandleGroupPayload(Group g, string from, JsonObject j)
        {
            bool fromMe = IsMine(from);
            var member = g.MemberOf(from);
            switch ((string)j["t"])
            {
                case "gmsg":
                {
                    var m = new ChatMessage
                    {
                        Mid = Clip((string)j["mid"], 64), Mine = fromMe, Text = Clip((string)j["text"], 100_000), Time = TimeOf(j, 0),
                        From = fromMe ? null : member?.Name ?? Clip((string)j["name"], 40),
                        Via = fromMe ? OwnDeviceName(from) : null
                    };
                    if (string.IsNullOrEmpty(m.Text) || !Chats.AddUnique(g.ChatKey, m)) return;
                    if (!fromMe) GroupMessage?.Invoke(g, m);
                    return;
                }
                case "gleave":
                    if (fromMe) { RemoveGroupLocal(g); return; }
                    if (member == null) return;
                    g.Members.Remove(member);
                    if (g.Owner != null && member.Has(g.Owner)) g.Owner = g.Members.FirstOrDefault()?.Id;
                    g.Changed();
                    SaveGroups();
                    UpdatePresenceSharing();
                    Chats.AddUnique(g.ChatKey, new ChatMessage { Mid = ChatMessage.NewMid(), From = "rantix", Text = $"{member.Name} gruptan ayrıldı." });
                    return;
                case "gdev":
                    if (member == null || fromMe) return;
                    var ids = (j["ids"] as JsonArray)?.Select(x => (string)x).Where(ValidId).Distinct().Take(16).ToList();
                    if (ids == null || !ids.Contains(from)) return;
                    member.Devices = ids.Where(x => x != member.Id).ToList();
                    g.Changed();
                    SaveGroups();
                    UpdatePresenceSharing();
                    return;
                case "group":
                    // Kurucunun güncellemesi (üye ekleme) grup kanalından da gelebilir
                    if (j["group"] is JsonObject gj && (fromMe || (g.Owner != null && g.Members.FirstOrDefault(x => x.Has(g.Owner))?.Has(from) == true)))
                        MergeGroup(gj, trustedOwner: true);
                    return;
            }
        }

        /// <summary>Bir kişiden ya da kendi cihazımdan gelen grup tanımı (davet ya da güncelleme).</summary>
        void HandleGroupDescriptor(Peer sender, string from, JsonObject gj)
        {
            var id = (string)gj["id"];
            var existing = Groups.FirstOrDefault(g => g.Id == id);
            if (sender.Own) { MergeGroup(gj, trustedOwner: true); return; }

            if (existing == null)
            {
                // Davet: ben üye olmalıyım, gönderen de üye olmalı
                var g = MergeGroup(gj, trustedOwner: true, requireSender: sender);
                if (g != null) GroupJoined?.Invoke(g, sender.Name);
                return;
            }
            // Güncelleme: yalnızca kurucudan
            bool fromOwner = existing.Owner != null && (sender.Has(existing.Owner) || existing.Members.FirstOrDefault(m => m.Has(existing.Owner))?.AllIds.Any(sender.Has) == true);
            if (fromOwner) MergeGroup(gj, trustedOwner: true);
        }

        /// <summary>Grup tanımını ekler ya da günceller. Değişiklik olduysa grubu, yoksa null döndürür.</summary>
        Group MergeGroup(JsonObject gj, bool trustedOwner, Peer requireSender = null)
        {
            var id = (string)gj["id"];
            if (id == null || id.Length is < 8 or > 32 || !id.All(Uri.IsHexDigit)) return null;
            var members = (gj["members"] as JsonArray)?.Select(GroupMember.FromJson).Where(m => m != null).GroupBy(m => m.Id).Select(x => x.First()).Take(64).ToList();
            if (members == null || members.Count == 0) return null;
            var name = Clip((string)gj["name"], 60);
            if (string.IsNullOrWhiteSpace(name)) name = "Grup";
            var owner = (string)gj["owner"];

            var existing = Groups.FirstOrDefault(g => g.Id == id);
            if (existing == null)
            {
                if (!members.Any(IsMe)) return null;
                if (requireSender != null && !members.Any(m => m.AllIds.Any(requireSender.Has))) return null;
                byte[] key;
                try { key = Convert.FromBase64String((string)gj["key"]); } catch { return null; }
                if (key.Length != 32) return null;
                var g = new Group { Id = id, Name = name, Owner = ValidId(owner) ? owner : members[0].Id, Members = members, Key = Group.Protect(key) };
                Groups.Add(g);
                SaveGroups();
                UpdatePresenceSharing();
                return g;
            }
            if (!trustedOwner) return null;

            // Güncelleme: cihaz listelerini birleştir (üyeler kendi cihazlarını "gdev" ile bildirir)
            bool changed = existing.Name != name;
            existing.Name = name;
            foreach (var m in members)
            {
                var old = existing.Members.FirstOrDefault(x => x.Id == m.Id);
                if (old != null) m.Devices = m.Devices.Union(old.Devices).Where(x => x != m.Id).Distinct().ToList();
            }
            if (!members.Select(m => m.Id).ToHashSet().SetEquals(existing.Members.Select(m => m.Id))) changed = true;
            existing.Members = members;
            if (ValidId(owner)) existing.Owner = owner;
            if (!members.Any(IsMe)) { RemoveGroupLocal(existing); return existing; }
            existing.Changed();
            SaveGroups();
            UpdatePresenceSharing();
            return changed ? existing : null;
        }

        void RemoveGroupLocal(Group g)
        {
            Groups.Remove(g);
            Chats.Clear(g.ChatKey);
            SaveGroups();
            UpdatePresenceSharing();
        }

        GroupMember MemberFor(Peer p) => new() { Id = p.Id, Name = p.Name, Devices = p.Devices.ToList() };

        /// <summary>Grup kurar ve seçilen kişilere davet gönderir. Dönen: (grup, uyarı ya da null).</summary>
        public async Task<(Group, string)> CreateGroupAsync(string name, IList<Peer> contacts)
        {
            if (!CanMail) throw new InvalidOperationException("Gruplar internet üzerinden (aktarma sunucusu) çalışır; şu an sunucuya bağlı değilsiniz.");
            var me = new GroupMember { Id = MyId, Name = MyName, Devices = AccountDeviceIds().Where(x => x != MyId).ToList() };
            var g = new Group
            {
                Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(),
                Name = string.IsNullOrWhiteSpace(name) ? "Grup" : Clip(name.Trim(), 60),
                Owner = MyId, Key = Group.Protect(RandomNumberGenerator.GetBytes(32)),
                Members = new List<GroupMember> { me }.Concat(contacts.Where(c => !c.Own).Select(MemberFor)).ToList()
            };
            Groups.Add(g);
            SaveGroups();
            UpdatePresenceSharing();
            Chats.Add(g.ChatKey, new ChatMessage { From = "rantix", Text = $"Grup kuruldu: {string.Join(", ", g.Members.Select(m => m.Name))}" });
            var warn = await Distribute(g, contacts);
            return (g, warn);
        }

        /// <summary>Kurucu gruba yeni kişiler ekler; tanım bütün üyelere yeniden gönderilir.</summary>
        public async Task<string> AddMembersAsync(Group g, IList<Peer> contacts)
        {
            var add = contacts.Where(c => !c.Own && !g.Members.Any(m => m.AllIds.Any(c.Has))).ToList();
            if (add.Count == 0) return null;
            g.Members.AddRange(add.Select(MemberFor));
            g.Changed();
            SaveGroups();
            UpdatePresenceSharing();
            Chats.Add(g.ChatKey, new ChatMessage { From = "rantix", Text = $"Eklendi: {string.Join(", ", add.Select(a => a.Name))}" });
            var targets = Peers.Where(p => !p.Own && g.Members.Any(m => m.AllIds.Any(p.Has))).ToList();
            return await Distribute(g, targets);
        }

        /// <summary>Grup tanımını (anahtar dahil) kişilere ve kendi cihazlarıma eşli kanallardan gönderir.</summary>
        async Task<string> Distribute(Group g, IEnumerable<Peer> contacts)
        {
            var payload = new JsonObject { ["t"] = "group", ["group"] = g.ToJson(withKey: true) };
            var failed = new List<string>();
            foreach (var c in contacts.Where(c => !c.Own))
                if (!await SendSignal(c, (JsonObject)payload.DeepClone())) failed.Add(c.Name);
            foreach (var p in Peers.Where(p => p.Own).ToList())
                _ = SendSignal(p, (JsonObject)payload.DeepClone());
            return failed.Count == 0 ? null
                : $"Davet şunlara ulaşmadı: {string.Join(", ", failed)}. Çevrimiçi olduklarında grup üzerinden tekrar eklemeyi deneyin (rantix v4 gerekir).";
        }

        /// <summary>Gruptan ayrılır (diğer üyelere ve cihazlarıma bildirir) ve grubu bu bilgisayardan siler.</summary>
        public async Task LeaveGroupAsync(Group g)
        {
            try { await PostGroup(g, new JsonObject { ["t"] = "gleave" }); } catch { }
            RemoveGroupLocal(g);
        }

        /// <summary>Kurucu ben miyim (ya da hesabımdaki bir cihaz mı)?</summary>
        public bool IsOwner(Group g) => g.Owner != null && (IsMine(g.Owner) || g.Members.FirstOrDefault(m => m.Has(g.Owner)) is GroupMember om && IsMe(om));
    }
}
