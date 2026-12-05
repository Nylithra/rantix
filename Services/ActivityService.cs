using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Rantix
{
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

        public static string Locative(string name) => ActivityText.Locative(name);
    }
}
