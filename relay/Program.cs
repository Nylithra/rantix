// rantix aktarma sunucusu
// ----------------------------------------------------------------------------
// Farklı ağlardaki rantix bilgisayarlarını buluşturur. Sunucu yalnızca baytları
// iki WebSocket arasında taşır: eşleme ve aktarım uçtan uca şifrelidir (ECDH +
// AES-GCM), sunucu içeriği göremez.
//
//   GET /control            (X-Rantix-Id, X-Rantix-Secret)  → çevrimiçi kalma kanalı
//   GET /dial?to=<id>       (aynı başlıklar)                 → karşı tarafa boru açar
//   GET /pipe/<boru>        (aynı başlıklar, yalnızca hedef) → boruya bağlanır
//
// Çevrimiçi durumu (/control üzerinde):
//   istemci → {"t":"watch","ids":[...]}  eşli bilgisayarların listesi
//   istemci → {"t":"state","s":"active"|"idle"}
//   sunucu  → {"t":"presence","id":..,"online":bool,"state":..}
// Durum yalnızca iki bilgisayar birbirini listelemişse paylaşılır.
//
// Ortam değişkenleri: PORT, DATA_DIR (kimlik kayıtları için), MAX_PIPE_MB.
// ----------------------------------------------------------------------------
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrEmpty(port)) builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

var hub = new Hub(
    Environment.GetEnvironmentVariable("DATA_DIR"),
    long.TryParse(Environment.GetEnvironmentVariable("MAX_PIPE_MB"), out var mb) ? mb * 1024 * 1024 : 4L * 1024 * 1024 * 1024);

app.MapGet("/", () => Results.Text($"rantix relay ok · {hub.Online} çevrimiçi"));

app.Map("/control", async ctx =>
{
    var id = hub.Authenticate(ctx);
    if (id == null) return;
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    await hub.RunControl(id, ws, ctx.RequestAborted);
});

app.Map("/dial", async ctx =>
{
    var id = hub.Authenticate(ctx);
    if (id == null) return;
    var to = ctx.Request.Query["to"].ToString();
    if (!Hub.ValidId(to) || to == id) { ctx.Response.StatusCode = 400; return; }
    if (!hub.IsOnline(to)) { ctx.Response.StatusCode = 404; return; }
    if (!hub.CanOpenPipe(id)) { ctx.Response.StatusCode = 429; return; }
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    await hub.RunDial(id, to, ws, ctx.RequestAborted);
});

app.Map("/pipe/{pid}", async (HttpContext ctx, string pid) =>
{
    var id = hub.Authenticate(ctx);
    if (id == null) return;
    var pipe = hub.TakePipe(pid, id);
    if (pipe == null) { ctx.Response.StatusCode = 404; return; }
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    pipe.Attach(ws);
    await pipe.Done;
});

app.Run();

// ============================================================================

sealed class Hub
{
    const int MaxPipesPerId = 4, MaxPipesTotal = 300;
    static readonly Regex IdRx = new(@"^\d{9}$");

    readonly ConcurrentDictionary<string, Control> online = new();
    readonly ConcurrentDictionary<string, string> claims = new();   // kimlik → SHA256(gizli anahtar)
    readonly ConcurrentDictionary<string, Pipe> waiting = new();
    readonly ConcurrentDictionary<string, int> pipesPer = new();
    readonly string claimsFile;
    readonly long maxPipeBytes;
    int pipesTotal;

