using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Win32;

namespace Rantix
{
    public class Settings
    {
        public string Style { get; set; } = "notch";      // "notch" | "island"
        /// <summary>"dark" | "light" | "custom" (bkz. Theme).</summary>
        public string Theme { get; set; } = "dark";
        /// <summary>Özel temada çentik zemini (hex).</summary>
        public string ThemePrimary { get; set; } = "#1E1B4B";
        /// <summary>Özel temada yazı ve simge rengi (hex).</summary>
        public string ThemeSecondary { get; set; } = "#E0E7FF";
        /// <summary>Renk editöründe son kullanılan renkler (en yenisi başta).</summary>
        public System.Collections.Generic.List<string> RecentColors { get; set; } = new();
        public double Width { get; set; } = 190;
        public double Height { get; set; } = 32;
        public double CornerRadius { get; set; } = 14;
        public int HoverDelayMs { get; set; } = 120;
        public bool AutoHide { get; set; } = false;
        public bool HideInFullscreen { get; set; } = true;
        public bool TrackToasts { get; set; } = true;
        public bool ClipboardEnabled { get; set; } = true;
        public bool ScreenshotToasts { get; set; } = true;
        public bool MusicSuggestions { get; set; } = true;
        /// <summary>
        /// Müzik çalarken kapalı çentiğin ortasında ne görünsün: "status" (süre çubuğu) | "lyrics" (akan şarkı sözü) |
        /// "both" (söz + altında ince süre çizgisi) | "none" (sade: yalnızca kapak ve ekolayzer).
        /// Zamanlı sözü olmayan şarkılarda söz modları süre çubuğuna döner.
        /// </summary>
        public string CollapsedMusic { get; set; } = "status";
        /// <summary>İmleç gelince kartı aç. Kapalıysa kart yalnızca kısayolla açılır.</summary>
        public bool OpenOnHover { get; set; } = true;
        /// <summary>Başka bilgisayardan gelen (sohbet dışı) metni panoya kopyala.</summary>
        public bool CopyReceivedText { get; set; } = true;
        /// <summary>Mesajlaşma ayrı pencere yerine çentiğin içinde açılsın.</summary>
        public bool ChatInNotch { get; set; } = true;
        /// <summary>Eşli bilgisayarlarla çevrimiçi/boşta durumunu karşılıklı paylaş.</summary>
        public bool ShareOnlineStatus { get; set; } = true;
        /// <summary>"… dinliyor / izliyor / oynuyor / …'da" etkinliğini eşli bilgisayarlarla (uçtan uca şifreli) paylaş.</summary>
        public bool ShareActivity { get; set; } = true;
        /// <summary>Linux: "pencere kapatılınca arka planda çalışır" bildirimi bir kez gösterildi.</summary>
        public bool HideHintShown { get; set; }
        /// <summary>Linux: ekranın üstünde çentik.</summary>
        public bool LinuxNotch { get; set; } = true;
        /// <summary>Çentiğin yatay konumu (merkezin ekran genişliğine oranı). Negatif = ortada.</summary>
        public double NotchX { get; set; } = -1;
        /// <summary>Çentiğin durduğu ekran kenarı: "top" | "left" | "right".</summary>
        public string Dock { get; set; } = "top";
        /// <summary>Yan kenardayken dikey konum (merkezin ekran yüksekliğine oranı). Negatif = ortada.</summary>
        public double NotchY { get; set; } = -1;
        /// <summary>Windows bildirimlerini çentikte göster.</summary>
        public bool MirrorNotifications { get; set; } = true;
        /// <summary>Çentikte gösterilmeyecek uygulamalar (virgülle ayrılmış görünen adlar).</summary>
        public string NotifyMutedApps { get; set; } = "";
        /// <summary>Açılışta GitHub'da yeni sürüm var mı bak, varsa sor.</summary>
        public bool AutoUpdate { get; set; } = true;
        /// <summary>"Bu sürümü atla" denen sürüm etiketi.</summary>
        public string SkipVersion { get; set; } = "";
        /// <summary>Şarj kablosu takılınca/çıkınca, pil azalınca ve dolunca çentikte göster.</summary>
        public bool BatteryToasts { get; set; } = true;
        /// <summary>İndirilenler klasörüne yeni dosya inince çentikte göster.</summary>
        public bool DownloadToasts { get; set; } = true;
        /// <summary>Kapalı çentiğin üstünde fare tekerleği sesi açar/kısar, orta tık müziği durdurur/sürdürür.</summary>
        public bool NotchWheelVolume { get; set; } = true;
        /// <summary>Kopyalanan metni Cihazlarım'daki diğer bilgisayarlarımın panosuna da gönder (ve onlarınkini al).</summary>
        public bool ClipboardSync { get; set; } = false;
        /// <summary>Çalan şarkıyı Cihazlarım'la paylaş ve onların müziğini buradan kontrol etmeye izin ver.</summary>
        public bool ShareMedia { get; set; } = true;
        /// <summary>Kamera açılınca hangi programın açtığını çentikte göster.</summary>
        public bool CameraToasts { get; set; } = true;
        /// <summary>Parlaklık tuşlarıyla değişince çentikte göster (dizüstü).</summary>
        public bool BrightnessToasts { get; set; } = true;
        /// <summary>Bluetooth kulaklık bağlanınca ve pili azalınca göster.</summary>
        public bool HeadsetToasts { get; set; } = true;
        /// <summary>Eşli kişilerden dürtme / tepki ve şarkı önerisi al.</summary>
        public bool AllowPokes { get; set; } = true;
        /// <summary>iCal (.ics) takvim adresi ya da dosya yolu. Boşsa takvim kapalı.</summary>
        public string CalendarUrl { get; set; } = "";
        /// <summary>Etkinlikten kaç dakika önce haber verilsin (0 = yalnızca başlarken).</summary>
        public int CalendarLeadMinutes { get; set; } = 10;
        public int FocusMinutes { get; set; } = 25;
        public int ApiPort { get; set; } = 7781;
        /// <summary>Tarayıcı eklentisinin bağlandığı yerel WebSocket portu (yalnızca 127.0.0.1).</summary>
        public int BridgePort { get; set; } = 7785;
        /// <summary>Eklentiyle paylaşılan gizli anahtar; ilk kurulumda üretilir, eklenti klasörüne yazılır.</summary>
        public string BridgeToken { get; set; } = "";
        public string HotkeyMic { get; set; } = "Ctrl+Alt+M";
        public string HotkeyColor { get; set; } = "Ctrl+Alt+C";
        public string HotkeyToggle { get; set; } = "Ctrl+Alt+N";

