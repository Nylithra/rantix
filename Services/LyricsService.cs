using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Rantix
{
    /// <summary>Zamanlı şarkı sözünün bir satırı.</summary>
    public record LyricLine(TimeSpan At, string Text);

    /// <summary>
    /// Zamanlı şarkı sözleri (LRCLIB, açık ve anahtarsız API). Yalnızca şarkı adı, sanatçı, albüm ve süre gönderilir.
    /// Sonuçlar oturum boyunca bellekte tutulur.
    /// </summary>
    public static class LyricsService
    {
        static readonly HttpClient http = CreateClient();
        static readonly Dictionary<string, List<LyricLine>> cache = new();
        static readonly Regex Stamp = new(@"\[(\d{1,3}):(\d{1,2}(?:[.,]\d{1,3})?)\]", RegexOptions.Compiled);

        static HttpClient CreateClient()
        {
            var h = new HttpClient { BaseAddress = new Uri("https://lrclib.net/"), Timeout = TimeSpan.FromSeconds(10) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd($"rantix/{Updater.Current.ToString(3)}");
            return h;
        }

        /// <summary>Zamanlı sözleri döndürür; bulunamazsa null.</summary>
        public static async Task<List<LyricLine>> GetAsync(string title, string artist, string album, TimeSpan duration)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            var key = $"{title}|{artist}|{(int)duration.TotalSeconds}";
            lock (cache) if (cache.TryGetValue(key, out var c)) return c;

            List<LyricLine> lines = null;
            try
            {
                // 1) Tam eşleşme (süre ±2 sn)
                var q = $"api/get?track_name={E(title)}&artist_name={E(artist ?? "")}";
                if (!string.IsNullOrWhiteSpace(album)) q += $"&album_name={E(album)}";
                if (duration.TotalSeconds >= 1) q += $"&duration={(int)Math.Round(duration.TotalSeconds)}";
                lines = Parse(await GetSynced(q));

                // 2) Arama: "(Remastered 2011)", "- Live" gibi ekler atılmış adla
                if (lines == null)
                {
                    var t = Clean(title);
                    var res = await http.GetStringAsync($"api/search?track_name={E(t)}&artist_name={E(CleanArtist(artist))}");
                    var arr = JsonNode.Parse(res) as JsonArray;
                    var best = arr?
                        .Where(n => !string.IsNullOrEmpty((string)n?["syncedLyrics"]))
                        .OrderBy(n => duration.TotalSeconds < 1 ? 0 : Math.Abs(((double?)n["duration"] ?? 0) - duration.TotalSeconds))
                        .FirstOrDefault();
                    if (best != null && (duration.TotalSeconds < 1 || Math.Abs(((double?)best["duration"] ?? 0) - duration.TotalSeconds) < 8))
                        lines = Parse((string)best["syncedLyrics"]);
                }
            }
            catch { return null; }   // ağ hatası: önbelleğe yazma, sonra yeniden denensin

            lock (cache) cache[key] = lines;
            return lines;
        }

        static async Task<string> GetSynced(string q)
        {
            using var r = await http.GetAsync(q);
            if (!r.IsSuccessStatusCode) return null;
            var j = JsonNode.Parse(await r.Content.ReadAsStringAsync());
            return (string)j?["syncedLyrics"];
        }

        static string E(string s) => Uri.EscapeDataString(s ?? "");

        /// <summary>"Şarkı (Remastered 2011)", "Şarkı - Live at …", "Şarkı [Official Video]" → "Şarkı".</summary>
        static string Clean(string t)
        {
            t = Regex.Replace(t, @"\s*[\(\[][^\)\]]*(remaster|live|version|edit|mix|official|video|audio|lyrics?|feat\.?|ft\.)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\s+-\s+.*(remaster|live|version|edit|mix).*$", "", RegexOptions.IgnoreCase);
            return t.Trim();
        }

        static string CleanArtist(string a)
        {
            if (string.IsNullOrWhiteSpace(a)) return "";
            var cut = a.IndexOfAny(new[] { ',', '&', ';' });
            return (cut > 0 ? a[..cut] : a).Replace(" - Topic", "").Trim();
        }

        /// <summary>LRC biçimi: "[01:23.45] satır" (bir satırda birden çok zaman damgası olabilir).</summary>
        public static List<LyricLine> Parse(string lrc)
        {
            if (string.IsNullOrWhiteSpace(lrc)) return null;
            var list = new List<LyricLine>();
            foreach (var raw in lrc.Split('\n'))
            {
                var ms = Stamp.Matches(raw);
                if (ms.Count == 0) continue;
                var text = Stamp.Replace(raw, "").Trim();
                foreach (Match m in ms)
                {
                    var min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    var sec = double.Parse(m.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                    list.Add(new LyricLine(TimeSpan.FromSeconds(min * 60 + sec), text));
                }
            }
            if (list.Count == 0) return null;
            list.Sort((a, b) => a.At.CompareTo(b.At));
            return list;
        }

        /// <summary>Verilen andaki satırın sırası (ilk satırdan önceyse -1).</summary>
        public static int IndexAt(List<LyricLine> lines, TimeSpan t)
        {
            int lo = 0, hi = lines.Count - 1, ans = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (lines[mid].At <= t) { ans = mid; lo = mid + 1; } else hi = mid - 1;
            }
            return ans;
        }
    }
}
