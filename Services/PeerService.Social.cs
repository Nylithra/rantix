using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Rantix
{
    /// <summary>
    /// Eşli kişilerle küçük etkileşimler: dürtme / tepki (👋 ❤️ …) ve çalan şarkıyı gönderme.
    /// Var olan şifreli "sig" kanalıyla gider; eski sürümler bu iletileri sessizce yok sayar.
    /// Ayarlardan ("Dürtme ve şarkı paylaşımı") kapatılırsa gelenler gösterilmez.
    /// </summary>
    public partial class PeerService
    {
        /// <summary>Gönderilebilen tepkiler. Gelen ileti bunlardan biri değilse yok sayılır.</summary>
        public static readonly string[] Pokes = { "👋", "❤️", "😂", "🔥", "👍", "🎉" };

        public event Action<Peer, string> Poked;
        /// <summary>(kişi, şarkı adı, sanatçı)</summary>
        public event Action<Peer, string, string> SongShared;

        readonly Dictionary<string, long> lastSocial = new();

        public async Task<bool> SendPoke(Peer p, string emoji)
        {
            if (p == null || !Pokes.Contains(emoji)) return false;
            try { return await SendSignal(p, Stamp(new JsonObject { ["t"] = "poke", ["e"] = emoji })); }
            catch { return false; }
        }

        public async Task<bool> SendSong(Peer p, string title, string artist)
        {
            if (p == null || string.IsNullOrWhiteSpace(title)) return false;
            try { return await SendSignal(p, Stamp(new JsonObject { ["t"] = "song", ["title"] = Clip(title, 200), ["artist"] = Clip(artist, 200) })); }
            catch { return false; }
        }

        /// <summary>Dürtme / şarkı iletisi ise işler ve true döner. UI iş parçacığında çağrılır.</summary>
        bool HandleSocialPayload(Peer peer, long? ts, JsonObject j)
        {
            var t = (string)j["t"];
            if (t != "poke" && t != "song") return false;
            if (!Settings.Current.AllowPokes) return true;

            var age = DateTime.Now - TimeOf(j, ts ?? 0);
            // Aynı kişiden art arda gelenleri seyrelt (en çok 2 sn'de bir)
            long now = Environment.TickCount64;
            var key = peer.Id + "|" + t;
            if (lastSocial.TryGetValue(key, out var last) && now - last < 2000) return true;
            lastSocial[key] = now;

            if (t == "poke")
            {
                var e = (string)j["e"];
                if (age > TimeSpan.FromMinutes(10) || !Pokes.Contains(e)) return true;   // bilgisayar kapalıyken gelen eski dürtmeler gösterilmez
                Poked?.Invoke(peer, e);
            }
            else
            {
                if (age > TimeSpan.FromDays(1)) return true;
                var title = Clip((string)j["title"], 200);
                if (string.IsNullOrWhiteSpace(title)) return true;
                SongShared?.Invoke(peer, title, Clip((string)j["artist"], 200));
            }
            return true;
        }
    }
}
