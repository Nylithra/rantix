using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Rantix
{
    /// <summary>Komut çalıştırma yardımcıları (çıktıyı okur; zaman aşımında öldürür).</summary>
    static class Sh
    {
        public static string Run(string file, params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                var o = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(2500)) { try { p.Kill(); } catch { } return null; }
                return p.ExitCode == 0 ? o.Result : null;
            }
            catch { return null; }
        }

        public static void Start(string file, params string[] args)
        {
            try
            {
                var psi = new ProcessStartInfo(file) { UseShellExecute = false };
                foreach (var a in args) psi.ArgumentList.Add(a);
                Process.Start(psi)?.Dispose();
            }
            catch { }
        }

        public static bool Has(string tool) =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(d => File.Exists(Path.Combine(d, tool)));
    }

    public static class LinuxPaths
    {
        static string downloads;
        public static string Downloads => downloads ??= Find();
        static string Find()
        {
            var d = Sh.Run("xdg-user-dir", "DOWNLOAD")?.Trim();
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return !string.IsNullOrEmpty(d) && d != home && Directory.Exists(d) ? d : Path.Combine(home, "Downloads");
        }
    }

    /// <summary>Dosya/klasör açma ve masaüstü bildirimleri.</summary>
    public static class Desktop
    {
        public static void Open(string path) => Sh.Start("xdg-open", path);
        public static void Reveal(string file)
        {
            // Nemo (Mint) ve Nautilus dosyayı seçili gösterebilir; yoksa klasörü aç
            if (Sh.Has("nemo")) Sh.Start("nemo", file);
            else if (Sh.Has("nautilus")) Sh.Start("nautilus", "--select", file);
            else Open(Path.GetDirectoryName(file));
        }
        public static string IconPath;
        public static void Notify(string title, string body)
        {
            if (!Sh.Has("notify-send")) return;
            var args = new List<string> { "-a", "rantix" };
            if (IconPath != null) { args.Add("-i"); args.Add(IconPath); }
            args.Add(title); args.Add(body ?? "");
            Sh.Start("notify-send", args.ToArray());
        }
    }

    /// <summary>Oturum açılınca başlat: ~/.config/autostart/rantix.desktop</summary>
    public static class AutoStart
    {
        static string File_ => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "autostart", "rantix.desktop");
        public static bool IsEnabled => File.Exists(File_);
        public static void Set(bool on)
        {
            if (!on) { try { File.Delete(File_); } catch { } return; }
            Directory.CreateDirectory(Path.GetDirectoryName(File_));
            File.WriteAllText(File_, $"""
                [Desktop Entry]
                Type=Application
                Name=rantix
                Exec="{Environment.ProcessPath}" --hidden
                Icon={Desktop.IconPath}
                X-GNOME-Autostart-enabled=true
                NoDisplay=false
                """);
        }
    }

    /// <summary>Klavye/fare en son ne zaman kullanıldı (X11 ekran koruyucu eklentisi). Bulunamazsa hep "etkin".</summary>
    public static class LinuxIdle
    {
        [StructLayout(LayoutKind.Sequential)]
        struct XScreenSaverInfo { public IntPtr window; public int state; public int kind; public ulong til_or_since; public ulong idle; public ulong eventMask; }
        [DllImport("libX11.so.6")] static extern IntPtr XOpenDisplay(IntPtr name);
        [DllImport("libX11.so.6")] static extern IntPtr XDefaultRootWindow(IntPtr dpy);
        [DllImport("libXss.so.1")] static extern int XScreenSaverQueryInfo(IntPtr dpy, IntPtr drawable, ref XScreenSaverInfo info);

        static IntPtr dpy;
        static bool broken;

        public static TimeSpan Get()
        {
            if (broken) return TimeSpan.Zero;
            try
            {
                if (dpy == IntPtr.Zero) dpy = XOpenDisplay(IntPtr.Zero);
                if (dpy == IntPtr.Zero) { broken = true; return TimeSpan.Zero; }
                var info = new XScreenSaverInfo();
                if (XScreenSaverQueryInfo(dpy, XDefaultRootWindow(dpy), ref info) == 0) { broken = true; return TimeSpan.Zero; }
                return TimeSpan.FromMilliseconds(info.idle);
            }
            catch { broken = true; return TimeSpan.Zero; }
        }
    }
}
