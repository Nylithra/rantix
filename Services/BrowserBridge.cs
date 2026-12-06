using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Rantix
{
    /// <summary>
    /// rantix tarayıcı eklentisiyle konuşan küçük WebSocket sunucusu (yalnızca 127.0.0.1).
    /// Eklenti bağlanınca ilk mesajda gizli anahtarı gönderir; anahtar tutmazsa bağlantı kapatılır.
    ///
    /// Eklenti → rantix
    ///   {"type":"hello","token":"…","browser":"Opera"}
    ///   {"type":"tabs","tabs":[{"id":12,"title":"…","url":"…","audible":true}]}
    ///   {"type":"related","tabId":12,"videoId":"…","items":[{"id":"…","title":"…","channel":"…"}]}
    ///   {"type":"done","req":3,"ok":true}
    /// rantix → eklenti
    ///   {"type":"navigate","req":3,"tabId":12,"url":"https://www.youtube.com/watch?v=…"}
    /// </summary>
    public static class BrowserBridge
    {
        public class Tab
        {
            public int Id;
            public string Title, Url, VideoId;
            public bool Audible;
            public List<Suggestion> Related = new();

            /// <summary>Sekmede şu an açık olan videonun önerileri (önceki videoya aitse boş).</summary>
            public List<Suggestion> CurrentRelated
            {
                get
                {
                    var m = System.Text.RegularExpressions.Regex.Match(Url ?? "", @"[?&]v=([\w-]+)");
                    return m.Success && m.Groups[1].Value == VideoId ? Related : new();
                }
            }
        }

        class Client
        {
            public TcpClient Tcp;
            public NetworkStream Stream;
            public string Browser;
            public readonly SemaphoreSlim WriteLock = new(1, 1);
            public readonly ConcurrentDictionary<int, Tab> Tabs = new();
        }

        static TcpListener listener;
        static readonly List<Client> clients = new();
        static readonly ConcurrentDictionary<int, TaskCompletionSource<bool>> pending = new();
        static int reqSeq;

        /// <summary>Bağlı eklenti var mı / hangi tarayıcı.</summary>
        public static bool Connected { get { lock (clients) return clients.Count > 0; } }
        public static string BrowserNames { get { lock (clients) return string.Join(", ", clients.Select(c => c.Browser).Distinct()); } }

        /// <summary>Bağlantı kuruldu/koptu ya da sekme/öneri bilgisi değişti (arka plan iş parçacığından).</summary>
        public static event Action Changed;

        public static string ExtensionDir => Path.Combine(Settings.Dir, "extension");

        public static bool Start()
        {
            EnsureToken();
            // Eklenti daha önce kurulduysa dosyalarını bu sürümünkiyle tazele (tarayıcı yeniden başlayınca yeni hali yüklenir)
            try { if (File.Exists(Path.Combine(ExtensionDir, "manifest.json"))) WriteExtension(); } catch { }
            try
            {
                listener = new TcpListener(IPAddress.Loopback, Settings.Current.BridgePort);
                listener.Start();
                _ = Loop();
                return true;
            }
            catch { return false; }
        }

        static void EnsureToken()
        {
            if (!string.IsNullOrEmpty(Settings.Current.BridgeToken)) return;
            Settings.Current.BridgeToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            Settings.Save();
        }

        /// <summary>Gömülü eklenti dosyalarını AppData\rantix\extension'a yazar (port + anahtar config.json'a).</summary>
        public static string WriteExtension(string dir = null)
        {
            EnsureToken();
            dir ??= ExtensionDir;
            Directory.CreateDirectory(dir);
            var asm = typeof(BrowserBridge).Assembly;
            foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("ext/") || n.StartsWith("ext\\")))
            {
                var rel = name[4..].Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                var path = Path.Combine(dir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var src = asm.GetManifestResourceStream(name)!;
                using var dst = File.Create(path);
                src.CopyTo(dst);
            }
            File.WriteAllText(Path.Combine(dir, "config.json"),
                JsonSerializer.Serialize(new { port = Settings.Current.BridgePort, token = Settings.Current.BridgeToken }));
            return dir;
        }

        // ------------------------------------------------------------------ sorgular

        /// <summary>Bağlı tarayıcılardaki sekmeler.</summary>
        public static List<Tab> Tabs()
        {
            lock (clients) return clients.SelectMany(c => c.Tabs.Values).ToList();
        }

        /// <summary>
        /// Windows'un bildirdiği çalan medya başlığına karşılık gelen sekme: önce ses çıkaran ve başlığı tutan,
        /// sonra başlığı tutan, sonra tek ses çıkaran sekme.
        /// </summary>
        public static Tab FindPlaying(string mediaTitle)
        {
            var tabs = Tabs();
            var want = Norm(mediaTitle);
            bool Match(Tab t) => want.Length >= 3 && Norm(t.Title).Contains(want);
            return tabs.FirstOrDefault(t => t.Audible && Match(t))
                ?? tabs.FirstOrDefault(Match)
                ?? (tabs.Count(t => t.Audible) == 1 ? tabs.First(t => t.Audible) : null);
        }

        /// <summary>Sekmeyi adrese götürür (sekme öne gelmez). Eklenti yanıt vermezse false.</summary>
        public static async Task<bool> Navigate(Tab tab, string url)
        {
            Client c;
            lock (clients) c = clients.FirstOrDefault(x => x.Tabs.ContainsKey(tab.Id));
            if (c == null) return false;
            int req = Interlocked.Increment(ref reqSeq);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[req] = tcs;
            try
            {
                await Send(c, new JsonObject { ["type"] = "navigate", ["req"] = req, ["tabId"] = tab.Id, ["url"] = url }.ToJsonString());
                var done = await Task.WhenAny(tcs.Task, Task.Delay(3000));
                return done == tcs.Task && tcs.Task.Result;
            }
            catch { return false; }
            finally { pending.TryRemove(req, out _); }
        }

        // ------------------------------------------------------------------ sunucu

        static async Task Loop()
        {
            while (true)
            {
                TcpClient tcp;
                try { tcp = await listener.AcceptTcpClientAsync(); }
                catch { return; }
                _ = Task.Run(() => Serve(tcp));
            }
        }

        static async Task Serve(TcpClient tcp)
        {
            var c = new Client { Tcp = tcp };
            bool added = false;
            try
            {
                tcp.NoDelay = true;
                var s = c.Stream = tcp.GetStream();
                if (!await Handshake(s)) return;

                // İlk mesaj 5 sn içinde doğru anahtarla "hello" olmalı
                var helloTask = ReadMessage(s);
                if (await Task.WhenAny(helloTask, Task.Delay(5000)) != helloTask) return;
                var hello = Parse(helloTask.Result);
                if ((string)hello?["type"] != "hello" || !FixedEquals((string)hello?["token"], Settings.Current.BridgeToken)) return;
                c.Browser = ((string)hello["browser"] ?? "Tarayıcı").Trim();
                lock (clients) clients.Add(c);
                added = true;
                await Send(c, "{\"type\":\"welcome\"}");
                Changed?.Invoke();

                while (true)
                {
                    var msg = await ReadMessage(s);
                    if (msg == null) break;
                    Handle(c, Parse(msg));
                }
            }
            catch { }
            finally
            {
                if (added) { lock (clients) clients.Remove(c); Changed?.Invoke(); }
                try { tcp.Close(); } catch { }
            }
        }

        static void Handle(Client c, JsonNode m)
        {
            switch ((string)m?["type"])
            {
                case "tabs":
                    var seen = new HashSet<int>();
                    foreach (var t in m["tabs"]?.AsArray() ?? new JsonArray())
                    {
                        int id = (int?)t?["id"] ?? -1;
                        if (id < 0) continue;
                        seen.Add(id);
                        var tab = c.Tabs.GetOrAdd(id, _ => new Tab { Id = id });
                        tab.Title = (string)t["title"];
                        tab.Url = (string)t["url"];
                        tab.Audible = (bool?)t["audible"] ?? false;
                    }
                    foreach (var id in c.Tabs.Keys.Where(k => !seen.Contains(k)).ToList()) c.Tabs.TryRemove(id, out _);
                    Changed?.Invoke();
                    break;

                case "related":
                    int tabId = (int?)m["tabId"] ?? -1;
                    if (tabId < 0) break;
                    var rt = c.Tabs.GetOrAdd(tabId, _ => new Tab { Id = tabId });
                    rt.VideoId = (string)m["videoId"];
                    rt.Related = (m["items"]?.AsArray() ?? new JsonArray())
                        .Select(i => (id: (string)i?["id"], title: (string)i?["title"], ch: (string)i?["channel"]))
                        .Where(i => !string.IsNullOrEmpty(i.id) && !string.IsNullOrEmpty(i.title) && i.id.Length <= 20)
                        .Select(i => new Suggestion
                        {
                            Title = i.title,
                            Artist = string.IsNullOrEmpty(i.ch) ? "YouTube" : i.ch,
                            CoverUrl = $"https://i.ytimg.com/vi/{Uri.EscapeDataString(i.id)}/mqdefault.jpg",
                            VideoId = i.id
                        }).ToList();
                    Changed?.Invoke();
                    break;

                case "done":
                    if ((int?)m["req"] is int req && pending.TryGetValue(req, out var tcs)) tcs.TrySetResult((bool?)m["ok"] ?? false);
                    break;
            }
        }

        static JsonNode Parse(string s) { try { return s == null ? null : JsonNode.Parse(s); } catch { return null; } }

        static bool FixedEquals(string a, string b) =>
            a != null && b != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

        static string Norm(string s) =>
            new string((s ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit).ToArray());

        // ------------------------------------------------------------------ WebSocket (RFC 6455, yalnızca metin)

        static async Task<bool> Handshake(NetworkStream s)
        {
            var buf = new List<byte>();
            var one = new byte[1];
            while (buf.Count < 8192)
            {
                if (await s.ReadAsync(one) == 0) return false;
                buf.Add(one[0]);
                int k = buf.Count;
                if (k >= 4 && buf[k - 4] == '\r' && buf[k - 3] == '\n' && buf[k - 2] == '\r' && buf[k - 1] == '\n') break;
            }
            var lines = Encoding.ASCII.GetString(buf.ToArray()).Split("\r\n");
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                int i = line.IndexOf(':');
                if (i > 0) h[line[..i].Trim()] = line[(i + 1)..].Trim();
            }
            // Yalnızca tarayıcı eklentileri (web sayfaları değil)
            h.TryGetValue("Origin", out var origin);
            bool extOrigin = origin != null && (origin.StartsWith("chrome-extension://") || origin.StartsWith("moz-extension://") || origin.StartsWith("extension://"));
            if (!extOrigin || !h.TryGetValue("Sec-WebSocket-Key", out var key))
            {
                await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                return false;
            }
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await s.WriteAsync(Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n"));
            return true;
        }

        static async Task ReadExact(NetworkStream s, byte[] b, int n)
        {
            int r = 0;
            while (r < n)
            {
                int k = await s.ReadAsync(b.AsMemory(r, n - r));
                if (k == 0) throw new IOException("kapandı");
                r += k;
            }
        }

        /// <summary>Bir metin mesajı okur (parçalı çerçeveleri birleştirir, ping'e pong verir). Kapanınca null.</summary>
        static async Task<string> ReadMessage(NetworkStream s)
        {
            var msg = new MemoryStream();
            var hdr = new byte[2];
            while (true)
            {
                await ReadExact(s, hdr, 2);
                bool fin = (hdr[0] & 0x80) != 0;
                int op = hdr[0] & 0x0F;
                bool masked = (hdr[1] & 0x80) != 0;
                long len = hdr[1] & 0x7F;
                if (len == 126) { var b = new byte[2]; await ReadExact(s, b, 2); len = (b[0] << 8) | b[1]; }
                else if (len == 127) { var b = new byte[8]; await ReadExact(s, b, 8); len = 0; foreach (var x in b) len = (len << 8) | x; }
                if (len > 4_000_000 || !masked) return null;   // istemci çerçeveleri maskeli olmalı
                var mask = new byte[4];
                await ReadExact(s, mask, 4);
                var data = new byte[len];
                await ReadExact(s, data, (int)len);
                for (int i = 0; i < data.Length; i++) data[i] ^= mask[i % 4];

                if (op == 0x8) return null;                                   // kapat
                if (op == 0x9) { await WriteFrame(s, 0xA, data); continue; }  // ping → pong
                if (op == 0xA) continue;                                      // pong
                msg.Write(data);
                if (msg.Length > 4_000_000) return null;
                if (fin) return Encoding.UTF8.GetString(msg.ToArray());
            }
        }

        static Task Send(Client c, string text) => SendLocked(c, Encoding.UTF8.GetBytes(text));

        static async Task SendLocked(Client c, byte[] data)
        {
            await c.WriteLock.WaitAsync();
            try { await WriteFrame(c.Stream, 0x1, data); }
            finally { c.WriteLock.Release(); }
        }

        static async Task WriteFrame(NetworkStream s, int op, byte[] data)
        {
            var head = new List<byte> { (byte)(0x80 | op) };
            if (data.Length < 126) head.Add((byte)data.Length);
            else if (data.Length <= 0xFFFF) { head.Add(126); head.Add((byte)(data.Length >> 8)); head.Add((byte)data.Length); }
            else { head.Add(127); for (int i = 7; i >= 0; i--) head.Add((byte)((long)data.Length >> (8 * i))); }
            await s.WriteAsync(head.ToArray());
            await s.WriteAsync(data);
        }
    }
}