    public Hub(string dataDir, long maxPipeBytes)
    {
        this.maxPipeBytes = maxPipeBytes;
        if (!string.IsNullOrEmpty(dataDir))
        {
            Directory.CreateDirectory(dataDir);
            claimsFile = Path.Combine(dataDir, "claims.json");
            try
            {
                if (File.Exists(claimsFile))
                    foreach (var kv in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(claimsFile)))
                        claims[kv.Key] = kv.Value;
            }
            catch { }
        }
    }

    public int Online => online.Count;
    public static bool ValidId(string id) => id != null && IdRx.IsMatch(id);
    public bool IsOnline(string id) => online.ContainsKey(id);

    /// <summary>Kimliği ilk kullanan gizli anahtarı da sahiplenir; sonradan başka anahtarla gelen reddedilir.</summary>
    public string Authenticate(HttpContext ctx)
    {
        var id = ctx.Request.Headers["X-Rantix-Id"].ToString();
        var secret = ctx.Request.Headers["X-Rantix-Secret"].ToString();
        if (!ValidId(id) || secret.Length < 32 || secret.Length > 128) { ctx.Response.StatusCode = 401; return null; }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
        if (claims.TryAdd(id, hash) && claimsFile != null) SaveClaims();
        var owner = claims[id];
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(owner), Encoding.ASCII.GetBytes(hash)))
        {
            ctx.Response.StatusCode = 403;
            return null;
        }
        return id;
    }

    readonly object saveLock = new();
    void SaveClaims()
    {
        lock (saveLock)
        {
            try { File.WriteAllText(claimsFile, JsonSerializer.Serialize(claims)); } catch { }
        }
    }

    // ------------------------------------------------------------ çevrimiçi kanal

    sealed class Control
    {
        public WebSocket Ws;
        public readonly SemaphoreSlim SendLock = new(1, 1);
        /// <summary>Durumunu görmek istediği (eşli) kimlikler. Durum yalnızca iki taraf birbirini izliyorsa paylaşılır.</summary>
        public volatile HashSet<string> Watch = new();
        public volatile string State = "active";
    }

    const int MaxWatch = 256;

    public async Task RunControl(string id, WebSocket ws, CancellationToken ct)
    {
        var me = new Control { Ws = ws };
        if (online.TryGetValue(id, out var old))
            try { old.Ws.Abort(); } catch { }
        online[id] = me;
        try
        {
            await Send(me, new { t = "hello" });
            var buf = new byte[4096];
            var msg = new MemoryStream();
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) break;
                if (r.MessageType != WebSocketMessageType.Text) continue;
                if (msg.Length + r.Count > 32 * 1024) { msg.SetLength(0); continue; }
                msg.Write(buf, 0, r.Count);
                if (!r.EndOfMessage) continue;
                try { await HandleControl(id, me, msg.ToArray()); } catch { }
                msg.SetLength(0);
            }
        }
        catch { }
        finally
        {
            online.TryRemove(new KeyValuePair<string, Control>(id, me));
            try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch { }
            // Bu kimliği izleyenlere yeni durumu bildir (başka bağlantıyla yeniden geldiyse "çevrimiçi" kalır)
            foreach (var w in me.Watch) _ = NotifyPresence(w, id);
        }
    }

    async Task HandleControl(string id, Control me, byte[] data)
    {
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;
        var t = root.TryGetProperty("t", out var tp) ? tp.GetString() : null;
        if (t == "watch" && root.TryGetProperty("ids", out var ids) && ids.ValueKind == JsonValueKind.Array)
        {
            var set = new HashSet<string>();
            foreach (var e in ids.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String && ValidId(e.GetString()) && e.GetString() != id && set.Count < MaxWatch)
                    set.Add(e.GetString());
            var before = me.Watch;
            me.Watch = set;
            // Değişen her ilişki için iki tarafa da güncel durumu gönder
            foreach (var other in set.Union(before))
            {
                await NotifyPresence(id, other);
                await NotifyPresence(other, id);
            }
        }
        else if (t == "state" && root.TryGetProperty("s", out var sp))
        {
            var s = sp.GetString() == "idle" ? "idle" : "active";
            if (s == me.State) return;
            me.State = s;
            foreach (var w in me.Watch) await NotifyPresence(w, id);
        }
    }

    /// <summary>İki taraf da çevrimiçi ve birbirini izliyor mu (yani birbirleriyle eşliler mi).</summary>
    bool Visible(string a, string b, out Control cb) =>
        online.TryGetValue(a, out var ca) & online.TryGetValue(b, out cb)
        && ca.Watch.Contains(b) && cb.Watch.Contains(a);

    /// <summary>viewer çevrimiçiyse ona target'ın durumunu gönderir (eşli değillerse her zaman "çevrimdışı").</summary>
    async Task NotifyPresence(string viewer, string target)
    {
        if (!online.TryGetValue(viewer, out var cv)) return;
        bool vis = Visible(viewer, target, out var ct);
        try { await Send(cv, new { t = "presence", id = target, online = vis, state = vis ? ct.State : null }); }
        catch { }
    }

    static async Task Send(Control c, object msg)
    {
        var b = JsonSerializer.SerializeToUtf8Bytes(msg);
        await c.SendLock.WaitAsync();
        try { await c.Ws.SendAsync(b, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { c.SendLock.Release(); }
    }

    // ------------------------------------------------------------ borular

    public bool CanOpenPipe(string id) =>
        Volatile.Read(ref pipesTotal) < MaxPipesTotal && pipesPer.GetValueOrDefault(id) < MaxPipesPerId;

    public Pipe TakePipe(string pid, string id)
    {
        if (!waiting.TryGetValue(pid, out var p) || p.To != id) return null;
        return waiting.TryRemove(pid, out p) ? p : null;
    }

    public async Task RunDial(string from, string to, WebSocket a, CancellationToken ct)
    {
        var pipe = new Pipe(from, to, maxPipeBytes);
        Interlocked.Increment(ref pipesTotal);
        pipesPer.AddOrUpdate(from, 1, (_, n) => n + 1);
        try
        {
            waiting[pipe.Id] = pipe;
            if (!online.TryGetValue(to, out var target))
            {
                await a.CloseAsync(WebSocketCloseStatus.EndpointUnavailable, "offline", CancellationToken.None);
                return;
            }
            try { await Send(target, new { t = "incoming", pipe = pipe.Id, from }); }
            catch { }

            var b = await Task.WhenAny(pipe.Attached, Task.Delay(TimeSpan.FromSeconds(12), ct)) == pipe.Attached ? pipe.Attached.Result : null;
            if (b == null)
            {
                waiting.TryRemove(pipe.Id, out _);
                pipe.Cancel();
                try { await a.CloseAsync(WebSocketCloseStatus.EndpointUnavailable, "no answer", CancellationToken.None); } catch { }
                return;
            }
            await pipe.Splice(a, b);
        }
        catch { }
        finally
        {
            waiting.TryRemove(pipe.Id, out _);
            Interlocked.Decrement(ref pipesTotal);
            pipesPer.AddOrUpdate(from, 0, (_, n) => Math.Max(0, n - 1));
            if (pipesPer.TryGetValue(from, out var left) && left == 0) pipesPer.TryRemove(new KeyValuePair<string, int>(from, 0));
        }
    }
}

sealed class Pipe
{
    static readonly TimeSpan Idle = TimeSpan.FromSeconds(180);   // eşleme onayı ~2 dk sürebilir

    public string Id { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public string From { get; }
    public string To { get; }
    readonly long maxBytes;
    readonly TaskCompletionSource<WebSocket> attached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    long bytes;
    long lastTick = Environment.TickCount64;

    public Pipe(string from, string to, long maxBytes) { From = from; To = to; this.maxBytes = maxBytes; }

    public Task<WebSocket> Attached => attached.Task;
    public Task Done => done.Task;
    public void Attach(WebSocket ws) => attached.TrySetResult(ws);
    public void Cancel() { attached.TrySetResult(null); done.TrySetResult(); }

    public async Task Splice(WebSocket a, WebSocket b)
    {
        using var cts = new CancellationTokenSource();
        var watchdog = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(15), cts.Token); } catch { return; }
                if (Environment.TickCount64 - Interlocked.Read(ref lastTick) > Idle.TotalMilliseconds) { cts.Cancel(); return; }
            }
        });
        try
        {
            await Task.WhenAll(Pump(a, b, cts), Pump(b, a, cts));
        }
        finally
        {
            cts.Cancel();
            try { a.Abort(); } catch { }
            try { b.Abort(); } catch { }
            done.TrySetResult();
        }
    }

    async Task Pump(WebSocket src, WebSocket dst, CancellationTokenSource cts)
    {
        var buf = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var r = await src.ReceiveAsync(buf, cts.Token);
                Interlocked.Exchange(ref lastTick, Environment.TickCount64);
                if (r.MessageType == WebSocketMessageType.Close)
                {
                    await dst.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cts.Token);
                    return;
                }
                if (Interlocked.Add(ref bytes, r.Count) > maxBytes) { cts.Cancel(); return; }
                await dst.SendAsync(buf.AsMemory(0, r.Count), r.MessageType, r.EndOfMessage, cts.Token);
            }
        }
        catch { cts.Cancel(); }
    }
}
