using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Rantix
{
    /// <summary>
    /// Yalnızca bu bilgisayardan (127.0.0.1) erişilebilen küçük HTTP API.
    /// Tarayıcılardan gelen istekler (Origin başlığı) reddedilir, gövde application/json olmalıdır.
    /// </summary>
    public class ApiServer
    {
        TcpListener listener;
        public Func<string, JsonElement?, (int code, string json)> Handler;

        public bool Start(int port)
        {
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                _ = Loop();
                return true;
            }
            catch { return false; }
        }

        public void Stop() { try { listener?.Stop(); } catch { } }

        async Task Loop()
        {
            while (true)
            {
                TcpClient c;
                try { c = await listener.AcceptTcpClientAsync(); }
                catch { return; }
                _ = Task.Run(() => Handle(c));
            }
        }

        async Task Handle(TcpClient c)
        {
            using (c)
            {
                try
                {
                    c.ReceiveTimeout = 3000;
                    var s = c.GetStream();
                    var buf = new List<byte>();
                    var one = new byte[1];
                    // başlıklar
                    while (buf.Count < 16384)
                    {
                        int n = await s.ReadAsync(one, 0, 1);
                        if (n == 0) return;
                        buf.Add(one[0]);
                        int k = buf.Count;
                        if (k >= 4 && buf[k - 4] == '\r' && buf[k - 3] == '\n' && buf[k - 2] == '\r' && buf[k - 1] == '\n') break;
                    }
                    var head = Encoding.ASCII.GetString(buf.ToArray()).Split("\r\n");
                    var first = head[0].Split(' ');
                    if (first.Length < 2) return;
                    string method = first[0].ToUpperInvariant();
                    string path = first[1].Split('?')[0].TrimEnd('/');
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in head[1..])
                    {
                        int i = line.IndexOf(':');
                        if (i > 0) headers[line[..i].Trim()] = line[(i + 1)..].Trim();
                    }

                    if (headers.ContainsKey("Origin")) { await Write(s, 403, "{\"error\":\"tarayıcı istekleri kabul edilmez\"}"); return; }
                    // DNS yeniden bağlama (rebinding) ile bir web sitesinin GET yanıtlarını okumasına karşı: yalnızca yerel ad
                    if (headers.TryGetValue("Host", out var host))
                    {
                        var hn = host.StartsWith("[") ? host[..(host.IndexOf(']') + 1)] : host.Split(':')[0];
                        if (hn is not ("127.0.0.1" or "localhost" or "[::1]")) { await Write(s, 403, "{\"error\":\"yalnızca yerel istekler\"}"); return; }
                    }

                    JsonElement? body = null;
                    if (headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out int len) && len > 0)
                    {
                        if (len > 1_000_000) { await Write(s, 413, "{\"error\":\"çok büyük\"}"); return; }
                        if (!headers.TryGetValue("Content-Type", out var ct) || !ct.StartsWith("application/json"))
                        { await Write(s, 415, "{\"error\":\"Content-Type: application/json gerekli\"}"); return; }
                        var data = new byte[len];
                        int read = 0;
                        while (read < len)
                        {
                            int n = await s.ReadAsync(data, read, len - read);
                            if (n == 0) break;
                            read += n;
                        }
                        try { body = JsonDocument.Parse(data.AsMemory(0, read)).RootElement.Clone(); }
                        catch { await Write(s, 400, "{\"error\":\"geçersiz JSON\"}"); return; }
                    }

                    var (code, json) = Handler?.Invoke(method + " " + (path == "" ? "/" : path), body) ?? (404, "{}");
                    await Write(s, code, json);
                }
                catch { }
            }
        }

        static async Task Write(NetworkStream s, int code, string json)
        {
            var b = Encoding.UTF8.GetBytes(json);
            var h = $"HTTP/1.1 {code} {(code < 400 ? "OK" : "Error")}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {b.Length}\r\nConnection: close\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(h));
            await s.WriteAsync(b);
        }

        // ---- Komut satırı istemcisi: rantix notify "Başlık" "metin" ----
        public static int RunCli(string[] args)
        {
            Native.AttachConsole(-1);
            string path, json = null;
            var method = HttpMethod.Post;
            var cmd = args[0].ToLowerInvariant().TrimStart('-', '/');
            string Opt(string name)
            {
                int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            }

            if (cmd == "notify" && args.Length >= 2)
            {
                path = "/notify";
                json = JsonSerializer.Serialize(new { title = args[1], text = args.Length > 2 ? args[2] : "", icon = args.Length > 3 && !args[3].StartsWith("--") ? args[3] : null, open = Opt("--open") });
            }
            else if (cmd == "tile" && args.Length >= 3 && args[2] == "--remove")
            {
                path = "/tile";
                json = JsonSerializer.Serialize(new { id = args[1], remove = true });
            }
            else if (cmd == "tile" && args.Length >= 4)
            {
                path = "/tile";
                json = JsonSerializer.Serialize(new { id = args[1], title = args[2], value = args[3], open = Opt("--open") });
            }
            else if (cmd == "remind" && args.Length >= 2)
            {
                path = "/remind";
                json = JsonSerializer.Serialize(new { @in = args[1], text = args.Length > 2 ? string.Join(" ", args[2..]) : "" });
            }
            else if (cmd == "reminders")
            {
                path = "/reminders"; method = HttpMethod.Get;
            }
            else if (cmd == "devices")
            {
                path = "/devices"; method = HttpMethod.Get;
            }
            else if (cmd == "send" && args.Length >= 3)
            {
                path = "/send";
                json = args[2] == "--text"
                    ? JsonSerializer.Serialize(new { to = args[1], text = args.Length > 3 ? string.Join(" ", args[3..]) : "" })
                    : JsonSerializer.Serialize(new { to = args[1], path = System.IO.Path.GetFullPath(args[2]) });
            }
            else
            {
                Console.WriteLine("\nKullanım:\n" +
                    "  rantix notify \"Başlık\" [\"metin\"] [simge] [--open <adres|yol>]\n" +
                    "  rantix tile <id> \"Başlık\" \"değer\" [--open <adres|yol>]\n" +
                    "  rantix tile <id> --remove\n" +
                    "  rantix remind <ne zaman> \"metin\"     (10, 10dk, 1sa30dk, 90sn, 14:30)\n" +
                    "  rantix reminders\n" +
                    "  rantix devices\n" +
                    "  rantix send <PC ID|ad> <dosya|klasör>\n" +
                    "  rantix send <PC ID|ad> --text \"metin\"");
                return 1;
            }

            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(path == "/send" ? 30 : 0.1) };
                var req = new HttpRequestMessage(method, $"http://127.0.0.1:{Settings.Current.ApiPort}{path}");
                if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                var res = http.Send(req);
                var body = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (method == HttpMethod.Get || !res.IsSuccessStatusCode) Console.WriteLine("\n" + Pretty(body));
                return res.IsSuccessStatusCode ? 0 : 2;
            }
            catch
            {
                Console.WriteLine("\nrantix çalışmıyor gibi görünüyor.");
                return 3;
            }
        }

        static string Pretty(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
                {
                    WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                });
            }
            catch { return json; }
        }
    }
}
