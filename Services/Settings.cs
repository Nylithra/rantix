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
        /// <summary>İmleç gelince kartı aç. Kapalıysa kart yalnızca kısayolla açılır.</summary>
        public bool OpenOnHover { get; set; } = true;
        /// <summary>Başka bilgisayardan gelen (sohbet dışı) metni panoya kopyala.</summary>
        public bool CopyReceivedText { get; set; } = true;
        /// <summary>Mesajlaşma ayrı pencere yerine çentiğin içinde açılsın.</summary>
        public bool ChatInNotch { get; set; } = true;
        /// <summary>Çentiğin yatay konumu (merkezin ekran genişliğine oranı). Negatif = ortada.</summary>
        public double NotchX { get; set; } = -1;
        /// <summary>Windows bildirimlerini çentikte göster.</summary>
        public bool MirrorNotifications { get; set; } = true;
        /// <summary>Çentikte gösterilmeyecek uygulamalar (virgülle ayrılmış görünen adlar).</summary>
        public string NotifyMutedApps { get; set; } = "";
        /// <summary>Açılışta GitHub'da yeni sürüm var mı bak, varsa sor.</summary>
        public bool AutoUpdate { get; set; } = true;
        /// <summary>"Bu sürümü atla" denen sürüm etiketi.</summary>
        public string SkipVersion { get; set; } = "";
        public int FocusMinutes { get; set; } = 25;
        public int ApiPort { get; set; } = 7781;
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
                var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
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
            if (fresh && Profile != "") { Current.ApiPort += 10; Current.TransferPort += 10; dirty = true; }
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

        [System.Text.Json.Serialization.JsonIgnore]
        public string ReceiveDir
        {
            get
            {
                var d = string.IsNullOrWhiteSpace(ReceiveFolder)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "rantix")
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
            try { if (on) EnsureTask(); else DeleteTask(); } catch { }
        }

        // Windows bazen oturum açılışında Run listesini atlıyor (hızlı başlatma / uykudan dönüş sonrası).
        // Yedek olarak bu kullanıcı için "oturum açılınca" zamanlanmış görev de tutulur.
        // İkisi birden çalışırsa ikinci kopya tek-örnek kilidi yüzünden kendini kapatır.

        static string TaskName => "rantix" + (Settings.Profile == "" ? "" : "-" + Settings.Profile);

        /// <summary>Zamanlanmış görevi şu anki program yoluyla oluşturur/günceller (yönetici izni gerekmez).</summary>
        public static void EnsureTask()
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            string X(string s) => System.Security.SecurityElement.Escape(s);
            var exe = Environment.ProcessPath;
            var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>rantix çentiğini oturum açılınca başlatır.</Description></RegistrationInfo>
  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{X(user)}</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>
  <Principals><Principal id=""Author""><UserId>{X(user)}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <Enabled>true</Enabled>
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author""><Exec><Command>{X(exe)}</Command><WorkingDirectory>{X(Path.GetDirectoryName(exe))}</WorkingDirectory></Exec></Actions>
</Task>";
            var file = Path.Combine(Path.GetTempPath(), "rantix-task.xml");
            File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
            try { Schtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F"); }
            finally { try { File.Delete(file); } catch { } }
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
}
