using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Rantix
{
    public class Suggestion
    {
        public string Title { get; init; }
        public string Artist { get; init; }
        public string CoverUrl { get; init; }
        /// <summary>YouTube önerilerinde video kimliği (doğrudan açmak için).</summary>
        public string VideoId { get; init; }
    }

    /// <summary>
    /// Çalan şarkıya benzer şarkılar: Deezer'ın açık (anahtarsız) API'sinden sanatçı "radyosu".
    /// Yalnızca sanatçı adı (ve gerekirse şarkı adı) gönderilir.
    /// </summary>
    public static class MusicSuggest
    {
        static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
        static readonly Dictionary<string, List<Suggestion>> cache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>"Sanatçı VEVO", "Sanatçı - Topic", "A, B", "A feat. B" → "A"</summary>
        public static string CleanArtist(string artist)
        {
            if (string.IsNullOrWhiteSpace(artist)) return null;
            var a = artist;
            a = Regex.Replace(a, @"\s*-\s*Topic$", "", RegexOptions.IgnoreCase);
            a = Regex.Replace(a, @"VEVO$", "", RegexOptions.IgnoreCase);
            a = Regex.Split(a, @"\s*(,|&|;|\bfeat\.?|\bft\.?|\bx\b|\bvs\.?)\s*", RegexOptions.IgnoreCase)[0];
            a = a.Trim();
            return a.Length == 0 ? null : a;
        }

        /// <summary>"Sanatçı - Şarkı (Official Video)" gibi başlıkları sadeleştirir.</summary>
        public static string CleanTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            var t = Regex.Replace(title, @"\s*[\(\[][^\)\]]*[\)\]]", "");
            t = Regex.Replace(t, @"\s*\|.*$", "");
            return t.Trim();
        }

        /// <summary>
        /// Öneriler: önce Deezer'dan sanatçı radyosu (müzik). Bulunamazsa (sıradan videolar, kanal adları)
        /// YouTube'da başlıkla arama yapılır; böylece her videoda öneri çıkar.
        /// </summary>
        /// <summary>
        /// Tarayıcıda (YouTube vb.) çalıyorsa: YouTube'un o videonun yanında gösterdiği önerilerin aynısı.
        /// Spotify / Apple Music'te ya da YouTube'da bulunamazsa: Deezer sanatçı radyosu, o da yoksa YouTube araması.
        /// </summary>
        public static async Task<List<Suggestion>> GetAsync(string title, string artist, int count = 5, string sourceApp = null)
        {
            var a = CleanArtist(artist);
            var t = CleanTitle(title);
            if (a == null && string.IsNullOrEmpty(t)) return new();
            var nt = Norm(title);
            var list = new List<Suggestion>();

            if (!IsMusicApp(sourceApp) && !string.IsNullOrWhiteSpace(title))
                list = (await Cached("rel|" + title + "|" + artist, () => FetchRelated(title, artist)))
                    .Where(s => Norm(s.Title) != nt).ToList();

            if (list.Count == 0)
            {
                var rnd = new Random();
                list = (await Cached("dz|" + (a ?? "") + "|" + (a == null ? t : ""), () => Fetch(a, t)))
                    .Where(s => !string.Equals(CleanTitle(s.Title), t, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(_ => rnd.Next()).ToList();   // her seferinde biraz karıştır
            }

            if (list.Count == 0)
            {
                // Son çare: YouTube araması (başlık, başlığın ilk kelimeleri, kanal adı)
                var q = string.IsNullOrEmpty(t) ? a : t;
                var words = (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                foreach (var alt in new[] { q, words.Length > 2 ? string.Join(' ', words.Take(2)) : null, a })
                {
                    if (list.Count > 0 || string.IsNullOrEmpty(alt)) continue;
                    list = (await Cached("yt|" + alt, () => FetchYouTube(alt))).Where(s => Norm(s.Title) != nt).ToList();
                }
            }
            return list.Take(count).ToList();
        }

        public static bool IsMusicApp(string sourceApp)
        {
            var src = sourceApp ?? "";
            return src.Contains("Spotify", StringComparison.OrdinalIgnoreCase)
                || src.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase)
                || src.Contains("AppleInc", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Çalan videoyu YouTube'da bulur (başlık + kanal) ve izleme sayfasının yan tarafındaki
        /// "sıradaki" önerilerini döndürür.
        /// </summary>
        static async Task<List<Suggestion>> FetchRelated(string title, string channel)
        {
            var nt = Norm(title);
            var nc = Norm(channel);
            var found = await FetchYouTube(string.IsNullOrWhiteSpace(channel) ? title : $"{title} {channel}");
            if ((found == null || found.Count == 0) && !string.IsNullOrWhiteSpace(channel)) found = await FetchYouTube(title);
            if (found == null) return null;
            // En iyi eşleşme: başlık aynı (ve kanal aynı) olan; yoksa başlığı içeren; yoksa ilk sonuç
            var me = found.FirstOrDefault(s => Norm(s.Title) == nt && (nc.Length == 0 || Norm(s.Artist) == nc))
                  ?? found.FirstOrDefault(s => Norm(s.Title) == nt)
                  ?? found.FirstOrDefault(s => nt.Length >= 6 && (Norm(s.Title).Contains(nt) || nt.Contains(Norm(s.Title))))
                  ?? found.FirstOrDefault();
            if (me?.VideoId == null) return new();
            return await FetchWatchNext(me.VideoId);
        }

        /// <summary>youtube.com/watch sayfasındaki yan öneriler (yalnızca videolar).</summary>
        static async Task<List<Suggestion>> FetchWatchNext(string videoId)
        {
            try
            {
                using var res = await http.SendAsync(YtRequest("https://www.youtube.com/watch?hl=tr&v=" + Uri.EscapeDataString(videoId)));
                var html = await res.Content.ReadAsStringAsync();
                var m = Regex.Match(html, @"var ytInitialData\s*=\s*(\{.*?\});\s*</script>", RegexOptions.Singleline);
                if (!m.Success) return null;
                var root = JsonNode.Parse(m.Groups[1].Value);
                var side = root?["contents"]?["twoColumnWatchNextResults"]?["secondaryResults"];
                if (side == null) return new();
                var list = new List<Suggestion>();
                var seen = new HashSet<string> { videoId };
                void Walk(JsonNode n)
                {
                    if (n is JsonObject o)
                    {
                        // Yeni biçim
                        if (o["lockupViewModel"] is JsonObject l && (string)l["contentType"] == "LOCKUP_CONTENT_TYPE_VIDEO"
                            && (string)l["contentId"] is string id && seen.Add(id))
                        {
                            var md = l["metadata"]?["lockupMetadataViewModel"];
                            var title = (string)md?["title"]?["content"];
                            var ch = (string)md?["metadata"]?["contentMetadataViewModel"]?["metadataRows"]?[0]?["metadataParts"]?[0]?["text"]?["content"];
                            if (!string.IsNullOrEmpty(title)) list.Add(Yt(id, title, ch));
                            return;
                        }
                        // Eski biçim
                        if (o["compactVideoRenderer"] is JsonObject c && (string)c["videoId"] is string cid && seen.Add(cid))
                        {
                            var title = (string)c["title"]?["simpleText"] ?? (string)c["title"]?["runs"]?[0]?["text"];
                            var ch = (string)c["longBylineText"]?["runs"]?[0]?["text"];
                            if (!string.IsNullOrEmpty(title)) list.Add(Yt(cid, title, ch));
                            return;
                        }
                        foreach (var kv in o) Walk(kv.Value);
                    }
                    else if (n is JsonArray arr) foreach (var x in arr) Walk(x);
                }
                Walk(side);
                return list;
            }
            catch { return null; }
        }

        static Suggestion Yt(string id, string title, string channel) => new()
        {
            Title = title,
            Artist = string.IsNullOrEmpty(channel) ? "YouTube" : channel,
            CoverUrl = $"https://i.ytimg.com/vi/{id}/mqdefault.jpg",
            VideoId = id
        };

        static async Task<List<Suggestion>> Cached(string key, Func<Task<List<Suggestion>>> fetch)
        {
            if (cache.TryGetValue(key, out var list)) return list;
            list = await fetch();
            if (list == null) return new();   // ağ hatası: önbelleğe alma
            return cache[key] = list;
        }

        static HttpRequestMessage YtRequest(string url)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept-Language", "tr-TR,tr;q=0.9,en;q=0.8");
            req.Headers.TryAddWithoutValidation("Cookie", "SOCS=CAI; CONSENT=YES+1");   // çerez onay sayfasını atla
            return req;
        }

        /// <summary>YouTube arama sonuçlarından videolar (anahtarsız; sayfadaki ytInitialData okunur).</summary>
        static async Task<List<Suggestion>> FetchYouTube(string query)
        {
            try
            {
                // sp=EgIQAQ%3D%3D → yalnızca videolar
                using var res = await http.SendAsync(YtRequest("https://www.youtube.com/results?hl=tr&sp=EgIQAQ%253D%253D&search_query=" + Uri.EscapeDataString(query)));
                var html = await res.Content.ReadAsStringAsync();
                var m = Regex.Match(html, @"var ytInitialData\s*=\s*(\{.*?\});\s*</script>", RegexOptions.Singleline);
                if (!m.Success) return null;
                var list = new List<Suggestion>();
                var seen = new HashSet<string>();
                void Walk(JsonNode n)
                {
                    if (n is JsonObject o)
                    {
                        if (o["videoRenderer"] is JsonObject v && (string)v["videoId"] is string id && seen.Add(id))
                        {
                            var title = (string)v["title"]?["runs"]?[0]?["text"];
                            if (!string.IsNullOrEmpty(title))
                                list.Add(new Suggestion
                                {
                                    Title = title,
                                    Artist = (string)v["ownerText"]?["runs"]?[0]?["text"] ?? "YouTube",
                                    CoverUrl = $"https://i.ytimg.com/vi/{id}/mqdefault.jpg",
                                    VideoId = id
                                });
                        }
                        foreach (var kv in o) Walk(kv.Value);
                    }
                    else if (n is JsonArray arr) foreach (var x in arr) Walk(x);
                }
                Walk(JsonNode.Parse(m.Groups[1].Value));
                return list;
            }
            catch { return null; }
        }

        /// <summary>"Sanatçı Şarkı" için ilk YouTube videosunun kimliği.</summary>
        static async Task<string> FirstVideoId(string query) => (await FetchYouTube(query))?.FirstOrDefault()?.VideoId;

        static async Task<List<Suggestion>> Fetch(string artist, string title)
        {
            try
            {
                long? artistId = null;
                if (artist != null)
                {
                    var j = await Get("https://api.deezer.com/search/artist?limit=3&q=" + Uri.EscapeDataString(artist));
                    foreach (var it in j?["data"]?.AsArray() ?? new JsonArray())
                        if (SameName((string)it?["name"], artist)) { artistId = (long?)it["id"]; break; }
                }
                if (artistId == null && title != null)
                {
                    // Sanatçı yoksa (ör. tarayıcıda video) başlıktan şarkıyı bul
                    var q = artist != null ? $"{artist} {title}" : title;
                    var j = await Get("https://api.deezer.com/search/track?limit=5&q=" + Uri.EscapeDataString(q));
                    foreach (var it in j?["data"]?.AsArray() ?? new JsonArray())
                    {
                        // Şarkı adı gerçekten tutmalı; aksi halde (ör. sıradan bir video) öneri gösterme
                        var tt = (string)it?["title_short"];
                        if (tt == null || !(Norm(title).Contains(Norm(tt)) || Norm(tt).Contains(Norm(title))) || Norm(tt).Length < 2) continue;
                        if (artist != null && !Norm(title + artist).Contains(Norm((string)it["artist"]?["name"])) && !SameName((string)it["artist"]?["name"], artist)) continue;
                        artistId = (long?)it["artist"]?["id"];
                        break;
                    }
                }
                if (artistId == null) return new();

                var radio = await Get($"https://api.deezer.com/artist/{artistId}/radio?limit=50");
                var res = new List<Suggestion>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var it in radio?["data"]?.AsArray() ?? new JsonArray())
                {
                    var s = new Suggestion
                    {
                        Title = (string)it?["title_short"] ?? (string)it?["title"],
                        Artist = (string)it?["artist"]?["name"],
                        CoverUrl = (string)it?["album"]?["cover_medium"]
                    };
                    if (string.IsNullOrEmpty(s.Title) || !seen.Add(s.Artist + "|" + s.Title)) continue;
                    res.Add(s);
                }
                return res;
            }
            catch { return null; }
        }

        static string Norm(string s) =>
            new string((s ?? "").ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)
                .Where(char.IsLetterOrDigit).ToArray());

        static bool SameName(string a, string b)
        {
            var x = Norm(a); var y = Norm(b);
            return x.Length > 0 && y.Length > 0 && (x == y || (Math.Min(x.Length, y.Length) >= 4 && (x.Contains(y) || y.Contains(x))));
        }

        static async Task<JsonNode> Get(string url)
        {
            var txt = await http.GetStringAsync(url);
            var j = JsonNode.Parse(txt);
            return j?["error"] != null ? null : j;
        }

        /// <summary>
        /// Öneriyi açar. Spotify / Apple Music'te o uygulamada arar. Tarayıcıda çalıyorsa
        /// yeni sekme açmak yerine çalan sekmeyi doğrudan önerilen videoya götürür.
        /// </summary>
        public static async Task Open(Suggestion s, string sourceApp, string playingTitle)
        {
            var q = $"{s.Artist} {s.Title}";
            var src = sourceApp ?? "";
            if (src.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) { Start("spotify:search:" + Uri.EscapeDataString(q)); return; }
            if (src.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase) || src.Contains("AppleInc", StringComparison.OrdinalIgnoreCase))
            { Start("https://music.apple.com/search?term=" + Uri.EscapeDataString(q)); return; }

            var id = s.VideoId ?? await FirstVideoId(q);
            var url = id != null ? "https://www.youtube.com/watch?v=" + id
                                 : "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(q);
            // Eklenti bağlıysa sekmeyi görünmeden değiştir; değilse klavye yöntemi
            var tab = BrowserBridge.FindPlaying(playingTitle);
            if (tab != null && await BrowserBridge.Navigate(tab, url)) return;
            bool ok = await Task.Run(() => BrowserPlayer.TryNavigate(src, playingTitle, url));
            if (!ok) Start(url);
        }

        static void Start(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
        }
    }
}
