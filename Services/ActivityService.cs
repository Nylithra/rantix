using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Rantix
{
    /// <summary>Şu an ne yapıyor: "listen" (dinliyor), "watch" (izliyor), "play" (oynuyor), "app" (programda).</summary>
    public sealed record Activity(string Kind, string Name, string Detail = null)
    {
        public string Text => Kind switch
        {
            "listen" => (string.IsNullOrEmpty(Detail) ? Name : $"{Name} – {Detail}") + " dinliyor",
            "watch" => Name + " izliyor",
            "play" => Name + " oynuyor",
            "app" => ActivityService.Locative(Name),
            _ => null
        };

        /// <summary>Etkinlik satırının başındaki simge (Segoe MDL2 Assets).</summary>
        public string Glyph => Kind switch { "listen" => "\uEC4F", "watch" => "\uE714", "play" => "\uE7FC", _ => "\uE7F4" };

        public JsonObject ToJson() => new() { ["k"] = Kind, ["n"] = Name, ["d"] = Detail };

        public static Activity FromJson(JsonNode j)
        {
            var k = (string)j?["k"];
            var n = Clean((string)j?["n"]);
            if (k is not ("listen" or "watch" or "play" or "app") || string.IsNullOrEmpty(n)) return null;
            return new Activity(k, n, Clean((string)j["d"]));
        }

        internal static string Clean(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
            return s.Length > 60 ? s[..60] + "…" : s;
        }
    }

    /// <summary>
    /// Bilgisayarda o an ne yapıldığını bulur. Yalnızca medya başlığı/sanatçısı ve programın adı (dosya açıklaması)
    /// kullanılır; pencere başlıkları (belge adları, sekme adları) hiçbir zaman okunmaz.
    /// Öncelik: tam ekran oyun → video → müzik → ön plandaki program.
    /// </summary>
    public static class ActivityService
    {
        static readonly string[] Browsers = { "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "arc", "yandex", "zen" };
        static readonly string[] VideoApps = { "vlc", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "potplayer", "potplayermini64", "mpv", "wmplayer", "netflix", "disney", "primevideo", "video.ui", "kodi", "plex", "stremio" };
        static readonly string[] MusicApps = { "spotify", "music.ui", "applemusic", "itunes", "deezer", "tidal", "foobar2000", "aimp", "musicbee", "winamp", "amazon music", "youtube music" };
        // Ön planda olsa da "programda" sayılmayanlar (masaüstü, görev çubuğu, Windows kabuğu, rantix'in kendisi)
        static readonly string[] Ignore = { "explorer", "applicationframehost", "searchhost", "searchapp", "startmenuexperiencehost", "shellexperiencehost",
            "textinputhost", "lockapp", "rantix", "systemsettings", "taskmgr", "dwm", "ctfmon", "sihost", "widgets", "searchui", "logonui", "pickerhost" };

        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        static readonly System.Collections.Generic.Dictionary<uint, (string proc, string name)> cache = new();

        public static Activity Detect(MediaService media, IntPtr self)
        {
            var fg = Native.GetForegroundWindow();
            string proc = null, appName = null;
            if (fg != IntPtr.Zero && fg != self)
            {
                try
                {
                    GetWindowThreadProcessId(fg, out var pid);
                    if (cache.TryGetValue(pid, out var c)) (proc, appName) = c;
                    else
                    {
                        using var p = Process.GetProcessById((int)pid);
                        proc = p.ProcessName.ToLowerInvariant();
                        appName = FriendlyName(p);
                        if (cache.Count > 64) cache.Clear();
                        cache[pid] = (proc, appName);
                    }
                }
                catch { }
            }
            bool ignored = proc == null || Ignore.Contains(proc);

            // 1) Tam ekran bir program (tarayıcı/video oynatıcı değilse) → oyun
            if (!ignored && !Browsers.Contains(proc) && !VideoApps.Contains(proc) && !MusicApps.Contains(proc)
                && Native.IsForegroundFullscreen(self) && appName != null)
                return new Activity("play", appName);

            // 2–3) Çalan medya
            if (media != null && media.IsPlaying && !string.IsNullOrWhiteSpace(media.Title))
            {
                var src = (media.SourceApp ?? "").ToLowerInvariant();
                bool video = media.IsVideo == true
                    || (media.IsVideo == null && (Browsers.Any(b => src.Contains(b)) || VideoApps.Any(v => src.Contains(v))) && !MusicApps.Any(m => src.Contains(m)));
                if (media.IsVideo == false) video = false;
                var title = Activity.Clean(media.Title);
                if (video) return new Activity("watch", title);
                return new Activity("listen", title, Activity.Clean(media.Artist));
            }

            // 4) Ön plandaki program
            if (!ignored && appName != null) return new Activity("app", appName);
            return null;
        }

        /// <summary>Programın görünen adı: dosya açıklaması ("Visual Studio Code"), yoksa ürün adı, yoksa işlem adı.</summary>
        static string FriendlyName(Process p)
        {
            string name = null;
            try
            {
                var path = p.MainModule?.FileName;
                if (path != null)
                {
                    var vi = FileVersionInfo.GetVersionInfo(path);
                    name = !string.IsNullOrWhiteSpace(vi.FileDescription) ? vi.FileDescription : vi.ProductName;
                }
            }
            catch { }   // yönetici olarak çalışan programlar: yol okunamaz
            if (string.IsNullOrWhiteSpace(name)) name = p.ProcessName;
            name = name.Trim();
            // "Google Chrome" → "Chrome" gibi kısaltmalar gerekmiyor; yalnızca uzun ekleri at
            foreach (var cut in new[] { " Application", " Launcher", " (64-bit)", " (32-bit)", " x64" })
                if (name.EndsWith(cut, StringComparison.OrdinalIgnoreCase)) name = name[..^cut.Length];
            if (name.Length > 1 && char.IsLower(name[0]) && !name.Contains(' ')) name = char.ToUpperInvariant(name[0]) + name[1..];
            return Activity.Clean(name);
        }

        /// <summary>Türkçe bulunma eki: "Chrome'da", "Excel'de", "Photoshop'ta", "Discord'da".</summary>
        public static string Locative(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var word = new string(name.TrimEnd().Reverse().TakeWhile(c => c != ' ').Reverse().ToArray());
            var w = word.ToLowerInvariant().TrimEnd('.', ')', ']');
            if (w.Length == 0 || !char.IsLetter(w[^1])) return name + "'da";      // "Photoshop 2025" gibi
            // İngilizce sondaki okunmayan "e": "Chrome" (krom), "Code" (kod)
            if (w.Length > 3 && w[^1] == 'e' && !"aeıioöuü".Contains(w[^2]) && w.All(c => c < 128)) w = w[..^1];
            char last = w.Reverse().FirstOrDefault(c => "aeıioöuü".Contains(c));
            bool front = last is 'e' or 'i' or 'ö' or 'ü';
            bool hard = "fstkçşhpx".Contains(w[^1]);
            return name + "'" + (hard ? "t" : "d") + (front ? "e" : "a");
        }
    }
}
