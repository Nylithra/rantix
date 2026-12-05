using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Avalonia;

namespace Rantix
{
    static class Program
    {
        public static bool StartHidden;

        [STAThread]
        public static int Main(string[] args)
        {
            StartHidden = Array.IndexOf(args, "--hidden") >= 0;
            // Tek kopya: zaten açıksa onun penceresini öne getir ve çık
            if (SingleInstance.TryNotifyExisting()) return 0;
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        }

        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
    }

    /// <summary>~/.config/rantix/ui.sock üzerinden ikinci açılışta mevcut pencereyi gösterir.</summary>
    static class SingleInstance
    {
        static string SockPath => Path.Combine(Settings.Dir, "ui.sock");
        static Socket server;

        public static bool TryNotifyExisting()
        {
            try
            {
                using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                s.Connect(new UnixDomainSocketEndPoint(SockPath));
                s.Send(Encoding.ASCII.GetBytes("show\n"));
                return true;
            }
            catch { return false; }
        }

        public static void Listen(Action onShow)
        {
            try
            {
                if (File.Exists(SockPath)) File.Delete(SockPath);
                server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                server.Bind(new UnixDomainSocketEndPoint(SockPath));
                File.SetUnixFileMode(SockPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                server.Listen(4);
                _ = Task.Run(async () =>
                {
                    while (true)
                    {
                        try { using var c = await server.AcceptAsync(); onShow(); }
                        catch { await Task.Delay(500); }
                    }
                });
            }
            catch { }
        }
    }
}