        // ---- Bilgisayarlar arası gönderim ----
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public int TransferPort { get; set; } = 7783;
        public int DiscoveryPort { get; set; } = 7782;
        public string ReceiveFolder { get; set; } = "";
        /// <summary>Farklı ağlar için aktarma sunucusu. null = varsayılan, "" = kapalı.</summary>
        public string RelayUrl { get; set; }
        public string RelaySecret { get; set; } = "";
        /// <summary>Hesap anahtarı (DPAPI ile korunur): kendi cihazlarım arasında ortak. İlk cihaz bağlanınca oluşur.</summary>
        public string AccountKey { get; set; } = "";
        /// <summary>Hesap anahtarının oluşturulduğu an (Unix ms). İki hesap birleşirken eski olan kazanır.</summary>
        public long AccountKeyTs { get; set; }

        /// <summary>Yerleşik aktarma sunucusu (boşsa yalnızca aynı ağ).</summary>
        public const string DefaultRelay = "https://rantix-relay-production.up.railway.app";

        [System.Text.Json.Serialization.JsonIgnore]
        public string EffectiveRelay =>
            Environment.GetEnvironmentVariable("RANTIX_RELAY") ?? RelayUrl ?? DefaultRelay;

        public static Settings Current { get; private set; } = new Settings();

