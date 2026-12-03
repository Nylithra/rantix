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

        public static async Task<List<Suggestion>> GetAsync(string title, string artist, int count = 5)
        {
            var a = CleanArtist(artist);
            var t = CleanTitle(title);
            var key = (a ?? "") + "|" + (a == null ? t : "");
            if (key == "|") return new();

            if (!cache.TryGetValue(key, out var list))
            {
                list = await Fetch(a, t);
                if (list == null) return new();   // ağ hatası: önbelleğe alma
                cache[key] = list;
            }
            // Çalan şarkıyı ve aynı adlıları ayıkla, her seferinde biraz karıştır
            var rnd = new Random();
            return list.Where(s => !string.Equals(CleanTitle(s.Title), t, StringComparison.OrdinalIgnoreCase))
                       .OrderBy(_ => rnd.Next()).Take(count).ToList();
        }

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

                var radio = await Get($"https://api.deezer.com/artist/{artistId}/radio?limit=25");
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

        /// <summary>Öneriyi çalan uygulamaya uygun yerde açar (Spotify'da arama, yoksa YouTube).</summary>
        public static void Open(Suggestion s, string sourceApp)
        {
            var q = $"{s.Artist} {s.Title}";
            string target;
            var src = sourceApp ?? "";
            if (src.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
                target = "spotify:search:" + Uri.EscapeDataString(q);
            else if (src.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase) || src.Contains("AppleInc", StringComparison.OrdinalIgnoreCase))
                target = "https://music.apple.com/search?term=" + Uri.EscapeDataString(q);
            else
                target = "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(q);
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch
            {
                try { Process.Start(new ProcessStartInfo("https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(q)) { UseShellExecute = true }); }
                catch { }
            }
        }
    }
}
