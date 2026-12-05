using System;
using System.IO;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Rantix
{
    public partial class App : Application
    {
        public static PeerService Peers { get; private set; }
        MainWindow main;

        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public static void Log(Exception ex)
        {
            try { File.AppendAllText(Path.Combine(Settings.Dir, "hata.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n"); } catch { }
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log(e.ExceptionObject as Exception);
                Dispatcher.UIThread.UnhandledException += (s, e) => { Log(e.Exception); e.Handled = true; };

                Settings.Load();
                Desktop.IconPath = ExportIcon();
                Peers = new PeerService();
                main = new MainWindow(Peers);
                Peers.Start(System.Windows.Threading.Dispatcher.Current);
                SingleInstance.Listen(() => Dispatcher.UIThread.Post(ShowMain));
                if (!Program.StartHidden) main.Show();
                desktop.Exit += (s, e) => { try { Peers.Stop(); } catch { } };
            }
            base.OnFrameworkInitializationCompleted();
        }

        /// <summary>Bildirimler ve otomatik başlatma için simgeyi diske çıkarır.</summary>
        static string ExportIcon()
        {
            try
            {
                var f = Path.Combine(Settings.Dir, "rantix.png");
                using var s = Avalonia.Platform.AssetLoader.Open(new Uri("avares://rantix/Assets/rantix.png"));
                using var o = File.Create(f);
                s.CopyTo(o);
                return f;
            }
            catch { return null; }
        }

        public void ShowMain()
        {
            if (!main.IsVisible) main.Show();
            if (main.WindowState == Avalonia.Controls.WindowState.Minimized) main.WindowState = Avalonia.Controls.WindowState.Normal;
            main.Activate();
        }

        public void Quit()
        {
            try { Peers.Stop(); } catch { }
            (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        }

        void Tray_Clicked(object sender, EventArgs e) => ShowMain();
        void TrayOpen_Click(object sender, EventArgs e) => ShowMain();
        void TrayQuit_Click(object sender, EventArgs e) => Quit();
    }
}
