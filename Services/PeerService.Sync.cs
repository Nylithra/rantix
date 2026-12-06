using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Rantix
{
    /// <summary>Başka cihazımda çalan medyanın son bilinen durumu.</summary>
    public class RemoteMedia
    {
        public string Title { get; set; }
        public string Artist { get; set; }
        public string App { get; set; }
        public bool Playing { get; set; }
        public DateTime Updated { get; set; }
        public bool HasTrack => !string.IsNullOrEmpty(Title);
    }

    /// <summary>
    /// Yalnızca Cihazlarım (aynı hesap) arasında: pano eşitleme ve uzaktan medya kontrolü.
    /// İletiler var olan şifreli "sig" kanalıyla gider (posta kutusu ya da doğrudan bağlantı).
    /// Eşli kişilere (başkalarının bilgisayarlarına) hiçbir zaman gönderilmez, onlardan gelirse yok sayılır.
    /// Eski sürümler bilinmeyen iletileri sessizce yok sayar.
    /// </summary>
    public partial class PeerService
    {
        /// <summary>Diğer cihazımda kopyalanan metin.</summary>
        public event Action<Peer, string> ClipReceived;
        /// <summary>Diğer cihazımdaki medya durumu değişti.</summary>
        public event Action<Peer, RemoteMedia> RemoteMediaChanged;
        /// <summary>Diğer cihazım burada çalan medyayı kontrol etmek istiyor: "play" | "next" | "prev".</summary>
        public event Action<Peer, string> MediaCommand;
        /// <summary>Diğer cihazım şu an ne çaldığımı soruyor.</summary>
        public event Action<Peer> MediaQueried;
        /// <summary>Gelen dosya aktarımı: (kişi, dosya adı, 0..1; -1 = yarıda kaldı).</summary>
        public event Action<Peer, string, double> Receiving;

        public const int MaxClipSync = 20_000;

        public bool HasOwnDevices => Peers.Any(p => p.Own);

        IEnumerable<Peer> OwnDevices => Peers.Where(p => p.Own).ToList();

        static JsonObject Stamp(JsonObject j) { j["time"] = Ms(DateTime.Now); return j; }

        /// <summary>Kopyalanan metni diğer cihazlarıma gönderir (ayar açıksa).</summary>
        public void BroadcastClip(string text)
        {
            if (!Settings.Current.ClipboardSync || string.IsNullOrEmpty(text) || text.Length > MaxClipSync) return;
            foreach (var p in OwnDevices) _ = Guard(SendSignal(p, Stamp(new JsonObject { ["t"] = "clip", ["text"] = text })));
        }

        /// <summary>Burada çalan medyanın durumunu diğer cihazlarıma bildirir (ayar açıksa). Başlık null = bir şey çalmıyor.</summary>
        public void BroadcastMedia(string title, string artist, string app, bool playing, Peer only = null)
        {
            if (!Settings.Current.ShareMedia) return;
            var j = Stamp(new JsonObject
            {
                ["t"] = "media", ["title"] = Clip(title, 200), ["artist"] = Clip(artist, 200), ["app"] = Clip(app, 60), ["playing"] = playing
            });
            foreach (var p in only != null ? new[] { only } : OwnDevices) _ = Guard(SendSignal(p, j));
        }

        /// <summary>Diğer cihazlarıma şu an ne çaldıklarını sorar.</summary>
        public void QueryMedia()
        {
            if (!Settings.Current.ShareMedia) return;
            foreach (var p in OwnDevices) _ = Guard(SendSignal(p, Stamp(new JsonObject { ["t"] = "media?" })));
        }

        /// <summary>Diğer cihazımdaki medyayı kontrol eder.</summary>
        public async System.Threading.Tasks.Task<bool> SendMediaCommand(Peer p, string cmd)
        {
            if (p == null || !p.Own) return false;
            try { return await SendSignal(p, Stamp(new JsonObject { ["t"] = "mediacmd", ["cmd"] = cmd })); }
            catch { return false; }
        }

        /// <summary>Eşitleme iletileri. İleti tanındıysa true. UI iş parçacığında çağrılır.</summary>
        bool HandleSyncPayload(Peer peer, long? ts, JsonObject j)
        {
            var t = (string)j["t"];
            if (t != "clip" && t != "media" && t != "media?" && t != "mediacmd") return false;
            if (!peer.Own) return true;   // yalnızca kendi cihazlarımdan

            // Posta kutusunda bekleyip geç gelen iletiler: eski komutlar çalıştırılmaz, eski pano yazılmaz.
            var age = DateTime.Now - TimeOf(j, ts ?? 0);
            switch (t)
            {
                case "clip":
                {
                    if (!Settings.Current.ClipboardSync || age > TimeSpan.FromMinutes(5)) return true;
                    var text = (string)j["text"];
                    if (string.IsNullOrEmpty(text) || text.Length > MaxClipSync) return true;
                    ClipReceived?.Invoke(peer, text);
                    return true;
                }
                case "media":
                {
                    if (!Settings.Current.ShareMedia) return true;
                    var m = new RemoteMedia
                    {
                        Title = Clip((string)j["title"], 200), Artist = Clip((string)j["artist"], 200), App = Clip((string)j["app"], 60),
                        Playing = (bool?)j["playing"] == true, Updated = TimeOf(j, ts ?? 0)
                    };
                    RemoteMediaChanged?.Invoke(peer, m);
                    return true;
                }
                case "media?":
                    if (Settings.Current.ShareMedia && age < TimeSpan.FromMinutes(2)) MediaQueried?.Invoke(peer);
                    return true;
                case "mediacmd":
                {
                    var cmd = (string)j["cmd"];
                    if (!Settings.Current.ShareMedia || age > TimeSpan.FromMinutes(1)) return true;
                    if (cmd == "play" || cmd == "next" || cmd == "prev") MediaCommand?.Invoke(peer, cmd);
                    return true;
                }
            }
            return true;
        }

        long lastRecvReport;

        /// <summary>Gelen dosya aktarımının ilerlemesini (seyrek) bildirir. Küçük dosyalarda sessiz kalır.</summary>
        void ReportReceiving(Peer peer, string name, long got, long size, bool failed = false)
        {
            if (size < 1_000_000) return;
            long now = Environment.TickCount64;
            if (!failed && got < size && now - lastRecvReport < 150) return;
            lastRecvReport = now;
            double frac = failed ? -1 : (double)got / size;
            _ = ui.BeginInvoke(() => Receiving?.Invoke(peer, name, frac));
        }
    }
}