        /// <summary>Test için ikinci bir örnek: RANTIX_PROFILE=b ayrı ayar klasörü ve portlar kullanır.</summary>
        public static string Profile => Environment.GetEnvironmentVariable("RANTIX_PROFILE") ?? "";

        public static string Dir
        {
            get
            {
                // Linux'ta ~/.config yoksa GetFolderPath boş döner: oluşturarak iste (göreli klasöre yazılmasın)
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
                                     Profile == "" ? "rantix" : "rantix-" + Profile);
                Directory.CreateDirectory(d);
                return d;
            }
        }

        static string FilePath => Path.Combine(Dir, "settings.json");

        /// <summary>Ayar dosyası var ama okunamadı: bu oturumda hiçbir şey diske yazılmaz (gerçek kimlik ezilmesin).</summary>
        public static bool ReadOnly { get; private set; }

        public static void Load()
        {
            bool fresh = !File.Exists(FilePath);
            Exception err = null;
            if (!fresh)
            {
                // Açılışta dosya kısa süre kilitli olabilir (antivirüs, eşitleme): birkaç kez dene
                for (int i = 0; i < 10; i++)
                {
                    try
                    {
                        Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? throw new InvalidDataException("boş ayar dosyası");
                        err = null;
                        break;
                    }
                    catch (Exception ex) { err = ex; System.Threading.Thread.Sleep(300); }
                }
                if (err != null) { Current = new Settings(); ReadOnly = true; }
            }
            StartLog($"dir={Dir} fresh={fresh} readOnly={ReadOnly} id={Current.DeviceId} err={err?.GetType().Name}: {err?.Message}");

            bool dirty = false;
            if (fresh && Profile != "") { Current.ApiPort += 10; Current.TransferPort += 10; Current.BridgePort += 10; dirty = true; }
            if (string.IsNullOrEmpty(Current.DeviceId) || Current.DeviceId.Length != 9)
            {
                Current.DeviceId = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000).ToString();
                dirty = true;
            }
            if (string.IsNullOrEmpty(Current.RelaySecret))
            {
                Current.RelaySecret = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                dirty = true;
            }
            if (string.IsNullOrWhiteSpace(Current.DeviceName))
            {
                Current.DeviceName = Environment.MachineName + (Profile == "" ? "" : " (" + Profile + ")");
                dirty = true;
            }
            if (dirty) Save();
        }

        public static string FormatId(string id) =>
            id != null && id.Length == 9 ? $"{id[..3]} {id[3..6]} {id[6..]}" : id;

        /// <summary>PC ID ekranda gizliyse noktalarla gösterir (bkz. IdPrivacy).</summary>
        public static string ShownId(string id) => IdPrivacy.Visible ? FormatId(id) : IdPrivacy.Mask;

        [System.Text.Json.Serialization.JsonIgnore]
        public string ReceiveDir
        {
            get
            {
                var d = string.IsNullOrWhiteSpace(ReceiveFolder)
#if LINUX
                    ? Path.Combine(LinuxPaths.Downloads, "rantix")
#else
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "rantix")
#endif
                    : ReceiveFolder;
                Directory.CreateDirectory(d);
                return d;
            }
        }

        /// <summary>Açılış tanısı: %TEMP%\rantix-start.log (son 50 satır).</summary>
        public static void StartLog(string line)
        {
            try
            {
                var f = Path.Combine(Path.GetTempPath(), "rantix-start" + (Profile == "" ? "" : "-" + Profile) + ".log");
                var lines = File.Exists(f) ? File.ReadAllLines(f).TakeLast(49).ToList() : new System.Collections.Generic.List<string>();
                lines.Add($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] pid={Environment.ProcessId} parent? exe={Environment.ProcessPath} {line}");
                File.WriteAllLines(f, lines);
            }
            catch { }
        }

        public static void Save()
        {
            if (ReadOnly) return;
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }
    }

