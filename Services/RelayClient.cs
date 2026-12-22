using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Rantix
{
    /// <summary>
    /// Aktarma sunucusuna bağlı kalır; farklı ağdaki bilgisayarlarla bağlantıyı sunucu üzerinden kurar.
    /// Sunucu yalnızca şifreli baytları taşır.
    /// </summary>
    public class RelayClient
    {
        readonly Uri baseUri;
        readonly string id, secret;
        readonly CancellationTokenSource stop = new();

        /// <summary>Gelen bağlantı (boru). Akış işlendikten sonra kapatılmalı.</summary>
        public event Func<Stream, Task> Incoming;
        public event Action StatusChanged;

        /// <summary>Eşli bir bilgisayarın durumu değişti (kimlik, çevrimiçi mi, "active" | "idle" | null).</summary>
        /// <summary>id, çevrimiçi mi, durum ("active"/"idle"), bu bilgisayara şifrelenmiş etkinlik (yoksa null).</summary>
        public event Action<string, bool, string, string> Presence;

        public bool Connected { get; private set; }

        /// <summary>Sunucu posta kutusunu destekliyor (v2). Eski sunucuda gruplar ve çevrimdışı iletim çalışmaz.</summary>
        public bool Mailbox { get; private set; }

        /// <summary>Posta kutusundan ileti geldi (gönderen kimlik, kutu kimliği, zaman (ms), şifreli veri). İşlendikten sonra Ack çağrılmalı.</summary>
        public event Action<string, string, long, string> Mail;

        /// <summary>Sunucu yöneticisi bu bilgisayarın verilen kimlikle eşleşmesini başlattı (kimlik, jeton).
        /// Jeton varsa karşı taraf da haberdardır ve sormadan kabul eder; yoksa (eski sunucu) karşı taraf onaylar.</summary>
        public event Action<string, string> AdminPair;
        /// <summary>Yönetici eşlemesi: bu kimlikten bu jetonla gelecek eşleme isteğini sormadan kabul et.</summary>
        public event Action<string, string> AdminExpect;

        /// <summary>Yönetici eşlemesinin sonucunu sunucuya bildirir (başarılıysa sunucudaki bekleyen kayıt silinir).</summary>
        public void AdminPairDone(string peer, bool ok, string error) =>
            _ = SendControl(new JsonObject { ["t"] = "admin-pair-done", ["peer"] = peer, ["ok"] = ok, ["error"] = error }.ToJsonString());

        string allowJson = "{\"t\":\"allow\",\"ids\":[]}";
        readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<JsonNode>> sends = new();

        /// <summary>Kimlerden ileti kabul edileceği (sunucuda saklanır, çevrimdışıyken de geçerli).</summary>
        public void SetAllow(System.Collections.Generic.IEnumerable<string> ids)
        {
            var j = new JsonObject { ["t"] = "allow", ["ids"] = new JsonArray(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(ids, i => (JsonNode)i))) }.ToJsonString();
            if (j == allowJson) return;
            allowJson = j;
            _ = SendControl(allowJson);
        }

        /// <summary>
        /// Şifreli iletiyi alıcılara bırakır (çevrimdışı olanlar bağlanınca alır).
        /// Dönen: (kabul edenler, kabul etmeyenler). Sunucuya bağlı değilse ya da posta kutusu yoksa IOException.
        /// </summary>
        public async Task<(System.Collections.Generic.List<string> ok, System.Collections.Generic.List<string> no)> PostAsync(System.Collections.Generic.IEnumerable<string> to, string data)
        {
            if (!Connected || !Mailbox) throw new IOException("Aktarma sunucusuna bağlı değil.");
            var reference = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
            sends[reference] = tcs;
            try
            {
                var msg = new JsonObject
                {
                    ["t"] = "send", ["ref"] = reference, ["data"] = data,
                    ["to"] = new JsonArray(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(to, i => (JsonNode)i)))
                };
                if (!await SendControl(msg.ToJsonString())) throw new IOException("Aktarma sunucusuna gönderilemedi.");
                var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(12)));
                if (done != tcs.Task) throw new IOException("Aktarma sunucusu yanıt vermedi.");
                var r = tcs.Task.Result;
                if ((string)r["error"] != null) throw new IOException("Aktarma sunucusu iletiyi reddetti (çok büyük ya da çok sık).");
                static System.Collections.Generic.List<string> L(JsonNode a) =>
                    (a as JsonArray)?.Select(x => (string)x).ToList() ?? new System.Collections.Generic.List<string>();
                return (L(r["ok"]), L(r["no"]));
            }
            finally { sends.TryRemove(reference, out _); }
        }

        static readonly System.Net.Http.HttpClient aiHttp = new() { Timeout = TimeSpan.FromSeconds(90) };

        /// <summary>Gizli asistan: mesaj dizisini relay'in /ai/chat ucuna iletir, yanıt metnini döndürür.
        /// Bu yol uçtan uca şifreli DEĞİLDİR; metin sunucuya düz gider. Hata kodunu IOException ile fırlatır.</summary>
        public async Task<string> AiChatAsync(JsonArray messages, CancellationToken ct = default)
        {
            var scheme = baseUri.Scheme == "wss" ? "https" : "http";
            var url = $"{scheme}://{baseUri.Authority}/ai/chat";
            using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, url);
            req.Headers.TryAddWithoutValidation("X-Rantix-Id", id);
            req.Headers.TryAddWithoutValidation("X-Rantix-Secret", secret);
            req.Content = new System.Net.Http.StringContent(
                new JsonObject { ["messages"] = messages }.ToJsonString(),
                System.Text.Encoding.UTF8, "application/json");
            using var resp = await aiHttp.SendAsync(req, ct);
            var txt = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                string err = null; try { err = (string)JsonNode.Parse(txt)?["error"]; } catch { }
                throw new IOException(err ?? ("ai-http-" + (int)resp.StatusCode));
            }
            var reply = (string)JsonNode.Parse(txt)?["reply"];
            if (string.IsNullOrWhiteSpace(reply)) throw new IOException("ai-empty");
            return reply;
        }

        public void Ack(System.Collections.Generic.IEnumerable<string> qs) =>
            _ = SendControl(new JsonObject { ["t"] = "ack", ["q"] = new JsonArray(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(qs, i => (JsonNode)i))) }.ToJsonString());

        ClientWebSocket control;
        readonly SemaphoreSlim sendLock = new(1, 1);
        string watchJson = "{\"t\":\"watch\",\"ids\":[]}";
        string stateJson = "{\"t\":\"state\",\"s\":\"active\"}";
        string actJson = "{\"t\":\"act\",\"to\":{}}";

        /// <summary>Etkinliği gönderir: izleyici kimliği → o izleyicinin anahtarıyla şifrelenmiş parça.</summary>
        public void SetActivity(System.Collections.Generic.IDictionary<string, string> blobs)
        {
            var to = new JsonObject();
            foreach (var kv in blobs) to[kv.Key] = kv.Value;
            actJson = new JsonObject { ["t"] = "act", ["to"] = to }.ToJsonString();
            _ = SendControl(actJson);
        }

        /// <summary>Durumu izlenecek (ve durumumuzu görecek) kimlikler.</summary>
        public void SetWatch(System.Collections.Generic.IEnumerable<string> ids)
        {
            watchJson = new JsonObject { ["t"] = "watch", ["ids"] = new JsonArray(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(ids, i => (JsonNode)i))) }.ToJsonString();
            _ = SendControl(watchJson);
        }

        public void SetState(bool idle)
        {
            stateJson = new JsonObject { ["t"] = "state", ["s"] = idle ? "idle" : "active" }.ToJsonString();
            _ = SendControl(stateJson);
        }

        async Task<bool> SendControl(string json)
        {
            var ws = control;
            if (ws == null || ws.State != WebSocketState.Open) return false;
            await sendLock.WaitAsync();
            try { await ws.SendAsync(System.Text.Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, stop.Token); return true; }
            catch { return false; }
            finally { sendLock.Release(); }
        }
        public string Host => baseUri.Host;

        public RelayClient(string url, string id, string secret)
        {
            var u = url.Trim().TrimEnd('/');
            if (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) u = "wss://" + u[8..];
            else if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) u = "ws://" + u[7..];
            else if (!u.StartsWith("ws", StringComparison.OrdinalIgnoreCase)) u = "wss://" + u;
            baseUri = new Uri(u + "/");
            this.id = id;
            this.secret = secret;
        }

        public void Start() => _ = ControlLoop();

        public void Stop() { try { stop.Cancel(); } catch { } }

        ClientWebSocket NewSocket()
        {
            var ws = new ClientWebSocket();
            ws.Options.SetRequestHeader("X-Rantix-Id", id);
            ws.Options.SetRequestHeader("X-Rantix-Secret", secret);
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            ws.Options.CollectHttpResponseDetails = true;
            return ws;
        }

        void SetConnected(bool v)
        {
            if (Connected == v) return;
            Connected = v;
            StatusChanged?.Invoke();
        }

        async Task ControlLoop()
        {
            int delay = 2;
            while (!stop.IsCancellationRequested)
            {
                using (var ws = NewSocket())
                {
                    try
                    {
                        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                        {
                            cts.CancelAfter(15000);
                            await ws.ConnectAsync(new Uri(baseUri, "control"), cts.Token);
                        }
                        control = ws;
                        Mailbox = false;
                        await SendControl(stateJson);
                        await SendControl(allowJson);
                        await SendControl(watchJson);
                        await SendControl(actJson);
                        delay = 2;
                        var buf = new byte[16 * 1024];
                        var msg = new MemoryStream();
                        bool announced = false;
                        while (ws.State == WebSocketState.Open)
                        {
                            var r = await ws.ReceiveAsync(buf, stop.Token);
                            if (r.MessageType == WebSocketMessageType.Close) break;
                            if (r.MessageType != WebSocketMessageType.Text) continue;
                            if (msg.Length + r.Count > 512 * 1024) { msg.SetLength(0); continue; }
                            msg.Write(buf, 0, r.Count);
                            if (!r.EndOfMessage) continue;
                            try
                            {
                                var j = JsonNode.Parse(msg.GetBuffer().AsSpan(0, (int)msg.Length));
                                var t = (string)j?["t"];
                                if (t == "hello")
                                {
                                    Mailbox = (bool?)j["mbox"] == true;
                                    announced = true;
                                    SetConnected(true);
                                }
                                else if (t == "incoming") _ = Task.Run(() => Accept((string)j["pipe"]));
                                else if (t == "presence") Presence?.Invoke((string)j["id"], (bool?)j["online"] == true, (string)j["state"], (string)j["act"]);
                                else if (t == "sent" && (string)j["ref"] is string rf && sends.TryGetValue(rf, out var tcs)) tcs.TrySetResult(j);
                                else if (t == "admin-pair") AdminPair?.Invoke((string)j["peer"], (string)j["tok"]);
                                else if (t == "admin-expect") AdminExpect?.Invoke((string)j["peer"], (string)j["tok"]);
                                else if (t == "msg") Mail?.Invoke((string)j["from"], (string)j["q"], (long?)j["ts"] ?? 0, (string)j["data"]);
                            }
                            catch { }
                            msg.SetLength(0);
                            if (!announced) { announced = true; SetConnected(true); }
                        }
                    }
                    catch { }
                    control = null;
                }
                SetConnected(false);
                try { await Task.Delay(TimeSpan.FromSeconds(delay), stop.Token); } catch { return; }
                delay = Math.Min(delay * 2, 30);
            }
        }

        async Task Accept(string pipe)
        {
            if (string.IsNullOrEmpty(pipe) || pipe.Length > 64) return;
            var ws = NewSocket();
            try
            {
                using var cts = new CancellationTokenSource(15000);
                await ws.ConnectAsync(new Uri(baseUri, "pipe/" + Uri.EscapeDataString(pipe)), cts.Token);
            }
            catch { ws.Dispose(); return; }
            await using var s = new WsStream(ws);
            try { if (Incoming != null) await Incoming(s); } catch { }
        }

        /// <summary>Hedef kimliğe sunucu üzerinden bağlanır.</summary>
        public async Task<Stream> DialAsync(string to, CancellationToken ct)
        {
            var ws = NewSocket();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(15000);
                await ws.ConnectAsync(new Uri(baseUri, "dial?to=" + Uri.EscapeDataString(to)), cts.Token);
                return new WsStream(ws);
            }
            catch (Exception ex)
            {
                var code = ws.HttpStatusCode;
                ws.Dispose();
                if (code == HttpStatusCode.NotFound) throw new PeerOfflineException();
                if (code == HttpStatusCode.Forbidden) throw new IOException("Sunucu bu PC ID'yi başka bir bilgisayara ait sayıyor.");
                if (code == HttpStatusCode.TooManyRequests) throw new IOException("Sunucuda çok fazla açık aktarım var, biraz sonra deneyin.");
                throw new IOException("Aktarma sunucusuna bağlanılamadı: " + ex.Message);
            }
        }
    }

    public class PeerOfflineException : IOException
    {
        public PeerOfflineException() : base("Karşı bilgisayar çevrimiçi değil.") { }
    }

    /// <summary>WebSocket üzerinde sıradan bir Stream (ikili iletiler, sınırlar önemsiz).</summary>
    public sealed class WsStream : Stream
    {
        readonly WebSocket ws;
        bool eof;

        public WsStream(WebSocket ws) => this.ws = ws;

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (buffer.Length == 0) return 0;
            while (!eof)
            {
                ValueWebSocketReceiveResult r;
                try { r = await ws.ReceiveAsync(buffer, ct); }
                catch (WebSocketException) { eof = true; return 0; }
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    eof = true;
                    try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch { }
                    return 0;
                }
                if (r.Count > 0) return r.Count;
            }
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            try { await ws.SendAsync(buffer, WebSocketMessageType.Binary, true, ct); }
            catch (WebSocketException ex) { throw new IOException("Bağlantı koptu.", ex); }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count, default).GetAwaiter().GetResult();

        public override async ValueTask DisposeAsync()
        {
            try
            {
                if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                {
                    using var cts = new CancellationTokenSource(2000);
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token);
                }
            }
            catch { }
            ws.Dispose();
            GC.SuppressFinalize(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    if (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived)
                    {
                        using var cts = new CancellationTokenSource(2000);
                        ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token).GetAwaiter().GetResult();
                    }
                }
                catch { }
                ws.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
