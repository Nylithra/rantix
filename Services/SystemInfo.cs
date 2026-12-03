using System;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Rantix
{
    /// <summary>Mikrofon / kamera kullanımı: Windows'un gizlilik kayıtlarından okunur, hiçbir şey dinlenmez.</summary>
    public static class PrivacyMonitor
    {
        public static (bool active, string app) Check(string capability)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + capability);
                return k == null ? (false, null) : Scan(k);
            }
            catch { return (false, null); }
        }

        static (bool, string) Scan(RegistryKey k)
        {
            foreach (var name in k.GetSubKeyNames())
            {
                using var sk = k.OpenSubKey(name);
                if (sk == null) continue;
                if (name == "NonPackaged")
                {
                    var r = Scan(sk);
                    if (r.Item1) return r;
                    continue;
                }
                if (sk.GetValue("LastUsedTimeStop") is long stop && stop == 0 &&
                    sk.GetValue("LastUsedTimeStart") is long start && start > 0)
                    return (true, Pretty(name));
            }
            return (false, null);
        }

        static string Pretty(string n)
        {
            if (n.Contains('#')) return Path.GetFileNameWithoutExtension(n.Split('#').Last());
            var p = n.Split('_')[0];
            int dot = p.LastIndexOf('.');
            return dot >= 0 ? p[(dot + 1)..] : p;
        }
    }

    /// <summary>Dizüstü ekran parlaklığı (WMI). Harici monitörlerde null döner.</summary>
    public static class Brightness
    {
        static int pending = -1;
        static int running;

        public static int? Get()
        {
            try
            {
                using var s = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
                foreach (ManagementObject o in s.Get()) return Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch { }
            return null;
        }

        static void Set(int v)
        {
            try
            {
                using var s = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
                foreach (ManagementObject o in s.Get())
                {
                    o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)v });
                    break;
                }
            }
            catch { }
        }

        /// <summary>Kaydırıcı sürüklenirken WMI'yi boğmamak için en son değeri arka planda uygular.</summary>
        public static void SetAsync(int v)
        {
            Interlocked.Exchange(ref pending, v);
            if (Interlocked.CompareExchange(ref running, 1, 0) != 0) return;
            Task.Run(() =>
            {
                while (true)
                {
                    int x = Interlocked.Exchange(ref pending, -1);
                    if (x < 0) break;
                    Set(x);
                }
                Interlocked.Exchange(ref running, 0);
            });
        }
    }

    public static class Battery
    {
        /// <summary>(yüzde, şarj oluyor mu) — pil yoksa null.</summary>
        public static (int pct, bool charging)? Get()
        {
            if (!Native.GetSystemPowerStatus(out var s)) return null;
            if ((s.BatteryFlag & 128) != 0 || s.BatteryLifePercent == 255) return null;
            return (s.BatteryLifePercent, s.ACLineStatus == 1);
        }

        public static string Glyph(int pct, bool charging)
        {
            int i = Math.Clamp(pct / 10, 0, 10);
            if (charging) return i == 10 ? "" : ((char)(0xE85A + i)).ToString();
            return i == 10 ? "" : ((char)(0xE850 + i)).ToString();
        }
    }
}