#if !LINUX
    /// <summary>Programı bu bilgisayardan kaldırır: ayarlar, geçmişler, otomatik başlatma ve program dosyası.</summary>
    public static class Uninstaller
    {
        /// <summary>
        /// Otomatik başlatmayı hemen kapatır; dosyaları rantix kapandıktan sonra silecek gizli bir işlem başlatır.
        /// Çağırdıktan sonra uygulama kapatılmalı. Gelen dosyalar (İndirilenler\rantix) silinmez.
        /// </summary>
        public static void Run()
        {
            try { AutoStart.Set(false); } catch { }

            var exe = Environment.ProcessPath;
            var exeDir = Path.GetDirectoryName(exe);
            var readme = Path.Combine(exeDir, "OKU-BENI.txt");
            static string Q(string s) => "'" + s.Replace("'", "''") + "'";

            // Süreç bitince: veri klasörü, program dosyası, yanındaki OKU-BENI ve boş kalırsa klasör
            var script =
                $"Wait-Process -Id {Environment.ProcessId} -Timeout 30 -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 500; " +
                $"Remove-Item -LiteralPath {Q(Settings.Dir)} -Recurse -Force -ErrorAction SilentlyContinue; " +
                $"Remove-Item -LiteralPath {Q(exe)} -Force -ErrorAction SilentlyContinue; " +
                $"Remove-Item -LiteralPath {Q(readme)} -Force -ErrorAction SilentlyContinue; " +
                $"if (-not (Get-ChildItem -LiteralPath {Q(exeDir)} -Force -ErrorAction SilentlyContinue)) {{ Remove-Item -LiteralPath {Q(exeDir)} -Force -ErrorAction SilentlyContinue }}";
            var enc = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {enc}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath()
            });
        }
    }

    public static class AutoStart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool IsEnabled
        {
            get
            {
                using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue("rantix") != null;
            }
        }

        public static void Set(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue("rantix", "\"" + Environment.ProcessPath + "\"");
                else k.DeleteValue("rantix", false);
            }
            try { RemoveLegacyTask(); } catch { }
        }

        // v3.1 sonrası kısa süre "oturum açılınca" zamanlanmış görevi de oluşturuluyordu. Görevle başlatılan
        // kopya bu makinede %AppData%'yı farklı (sanallaştırılmış) görüp yanlış kimlikle açıldığı için
        // bu yedek kaldırıldı; eski sürümlerin bıraktığı görev burada silinir. Otomatik başlatma yalnızca Run anahtarıyla.

        static string TaskName => "rantix" + (Settings.Profile == "" ? "" : "-" + Settings.Profile);

        /// <summary>Eski sürümlerin oluşturduğu zamanlanmış görev varsa siler.</summary>
        public static void RemoveLegacyTask()
        {
            if (Schtasks($"/Query /TN \"{TaskName}\"") == 0) DeleteTask();
        }

        public static void DeleteTask() => Schtasks($"/Delete /TN \"{TaskName}\" /F");

        static int Schtasks(string args)
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            });
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            return p.ExitCode;
        }
    }
#endif
}

namespace Rantix
{
    /// <summary>
    /// PC ID'ler (bu bilgisayarın ve eşlilerin) ekranda varsayılan olarak gizli durur: yayın yaparken ya da
    /// ekran paylaşırken görünmesin. ID'nin yanındaki göz düğmesi bu oturum boyunca gösterir/gizler;
    /// program her açılışta yine gizli başlar. Kopyalama her zaman gerçek ID'yi kopyalar.
    /// </summary>
    public static class IdPrivacy
    {
        public const string Mask = "••• ••• •••";
        public const string EyeOpen = "", EyeClosed = "";

        static bool visible;
        public static bool Visible
        {
            get => visible;
            set { if (visible == value) return; visible = value; Changed?.Invoke(); }
        }

        /// <summary>Göster/gizle değişti (UI iş parçacığında).</summary>
        public static event Action Changed;

        public static void Toggle() => Visible = !Visible;

        /// <summary>Göz düğmesinde gösterilecek simge: gizliyken "göster", açıkken "gizle".</summary>
        public static string Glyph => Visible ? EyeClosed : EyeOpen;
        public static string Tip => Visible ? "ID'yi gizle" : "ID'yi göster";
    }
}
