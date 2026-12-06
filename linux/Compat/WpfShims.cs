// Ortak çekirdek (Services/*) WPF türlerini kullanır. Linux'ta bunlar Avalonia üzerine ince bir katmandır;
// böylece çekirdek kod iki sürümde de aynı dosyalardan derlenir.
using System;
using System.IO;
using AvDispatcher = Avalonia.Threading.Dispatcher;

namespace System.Windows.Threading
{
    public enum DispatcherPriority { Background, Normal }

    public sealed class Dispatcher
    {
        public static Dispatcher Current { get; } = new();
        public bool CheckAccess() => AvDispatcher.UIThread.CheckAccess();
        /// <summary>WPF'teki gibi bir değer döner (çağıranlar "_ = ui.BeginInvoke(...)" yazabilsin).</summary>
        public object BeginInvoke(Action a) { AvDispatcher.UIThread.Post(a); return null; }
        public object BeginInvoke(Action a, DispatcherPriority _) { AvDispatcher.UIThread.Post(a, Avalonia.Threading.DispatcherPriority.Background); return null; }
        public void Invoke(Action a) { if (CheckAccess()) a(); else AvDispatcher.UIThread.Invoke(a); }
        public T Invoke<T>(Func<T> f) => CheckAccess() ? f() : AvDispatcher.UIThread.Invoke(f);
    }

    public sealed class DispatcherTimer
    {
        readonly Avalonia.Threading.DispatcherTimer t = new();
        public DispatcherTimer() { t.Tick += (s, e) => Tick?.Invoke(this, EventArgs.Empty); }
        public DispatcherTimer(DispatcherPriority p, Dispatcher d) : this() { }
        public TimeSpan Interval { get => t.Interval; set => t.Interval = value; }
        public event EventHandler Tick;
        public void Start() => t.Start();
        public void Stop() => t.Stop();
    }
}

namespace System.Windows.Media
{
    public class Brush
    {
        public Avalonia.Media.IBrush Value { get; protected set; }
        public void Freeze() { }
    }

    public sealed class SolidColorBrush : Brush
    {
        public SolidColorBrush(Color c) { Value = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Avalonia.Media.Color.FromArgb(c.A, c.R, c.G, c.B)); }
    }

    public struct Color
    {
        public byte A, R, G, B;
        public static Color FromRgb(byte r, byte g, byte b) => new() { A = 255, R = r, G = g, B = b };
        public static Color FromArgb(byte a, byte r, byte g, byte b) => new() { A = a, R = r, G = g, B = b };
    }

    public static class Brushes
    {
        public static readonly Brush Transparent = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
    }

    /// <summary>Sohbetteki resim önizlemesi (küçültülmüş).</summary>
    public sealed class ImageSource
    {
        public Avalonia.Media.Imaging.Bitmap Bitmap { get; init; }
    }
}

namespace Rantix
{
    /// <summary>Windows sürümündeki ekran görüntüsü izleyicisinin yalnızca resim yükleme kısmı.</summary>
    public static class ScreenshotWatcher
    {
        public static System.Windows.Media.ImageSource LoadFile(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                return new System.Windows.Media.ImageSource { Bitmap = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(fs, 480) };
            }
            catch { return null; }
        }
    }
}

namespace Microsoft.Win32
{
    public enum PowerModes { Resume, StatusChange, Suspend }
    public sealed class PowerModeChangedEventArgs : EventArgs { public PowerModes Mode { get; init; } }
    public delegate void PowerModeChangedEventHandler(object sender, PowerModeChangedEventArgs e);
    /// <summary>Linux'ta uykudan uyanma bildirimi yok; çekirdek bunu yalnızca "tekrar çevrimiçiyim" duyurusu için kullanır.</summary>
    public static class SystemEvents
    {
        public static event PowerModeChangedEventHandler PowerModeChanged { add { } remove { } }
    }
}
