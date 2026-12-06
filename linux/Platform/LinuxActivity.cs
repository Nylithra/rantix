using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rantix
{
    /// <summary>
    /// Linux'ta "ne yapıyor": çalan medya MPRIS'ten (D-Bus, gdbus ile), ön plandaki program X11'den (xprop ile).
    /// Pencere başlıkları hiçbir zaman okunmaz: yalnızca şarkı/video adı ve programın adı (.desktop dosyasındaki Name).
    /// Öncelik Windows sürümüyle aynı: tam ekran oyun → video → müzik → ön plandaki program.
    /// </summary>
    public static class LinuxActivity
    {
        static readonly string[] Browsers = { "firefox", "chrom", "brave", "opera", "vivaldi", "edge", "librewolf", "zen", "yandex" };
        static readonly string[] VideoApps = { "vlc", "mpv", "celluloid", "totem", "smplayer", "kodi", "stremio", "haruna", "xplayer", "videos" };
        static readonly string[] MusicApps = { "spotify", "rhythmbox", "lollypop", "clementine", "strawberry", "audacious", "elisa", "amberol", "deadbeef", "cmus", "tidal", "deezer" };
        static readonly string[] Ignore = { "nemo-desktop", "cinnamon", "rantix", "xfdesktop", "plasmashell", "gnome-shell", "xfce4-panel", "mate-panel", "caja", "desktop_window" };

        /// <summary>Son taramada öndeki pencere tam ekran mıydı (rantix'in kendisi hariç). Çentik bu sırada gizlenir.</summary>
        public static bool LastFullscreen { get; private set; }
        /// <summary>Son taramada çalan medya (paylaşım ayarından bağımsız; çentikte gösterilir).</summary>
        public static Activity LastMedia { get; private set; }

        public static Activity Detect()
        {
            var (cls, full) = Foreground();
            LastFullscreen = full && cls != null && !cls.Contains("rantix");
            LastMedia = Media();
            bool ignored = cls == null || Ignore.Any(i => cls.Contains(i));
            string name = ignored ? null : AppName(cls);

            if (!ignored && full && name != null && !Browsers.Any(cls.Contains) && !VideoApps.Any(cls.Contains) && !MusicApps.Any(cls.Contains))
                return new Activity("play", Activity.Clean(name));

            if (LastMedia != null) return LastMedia;

            return name != null ? new Activity("app", Activity.Clean(name)) : null;
        }

        // ------------------------------------------------------------ medya (MPRIS)

        static Activity Media()
        {
            if (!Sh.Has("gdbus")) return null;
            var names = Sh.Run("gdbus", "call", "--session", "--dest", "org.freedesktop.DBus", "--object-path", "/org/freedesktop/DBus",
                               "--method", "org.freedesktop.DBus.ListNames");
            if (names == null) return null;
            foreach (Match mm in Regex.Matches(names, @"'(org\.mpris\.MediaPlayer2\.[^']+)'"))
            {
                var bus = mm.Groups[1].Value;
                var st = Prop(bus, "PlaybackStatus");
                if (st == null || !st.Contains("'Playing'")) continue;
                var meta = Prop(bus, "Metadata");
                if (meta == null) continue;
                var title = Str(meta, "xesam:title");
                if (string.IsNullOrWhiteSpace(title)) continue;
                var artist = Regex.Match(meta, @"'xesam:artist': <\[?'((?:[^'\\]|\\.)*)'").Groups[1].Value;
                var player = bus["org.mpris.MediaPlayer2.".Length..].ToLowerInvariant();
                bool video = (Browsers.Any(player.Contains) || VideoApps.Any(player.Contains)) && !MusicApps.Any(player.Contains);
                title = Activity.Clean(Unescape(title));
                return video ? new Activity("watch", title) : new Activity("listen", title, Activity.Clean(Unescape(artist)));
            }
            return null;
        }

        static string Prop(string bus, string name) =>
            Sh.Run("gdbus", "call", "--session", "--dest", bus, "--object-path", "/org/mpris/MediaPlayer2",
                   "--method", "org.freedesktop.DBus.Properties.Get", "org.mpris.MediaPlayer2.Player", name);

        static string Str(string meta, string key) =>
            Regex.Match(meta, "'" + Regex.Escape(key) + @"': <'((?:[^'\\]|\\.)*)'>").Groups[1].Value;

        static string Unescape(string s) => s?.Replace("\\'", "'").Replace("\\\\", "\\");

        // ------------------------------------------------------------ ön plandaki program (X11)

        static (string cls, bool full) Foreground()
        {
            if (!Sh.Has("xprop")) return (null, false);
            var root = Sh.Run("xprop", "-root", "_NET_ACTIVE_WINDOW");
            var id = root == null ? null : Regex.Match(root, @"window id # (0x[0-9a-f]+)").Groups[1].Value;
            if (string.IsNullOrEmpty(id) || id == "0x0") return (null, false);
            // Yalnızca sınıf ve durum; başlık (WM_NAME) istenmez
            var p = Sh.Run("xprop", "-id", id, "WM_CLASS", "_NET_WM_STATE");
            if (p == null) return (null, false);
            var c = Regex.Match(p, @"WM_CLASS\(STRING\) = ""([^""]*)"", ""([^""]*)""");
            if (!c.Success) return (null, false);
            return (c.Groups[2].Value.ToLowerInvariant() + "|" + c.Groups[1].Value.ToLowerInvariant(), p.Contains("_NET_WM_STATE_FULLSCREEN"));
        }

        static readonly Dictionary<string, string> names = new();

        /// <summary>WM_CLASS → .desktop dosyasındaki görünen ad ("Google Chrome", "Visual Studio Code"); yoksa sınıf adı.</summary>
        static string AppName(string cls)
        {
            if (names.TryGetValue(cls, out var n)) return n;
            var parts = cls.Split('|');
            n = FromDesktopFiles(parts) ?? Pretty(parts[0]);
            if (names.Count > 200) names.Clear();
            return names[cls] = n;
        }

        static IEnumerable<string> DesktopDirs()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            yield return Path.Combine(home, ".local/share/applications");
            yield return "/usr/share/applications";
            yield return "/usr/local/share/applications";
            yield return "/var/lib/flatpak/exports/share/applications";
            yield return Path.Combine(home, ".local/share/flatpak/exports/share/applications");
            yield return "/var/lib/snapd/desktop/applications";
        }

        static string FromDesktopFiles(string[] classes)
        {
            try
            {
                foreach (var dir in DesktopDirs().Where(Directory.Exists))
                    foreach (var f in Directory.EnumerateFiles(dir, "*.desktop"))
                    {
                        var file = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                        string text = null;
                        bool match = classes.Any(c => c == file || file.EndsWith("." + c));
                        if (!match)
                        {
                            text = File.ReadAllText(f);
                            var wm = Regex.Match(text, @"^StartupWMClass=(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim().ToLowerInvariant();
                            match = wm.Length > 0 && classes.Contains(wm);
                        }
                        if (!match) continue;
                        text ??= File.ReadAllText(f);
                        var tr = Regex.Match(text, @"^Name\[tr\]=(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
                        var en = Regex.Match(text, @"^Name=(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
                        var name = tr.Length > 0 ? tr : en;
                        if (name.Length > 0) return name;
                    }
            }
            catch { }
            return null;
        }

        static string Pretty(string s)
        {
            s = s.Replace('-', ' ').Replace('_', ' ').Trim();
            return s.Length == 0 ? null : char.ToUpperInvariant(s[0]) + s[1..];
        }
    }
}
