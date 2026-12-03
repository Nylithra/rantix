using System;
using System.IO;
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
        public event Action<string, bool, string> Presence;

        public bool Connected { get; private set; }

        ClientWebSocket control;
        readonly SemaphoreSlim sendLock = new(1, 1);
        string watchJson = "{\"t\":\"watch\",\"ids\":[]}";
        string stateJson = "{\"t\":\"state\",\"s\":\"active\"}";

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

        async Task SendControl(string json)
        {
            var ws = control;
            if (ws == null || ws.State != WebSocketState.Open) return;
            await sendLock.WaitAsync();
            try { await ws.SendAsync(System.Text.Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, stop.Token); }
            catch { }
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
                        await SendControl(stateJson);
                        await SendControl(watchJson);
                        SetConnected(true);
                        delay = 2;
                        var buf = new byte[4096];
                        while (ws.State == WebSocketState.Open)
                        {
                            var r = await ws.ReceiveAsync(buf, stop.Token);
                            if (r.MessageType == WebSocketMessageType.Close) break;
                            if (r.MessageType != WebSocketMessageType.Text || !r.EndOfMessage) continue;
                            try
                            {
                                var j = JsonNode.Parse(buf.AsSpan(0, r.Count));
                                var t = (string)j?["t"];
                                if (t == "incoming") _ = Task.Run(() => Accept((string)j["pipe"]));
                                else if (t == "presence") Presence?.Invoke((string)j["id"], (bool?)j["online"] == true, (string)j["state"]);
                            }
                            catch { }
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
