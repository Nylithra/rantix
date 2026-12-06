using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace Rantix
{
    // ===================================================================== sistem durumu

    /// <summary>İşlemci, bellek ve ağ hızı. Sample() saniyede bir çağrılır; ilk çağrıda hızlar 0'dır.</summary>
    public class SysStats
    {
        [StructLayout(LayoutKind.Sequential)]
        struct FILETIME { public uint Low, High; public ulong V => ((ulong)High << 32) | Low; }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        ulong lastIdle, lastTotal;
        long lastRx = -1, lastTx;
        DateTime lastNet;

        public int Cpu { get; private set; }
        public int Ram { get; private set; }
        public double RamUsedGb { get; private set; }
        public double RamTotalGb { get; private set; }
        /// <summary>Bayt/saniye.</summary>
        public double Down { get; private set; }
        public double Up { get; private set; }

        public void Sample()
        {
            try
            {
                if (GetSystemTimes(out var idle, out var kernel, out var user))
                {
                    ulong total = kernel.V + user.V;   // çekirdek süresi boşta süreyi de içerir
                    if (lastTotal != 0 && total > lastTotal)
                    {
                        double busy = 1 - (double)(idle.V - lastIdle) / (total - lastTotal);
                        Cpu = (int)Math.Round(Math.Clamp(busy, 0, 1) * 100);
                    }
                    lastIdle = idle.V; lastTotal = total;
                }
            }
            catch { }

            try
            {
                var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (GlobalMemoryStatusEx(ref m))
                {
                    Ram = (int)m.dwMemoryLoad;
                    RamTotalGb = m.ullTotalPhys / 1073741824.0;
                    RamUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
                }
            }
            catch { }

            try
            {
                long rx = 0, tx = 0;
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up) continue;
                    if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    var s = n.GetIPStatistics();
                    rx += s.BytesReceived; tx += s.BytesSent;
                }
                var now = DateTime.UtcNow;
                if (lastRx >= 0)
                {
                    double dt = Math.Max(0.2, (now - lastNet).TotalSeconds);
                    Down = Math.Max(0, (rx - lastRx) / dt);
                    Up = Math.Max(0, (tx - lastTx) / dt);
                }
                lastRx = rx; lastTx = tx; lastNet = now;
            }
            catch { }
        }

        public static string Speed(double bps) =>
            bps >= 1_048_576 ? $"{bps / 1_048_576:0.0} MB/s" : bps >= 1024 ? $"{bps / 1024:0} KB/s" : $"{bps:0} B/s";
    }

    // ===================================================================== kulaklık pili

    public record Headset(string Name, int Battery);

    /// <summary>
    /// Bağlı Bluetooth aygıtlarının pil düzeyi. Windows'un aygıt özelliğinden (DEVPKEY_Bluetooth_Battery) okunur;
    /// bunu bildirmeyen kulaklıklar listede görünmez.
    /// </summary>
    public static class HeadsetBattery
    {
        const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

        public static async Task<List<Headset>> GetAsync()
        {
            var result = new List<Headset>();
            try
            {
                var connected = new List<string>();
                foreach (var sel in new[]
                {
                    BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
                    BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected),
                })
                {
                    try
                    {
                        foreach (var d in await DeviceInformation.FindAllAsync(sel))
                            if (!string.IsNullOrWhiteSpace(d.Name)) connected.Add(d.Name.Trim());
                    }
                    catch { }
                }
                if (connected.Count == 0) return result;

                var all = await DeviceInformation.FindAllAsync("", new[] { BatteryKey }, DeviceInformationKind.Device);
                foreach (var d in all)
                {
                    if (!d.Properties.TryGetValue(BatteryKey, out var v) || v == null) continue;
                    int pct;
                    try { pct = Convert.ToInt32(v); } catch { continue; }
                    if (pct < 0 || pct > 100) continue;
                    var name = d.Name?.Trim() ?? "";
                    var match = connected.FirstOrDefault(c =>
                        name.Equals(c, StringComparison.OrdinalIgnoreCase) ||
                        name.Contains(c, StringComparison.OrdinalIgnoreCase) || c.Contains(name, StringComparison.OrdinalIgnoreCase) && name.Length >= 3);
                    if (match == null) continue;
                    if (result.Any(r => r.Name.Equals(match, StringComparison.OrdinalIgnoreCase))) continue;
                    result.Add(new Headset(match, pct));
                }
            }
            catch { }
            return result;
        }
    }

    // ===================================================================== takvim (iCal)

    public record CalEvent(string Title, DateTime Start, DateTime End, string Location, string Link);

    /// <summary>
    /// iCal (.ics) takvim: Google Takvim'in "gizli iCal adresi", Outlook'un yayımlanan takvimi ya da yerel bir .ics dosyası.
    /// Yalnızca saatli etkinlikler; tekrarlar için DAILY/WEEKLY (BYDAY)/MONTHLY/YEARLY, INTERVAL, COUNT, UNTIL ve EXDATE desteklenir.
    /// </summary>
    public class IcsCalendar
    {
        static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
        List<CalEvent> events = new();
        public DateTime Loaded { get; private set; }
        public string Error { get; private set; }
        public string Source { get; private set; }
        public bool HasData => Loaded != default;

        public async Task RefreshAsync(string src)
        {
            src = (src ?? "").Trim();
            Source = src;
            if (src.Length == 0) { events = new(); Loaded = default; Error = null; return; }
            try
            {
                string text;
                if (src.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) src = "https://" + src[9..];
                if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    text = await http.GetStringAsync(src);
                else if (File.Exists(src))
                    text = await File.ReadAllTextAsync(src);
                else throw new IOException("Adres ya da dosya bulunamadı.");
                var parsed = await Task.Run(() => Parse(text, DateTime.Now));
                events = parsed;
                Loaded = DateTime.Now;
                Error = null;
            }
            catch (Exception ex) { Error = ex.Message; }
        }

        /// <summary>Şu an süren ya da sıradaki etkinlikler (başlangıca göre sıralı).</summary>
        public IEnumerable<CalEvent> Upcoming(DateTime now, int max = 3) =>
            events.Where(e => e.End > now).OrderBy(e => e.Start).Take(max);

        // ---- ayrıştırma

        public static List<CalEvent> Parse(string ics, DateTime now)
        {
            var lines = Unfold(ics);
            var list = new List<CalEvent>();
            var overridden = new HashSet<string>();   // UID|başlangıç (RECURRENCE-ID ile değiştirilen tekrarlar)
            var raw = new List<Dictionary<string, List<(string param, string val)>>>();
            Dictionary<string, List<(string, string)>> cur = null;
            foreach (var l in lines)
            {
                if (l == "BEGIN:VEVENT") { cur = new(); continue; }
                if (l == "END:VEVENT") { if (cur != null) raw.Add(cur); cur = null; continue; }
                if (cur == null) continue;
                int colon = IndexOfValueColon(l);
                if (colon <= 0) continue;
                var head = l[..colon];
                var val = l[(colon + 1)..];
                int semi = head.IndexOf(';');
                var name = (semi < 0 ? head : head[..semi]).ToUpperInvariant();
                var param = semi < 0 ? "" : head[(semi + 1)..];
                if (!cur.TryGetValue(name, out var vs)) cur[name] = vs = new();
                vs.Add((param, val));
            }

            foreach (var e in raw)
                if (e.ContainsKey("RECURRENCE-ID") && TryDate(e["RECURRENCE-ID"][0], out var rid, out _))
                    overridden.Add(Get(e, "UID") + "|" + rid.ToString("s"));

            var horizonEnd = now.AddDays(14);
            var horizonStart = now.AddDays(-1);
            foreach (var e in raw)
            {
                if ((Get(e, "STATUS") ?? "").Equals("CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
                if (!e.TryGetValue("DTSTART", out var ds) || !TryDate(ds[0], out var start, out bool allDay) || allDay) continue;
                DateTime end;
                if (e.TryGetValue("DTEND", out var de) && TryDate(de[0], out var en, out _)) end = en;
                else if (Get(e, "DURATION") is string dur && TryDuration(dur, out var d)) end = start + d;
                else end = start.AddHours(1);
                if (end < start) end = start;
                var len = end - start;

                var title = Unescape(Get(e, "SUMMARY")) ?? "(Başlıksız)";
                var loc = Unescape(Get(e, "LOCATION"));
                var link = FindLink(loc) ?? FindLink(Unescape(Get(e, "DESCRIPTION"))) ?? FindLink(Get(e, "URL"));
                var uid = Get(e, "UID") ?? "";
                bool isOverride = e.ContainsKey("RECURRENCE-ID");

                var ex = new HashSet<string>();
                if (e.TryGetValue("EXDATE", out var exs))
                    foreach (var (p, v) in exs)
                        foreach (var part in v.Split(','))
                            if (TryDate((p, part), out var xd, out _)) ex.Add(xd.ToString("s"));

                var rrule = Get(e, "RRULE");
                if (rrule == null || isOverride)
                {
                    if (end > horizonStart && start < horizonEnd) list.Add(new CalEvent(title, start, end, loc, link));
                    continue;
                }
                foreach (var s in Expand(start, rrule, horizonStart, horizonEnd))
                {
                    var key = s.ToString("s");
                    if (ex.Contains(key) || overridden.Contains(uid + "|" + key)) continue;
                    if (s + len > horizonStart) list.Add(new CalEvent(title, s, s + len, loc, link));
                }
            }
            return list.OrderBy(x => x.Start).ToList();
        }

        /// <summary>"DTSTART;TZID=Europe/Istanbul:20261205T100000" gibi satırlarda değeri ayıran iki nokta (tırnak içindekileri atlar).</summary>
        static int IndexOfValueColon(string l)
        {
            bool q = false;
            for (int i = 0; i < l.Length; i++)
            {
                if (l[i] == '"') q = !q;
                else if (l[i] == ':' && !q) return i;
            }
            return -1;
        }

        static List<string> Unfold(string ics)
        {
            var res = new List<string>();
            foreach (var r in ics.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                if ((r.StartsWith(' ') || r.StartsWith('\t')) && res.Count > 0) res[^1] += r[1..];
                else if (r.Length > 0) res.Add(r);
            }
            return res;
        }

        static string Get(Dictionary<string, List<(string, string)>> e, string k) =>
            e.TryGetValue(k, out var v) && v.Count > 0 ? v[0].Item2 : null;

        static string Unescape(string s) =>
            s?.Replace("\\n", " ").Replace("\\N", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\").Trim();

        static readonly Regex LinkRx = new(@"https?://[^\s""<>]+", RegexOptions.Compiled);

        static string FindLink(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            var all = LinkRx.Matches(s).Select(m => m.Value.TrimEnd('.', ',', ')', ';')).ToList();
            // Toplantı bağlantıları öncelikli
            return all.FirstOrDefault(u => Regex.IsMatch(u, @"meet\.google|teams\.microsoft|teams\.live|zoom\.us|webex|whereby|discord\.gg", RegexOptions.IgnoreCase))
                   ?? all.FirstOrDefault();
        }

        static bool TryDate((string param, string val) p, out DateTime local, out bool allDay)
        {
            local = default; allDay = false;
            var v = p.val.Trim();
            var pr = p.param ?? "";
            if (pr.Contains("VALUE=DATE", StringComparison.OrdinalIgnoreCase) && !pr.Contains("DATE-TIME", StringComparison.OrdinalIgnoreCase) || v.Length == 8)
            {
                allDay = true;
                return DateTime.TryParseExact(v[..Math.Min(8, v.Length)], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out local);
            }
            bool utc = v.EndsWith('Z');
            if (utc) v = v[..^1];
            if (!DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return false;
            if (utc) { local = DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime(); return true; }
            var tz = Regex.Match(pr, @"TZID=""?([^;:""]+)""?", RegexOptions.IgnoreCase);
            if (tz.Success)
            {
                try
                {
                    var zone = TimeZoneInfo.FindSystemTimeZoneById(tz.Groups[1].Value.Trim());
                    local = TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), zone, TimeZoneInfo.Local);
                    return true;
                }
                catch { }
            }
            local = dt;   // saat dilimi yok ya da bilinmiyor: yerel kabul et
            return true;
        }

        static bool TryDuration(string s, out TimeSpan d)
        {
            d = default;
            var m = Regex.Match(s ?? "", @"^([+-])?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$");
            if (!m.Success) return false;
            int N(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
            d = new TimeSpan(N(2) * 7 + N(3), N(4), N(5), N(6));
            return true;
        }

        static readonly string[] DayCodes = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

        /// <summary>Tekrar kuralını [from, to) aralığında açar. Kurala uymayan ayrıntılar (BYSETPOS vb.) yok sayılır.</summary>
        public static IEnumerable<DateTime> Expand(DateTime start, string rrule, DateTime from, DateTime to)
        {
            var r = rrule.Split(';').Select(x => x.Split('=', 2)).Where(x => x.Length == 2)
                         .ToDictionary(x => x[0].ToUpperInvariant(), x => x[1], StringComparer.OrdinalIgnoreCase);
            var freq = r.GetValueOrDefault("FREQ", "").ToUpperInvariant();
            int interval = int.TryParse(r.GetValueOrDefault("INTERVAL"), out var iv) && iv > 0 ? iv : 1;
            int count = int.TryParse(r.GetValueOrDefault("COUNT"), out var c) && c > 0 ? c : int.MaxValue;
            DateTime until = DateTime.MaxValue;
            if (r.TryGetValue("UNTIL", out var u) && TryDate(("", u), out var ud, out bool uAll)) until = uAll ? ud.AddDays(1).AddTicks(-1) : ud;

            var byday = r.TryGetValue("BYDAY", out var bd)
                ? bd.Split(',').Select(x => Array.IndexOf(DayCodes, x.Trim().Length >= 2 ? x.Trim()[^2..].ToUpperInvariant() : "")).Where(i => i >= 0).ToHashSet()
                : null;

            int n = 0, guard = 0;
            var tod = start.TimeOfDay;
            switch (freq)
            {
                case "DAILY":
                    for (var d = start; d <= until && d < to && n < count && guard++ < 5000; d = d.AddDays(interval))
                    {
                        if (byday != null && !byday.Contains((int)d.DayOfWeek)) continue;
                        n++;
                        if (d >= from) yield return d;
                    }
                    break;
                case "WEEKLY":
                {
                    var days = byday is { Count: > 0 } ? byday : new HashSet<int> { (int)start.DayOfWeek };
                    var weekStart = start.Date.AddDays(-(((int)start.DayOfWeek + 6) % 7));   // pazartesi
                    for (var w = weekStart; w <= until && w < to && n < count && guard++ < 3000; w = w.AddDays(7 * interval))
                    {
                        for (int k = 0; k < 7; k++)
                        {
                            var d = w.AddDays(k) + tod;
                            if (!days.Contains((int)d.DayOfWeek) || d < start) continue;
                            if (d > until || d >= to || n >= count) break;
                            n++;
                            if (d >= from) yield return d;
                        }
                    }
                    break;
                }
                case "MONTHLY":
                    for (int i = 0; n < count && guard++ < 1200; i += interval)
                    {
                        var d = start.AddMonths(i);
                        if (d.Day != start.Day) continue;   // 31'i olmayan aylar atlanır
                        if (d > until || d >= to) break;
                        n++;
                        if (d >= from) yield return d;
                    }
                    break;
                case "YEARLY":
                    for (int i = 0; n < count && guard++ < 200; i += interval)
                    {
                        var d = start.AddYears(i);
                        if (d > until || d >= to) break;
                        n++;
                        if (d >= from) yield return d;
                    }
                    break;
                default:
                    if (start >= from && start < to) yield return start;
                    break;
            }
        }
    }

    // ===================================================================== hızlı not

    /// <summary>Tek sayfalık not; Windows hesabına bağlı şifreli (DPAPI) saklanır.</summary>
    public static class NoteStore
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("rantix-note-v1");
        static string FilePath => Path.Combine(Settings.Dir, "note.bin");

        public static string Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return "";
                var raw = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(raw);
            }
            catch { return ""; }
        }

        public static void Save(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
                var enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Entropy, DataProtectionScope.CurrentUser);
                var tmp = FilePath + ".tmp";
                File.WriteAllBytes(tmp, enc);
                File.Move(tmp, FilePath, true);
            }
            catch { }
        }
    }

    // ===================================================================== dosya rafı

    public class ShelfItem
    {
        public string Path { get; set; }
        public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\'));
        public bool IsFolder => Directory.Exists(Path);
        public string Glyph => IsFolder ? "" : IsImage ? "" : "";
        public bool IsImage => new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" }.Contains(System.IO.Path.GetExtension(Path).ToLowerInvariant());
        public string Tip => Path + "\nSürükle: başka yere bırak · çift tık: aç · sağ tık: seçenekler";
    }

    /// <summary>
    /// Raf: dosyalar yerinde kalır, raf yalnızca yollarını tutar (taşınmaz, kopyalanmaz).
    /// Sürüklenen metin/resim gibi dosyası olmayan öğeler rantix klasöründe "raf" altına kaydedilir.
    /// </summary>
    public class ShelfStore
    {
        public const int Max = 24;
        public System.Collections.ObjectModel.ObservableCollection<ShelfItem> Items { get; } = new();
        static string FilePath => Path.Combine(Settings.Dir, "shelf.json");
        public static string TempDir => Path.Combine(Settings.Dir, "raf");

        public void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var paths = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FilePath)) ?? new();
                foreach (var p in paths.Where(p => File.Exists(p) || Directory.Exists(p)).Take(Max)) Items.Add(new ShelfItem { Path = p });
            }
            catch { }
        }

        void Save()
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Items.Select(i => i.Path).ToList())); } catch { }
        }

        /// <summary>Eklenen öğe sayısı.</summary>
        public int Add(IEnumerable<string> paths)
        {
            int n = 0;
            foreach (var p in paths)
            {
                if (string.IsNullOrWhiteSpace(p) || !(File.Exists(p) || Directory.Exists(p))) continue;
                var existing = Items.FirstOrDefault(i => string.Equals(i.Path, p, StringComparison.OrdinalIgnoreCase));
                if (existing != null) Items.Remove(existing);
                Items.Insert(0, new ShelfItem { Path = p });
                n++;
            }
            while (Items.Count > Max) Items.RemoveAt(Items.Count - 1);
            if (n > 0) Save();
            return n;
        }

        public void Remove(ShelfItem i)
        {
            Items.Remove(i);
            Save();
            DeleteIfOurs(i.Path);
        }

        public void Clear()
        {
            var all = Items.ToList();
            Items.Clear();
            Save();
            foreach (var i in all) DeleteIfOurs(i.Path);
        }

        /// <summary>Taşınarak bırakılmış (artık yerinde olmayan) öğeleri düşürür.</summary>
        public void Prune()
        {
            bool changed = false;
            foreach (var i in Items.Where(i => !File.Exists(i.Path) && !Directory.Exists(i.Path)).ToList()) { Items.Remove(i); changed = true; }
            if (changed) Save();
        }

        /// <summary>Rafın kendi oluşturduğu (metin/resim) dosyaları raftan çıkınca siler; kullanıcının dosyalarına dokunmaz.</summary>
        static void DeleteIfOurs(string p)
        {
            try
            {
                var full = Path.GetFullPath(p);
                if (full.StartsWith(Path.GetFullPath(TempDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                    File.Delete(full);
            }
            catch { }
        }
    }

    // ===================================================================== parlaklık değişimi

    /// <summary>Dizüstü parlaklık tuşlarıyla değişen parlaklığı bildirir (WMI olayı). Harici monitörlerde hiç tetiklenmez.</summary>
    public sealed class BrightnessWatcher : IDisposable
    {
        ManagementEventWatcher w;
        public event Action<int> Changed;

        public void Start()
        {
            try
            {
                w = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new WqlEventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
                w.EventArrived += (s, e) =>
                {
                    try { Changed?.Invoke(Convert.ToInt32(e.NewEvent.Properties["Brightness"].Value)); } catch { }
                };
                w.Start();
            }
            catch { w?.Dispose(); w = null; }
        }

        public void Dispose()
        {
            try { w?.Stop(); } catch { }
            w?.Dispose();
            w = null;
        }
    }
}
