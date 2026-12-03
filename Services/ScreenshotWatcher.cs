using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Rantix
{
    /// <summary>
    /// Ekran görüntülerini algılar:
    ///  • Win+PrtSc ve Ekran Alıntısı Aracı'nın otomatik kaydı → Resimler\Ekran Görüntüleri klasörü
    ///  • Win+Shift+S / PrtSc → panoya gelen görüntü (yalnızca ekran yakalama araçlarından)
    /// Aynı çekim iki yoldan da gelirse tek bildirim gösterilir; dosya sonradan gelirse bildirime eklenir.
    /// </summary>
    public class ScreenshotWatcher
    {
        [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        static readonly string[] ToolNames =
        {
            "SnippingTool", "ScreenClippingHost", "ScreenSketch", "ShareX", "Greenshot", "Lightshot", "Flameshot", "explorer"
        };

        /// <summary>(önizleme, dosya yolu ya da null)</summary>
        public event Action<ImageSource, string> Captured;
        /// <summary>Az önce gösterilen çekimin dosyası diske yazıldı.</summary>
        public event Action<string> FileSaved;

        FileSystemWatcher watcher;
        Dispatcher ui;
        DateTime lastShown = DateTime.MinValue;
        string lastPath;

        public string Folder { get; private set; }

        public void Start(Dispatcher d)
        {
            ui = d;
            Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            try
            {
                Directory.CreateDirectory(Folder);
                watcher = new FileSystemWatcher(Folder) { EnableRaisingEvents = true, IncludeSubdirectories = false };
                watcher.Created += (s, e) => OnFile(e.FullPath);
                watcher.Renamed += (s, e) => OnFile(e.FullPath);
            }
            catch { }
        }

        public void Stop() => watcher?.Dispose();

        static bool IsImage(string p)
        {
            var ext = Path.GetExtension(p).ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg";
        }

        void OnFile(string path)
        {
            if (!IsImage(path)) return;
            Task.Run(async () =>
            {
                ImageSource img = null;
                for (int i = 0; i < 20 && img == null; i++) // dosya hâlâ yazılıyor olabilir
                {
                    await Task.Delay(120);
                    img = LoadFile(path);
                }
                if (img == null) return;
                _ = ui.BeginInvoke(() =>
                {
                    if (path.Equals(lastPath, StringComparison.OrdinalIgnoreCase)) return;
                    lastPath = path;
                    if ((DateTime.Now - lastShown).TotalSeconds < 4) { FileSaved?.Invoke(path); return; }
                    lastShown = DateTime.Now;
                    Captured?.Invoke(img, path);
                });
            });
        }

        internal static ImageSource LoadFile(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length == 0) return null;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = fs;
                bi.DecodePixelWidth = 360;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        /// <summary>Pano değiştiğinde çağrılır (UI iş parçacığında).</summary>
        public void OnClipboardChanged()
        {
            try
            {
                if (!System.Windows.Clipboard.ContainsImage() || !FromCaptureTool()) return;
                if ((DateTime.Now - lastShown).TotalSeconds < 2) return;
                var src = System.Windows.Clipboard.GetImage();
                if (src == null) return;
                // Panodaki DIB'lerin alfa kanalı çoğu zaman bozuk: Bgr32'ye çevir, önizleme için küçült
                double scale = Math.Min(1.0, 360.0 / Math.Max(1, src.PixelWidth));
                BitmapSource img = new FormatConvertedBitmap(src, PixelFormats.Bgr32, null, 0);
                if (scale < 1) img = new TransformedBitmap(img, new ScaleTransform(scale, scale));
                var frozen = BitmapFrame.Create(img);
                frozen.Freeze();
                lastShown = DateTime.Now;
                Captured?.Invoke(frozen, null);
            }
            catch { }
        }

        static bool FromCaptureTool()
        {
            var owner = GetClipboardOwner();
            if (owner == IntPtr.Zero) return true; // PrtSc tuşu (sistem) sahipsiz bırakır
            GetWindowThreadProcessId(owner, out uint pid);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                foreach (var n in ToolNames)
                    if (p.ProcessName.Equals(n, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }
            return false;
        }
    }
}
