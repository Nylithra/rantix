using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows;
using WinForms = System.Windows.Forms;

namespace Rantix
{
    public partial class App : Application
    {
        Mutex mutex;
        NotchWindow notch;
        WinForms.NotifyIcon tray;
        SettingsWindow settingsWindow;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            Settings.Load();

            // Komut satırı: rantix notify "Başlık" "metin"
            if (e.Args.Length > 0)
            {
                int code = ApiServer.RunCli(e.Args);
                Shutdown(code);
                return;
            }

            mutex = new Mutex(true, "rantix-single-instance" + Settings.Profile, out bool created);
            if (!created) { Shutdown(); return; }

            Theme.Apply();

            DispatcherUnhandledException += (s, ex) => { Log(ex.Exception); ex.Handled = true; };

            notch = new NotchWindow();
            notch.Show();
            CreateTray();

            // Eski sürümün bıraktığı "oturum açılınca" zamanlanmış görevini temizle (yanlış kimlikle başlatıyordu)
            System.Threading.Tasks.Task.Run(() => { try { AutoStart.RemoveLegacyTask(); } catch { } });

            if (Settings.Current.AutoUpdate)
            {
                var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                t.Tick += (s, e2) => { t.Stop(); _ = CheckForUpdates(manual: false); };
                t.Start();
            }
        }

        UpdateWindow updateWindow;

        /// <summary>GitHub'da yeni sürüm var mı bakar; varsa indirip indirmeyeceğini sorar.</summary>
        public async System.Threading.Tasks.Task CheckForUpdates(bool manual)
        {
            if (updateWindow != null) { updateWindow.Activate(); return; }
            ReleaseInfo r;
            try { r = await Updater.CheckAsync(ignoreSkipped: manual); }
            catch (Exception ex)
            {
                if (manual) MessageBox.Show("Güncelleme denetlenemedi: " + ex.Message, "rantix", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (r == null)
            {
                if (manual) MessageBox.Show($"rantix güncel (v{Updater.Current.ToString(3)}).", "rantix", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            updateWindow = new UpdateWindow(r);
            updateWindow.Closed += (s, e) => updateWindow = null;
            updateWindow.Show();
            updateWindow.Topmost = true;
            updateWindow.Activate();
            updateWindow.Topmost = false;
        }

        public static void Log(Exception ex)
        {
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Dir, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n"); } catch { }
        }

        void CreateTray()
        {
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Ayarlar", null, (s, e) => ShowSettings());
            menu.Items.Add("Bilgisayarlar (PC ID ile gönder)", null, (s, e) => ShowDevices());
            var msgMenu = new WinForms.ToolStripMenuItem("Mesajlar");
            msgMenu.DropDownOpening += (s, e) =>
            {
                msgMenu.DropDownItems.Clear();
                foreach (var p in notch.Peers.Peers)
                {
                    var peer = p;
                    msgMenu.DropDownItems.Add(peer.Name, null, (s2, e2) => OpenChat(peer));
                }
                foreach (var g in notch.Peers.Groups)
                {
                    var group = g;
                    msgMenu.DropDownItems.Add("👥 " + group.Name, null, (s2, e2) => OpenChat(group));
                }
                if (msgMenu.DropDownItems.Count == 0) msgMenu.DropDownItems.Add(new WinForms.ToolStripMenuItem("Eşli bilgisayar yok") { Enabled = false });
            };
            msgMenu.DropDownItems.Add("…");
            menu.Items.Add(msgMenu);
            var startup = new WinForms.ToolStripMenuItem("Windows ile başlat") { Checked = AutoStart.IsEnabled, CheckOnClick = true };
            startup.CheckedChanged += (s, e) => AutoStart.Set(startup.Checked);
            menu.Items.Add(startup);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("Çıkış", null, (s, e) => Quit());

            tray = new WinForms.NotifyIcon
            {
                Icon = MakeIcon(),
                Text = "rantix",
                Visible = true,
                ContextMenuStrip = menu
            };
            tray.DoubleClick += (s, e) => ShowSettings();
        }

        DevicesWindow devicesWindow;

        /// <summary>Bilgisayarlar penceresini açar (yoksa oluşturur) ve öne getirir.</summary>
        public DevicesWindow ShowDevices()
        {
            if (devicesWindow == null)
            {
                devicesWindow = new DevicesWindow(notch.Peers);
                devicesWindow.Closed += (s, e) => devicesWindow = null;
                devicesWindow.Show();
            }
            if (devicesWindow.WindowState == WindowState.Minimized) devicesWindow.WindowState = WindowState.Normal;
            devicesWindow.Topmost = true;
            devicesWindow.Activate();
            devicesWindow.Topmost = false;
            return devicesWindow;
        }

        readonly System.Collections.Generic.Dictionary<string, ChatWindow> chats = new();

        /// <summary>Bir bilgisayarla mesajlaşma penceresini açar ve öne getirir.</summary>
        public ChatWindow ShowChat(IConversation p)
        {
            if (!chats.TryGetValue(p.ChatKey, out var w))
            {
                w = new ChatWindow(notch.Peers, p);
                chats[p.ChatKey] = w;
                w.Closed += (s, e) => chats.Remove(p.ChatKey);
                w.Show();
            }
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Topmost = true;
            w.Activate();
            w.Topmost = false;
            return w;
        }

        /// <summary>Ayara göre çentikte ya da ayrı pencerede sohbeti açar.</summary>
        public void OpenChat(IConversation p) => notch.OpenChat(p);

        /// <summary>Bu sohbetin (kişi ya da grup) penceresi açık ve önde mi?</summary>
        public bool IsChatActive(string chatKey) => chats.TryGetValue(chatKey, out var w) && w.IsActive;

        GroupWindow groupWindow;

        /// <summary>Grup kurma (g == null) ya da grubu yönetme penceresi.</summary>
        public void ShowGroupEditor(Group g)
        {
            groupWindow?.Close();
            groupWindow = new GroupWindow(notch.Peers, g);
            groupWindow.Closed += (s, e) => { if (groupWindow == s) groupWindow = null; };
            groupWindow.Show();
            groupWindow.Topmost = true;
            groupWindow.Activate();
            groupWindow.Topmost = false;
        }

        public void ShowSettings()
        {
            if (settingsWindow == null)
            {
                settingsWindow = new SettingsWindow(notch);
                settingsWindow.Closed += (s, e) => settingsWindow = null;
                settingsWindow.Show();
            }
            settingsWindow.Activate();
        }

        public void Quit()
        {
            notch?.Shutdown();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            mutex?.ReleaseMutex();
            Shutdown();
        }

        static Icon MakeIcon()
        {
            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);
                using var path = new GraphicsPath();
                var r = new RectangleF(2, 9, 28, 14);
                float d = 14;
                path.AddArc(r.X, r.Y, d, d, 90, 180);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 180);
                path.CloseFigure();
                using var fill = new SolidBrush(System.Drawing.Color.FromArgb(20, 20, 20));
                g.FillPath(fill, path);
                using var pen = new Pen(System.Drawing.Color.White, 2f);
                g.DrawPath(pen, path);
                using var dot = new SolidBrush(System.Drawing.Color.FromArgb(59, 130, 246));
                g.FillEllipse(dot, 20, 13, 6, 6);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }
}
