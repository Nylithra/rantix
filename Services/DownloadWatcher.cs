using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Rantix
{
    /// <summary>
    /// İndirilenler klasörünü izler; tarayıcının geçici dosyası (.crdownload, .part…) son adına geçince
    /// ya da yeni bir dosya yazılıp bitince <see cref="Completed"/> olayını UI iş parçacığında verir.
    /// </summary>
    public class DownloadWatcher
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
        static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

        static readonly HashSet<string> TempExt = new(StringComparer.OrdinalIgnoreCase)
        {
            ".crdownload", ".part", ".partial", ".tmp", ".download", ".opdownload", ".!ut", ".aria2", ".dtapart"
        };

        public event Action<string> Completed;
        FileSystemWatcher watcher;
        Dispatcher ui;
        readonly Dictionary<string, DateTime> recent = new(StringComparer.OrdinalIgnoreCase);
        public string Folder { get; private set; }

        public static string DownloadsFolder()
        {
            try
            {
                if (SHGetKnownFolderPath(DownloadsId, 0, IntPtr.Zero, out var p) == 0)
                {
                    var s = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public void Start(Dispatcher d)
        {
            ui = d;
            Folder = DownloadsFolder();
            try
            {
                if (!Directory.Exists(Folder)) return;
                watcher = new FileSystemWatcher(Folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size };
                watcher.Created += (s, e) => Consider(e.FullPath);
                watcher.Renamed += (s, e) => Consider(e.FullPath);
                watcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        public void Stop() { try { watcher?.Dispose(); } catch { } watcher = null; }

        static bool Ignored(string path)
        {
            var name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(name) || name.StartsWith("~$") || name.StartsWith(".")) return true;
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase)) return true;   // Chrome/Edge geçici adı
            return TempExt.Contains(Path.GetExtension(name));
        }

        void Consider(string path)
        {
            if (Ignored(path)) return;
            lock (recent)
            {
                if (recent.TryGetValue(path, out var t) && (DateTime.Now - t).TotalSeconds < 15) return;
                recent[path] = DateTime.Now;
            }
            _ = Task.Run(() => WaitAndRaise(path));
        }

        async Task WaitAndRaise(string path)
        {
            // Dosya hâlâ yazılıyor olabilir (Firefox önce boş son dosyayı, sonra .part'ı oluşturur): boyut sabitlenene,
            // yanında .part kalmayana ve dosya açılabilir olana kadar bekle (en çok ~10 dk).
            long last = -1;
            int stable = 0;
            for (int i = 0; i < 600; i++)
            {
                await Task.Delay(1000);
                try
                {
                    if (Directory.Exists(path)) return;
                    if (!File.Exists(path)) return;
                    if (File.Exists(path + ".part")) { stable = 0; continue; }
                    var len = new FileInfo(path).Length;
                    if (len > 0 && len == last)
                    {
                        if (++stable >= 2)
                        {
                            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { }
                            _ = ui.BeginInvoke(() => Completed?.Invoke(path));
                            return;
                        }
                    }
                    else stable = 0;
                    last = len;
                }
                catch (IOException) { stable = 0; }
                catch { return; }
            }
        }
    }
}
