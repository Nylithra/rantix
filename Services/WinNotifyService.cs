using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Rantix
{
    public class WinNotification
    {
        public string App { get; init; }
        public string Title { get; init; }
        public string Body { get; init; }
        public ImageSource Logo { get; init; }
    }

    /// <summary>
    /// Windows bildirimlerini okur (bildirim merkezi). Paketlenmemiş uygulamalar anlık olay alamadığı için
    /// saniyede bir yoklanır; yalnızca rantix açıldıktan sonra gelenler bildirilir.
    /// </summary>
    public class WinNotifyService
    {
        readonly HashSet<uint> seen = new();
        readonly Dictionary<string, ImageSource> logos = new();
        CancellationTokenSource cts;
        Dispatcher ui;

        /// <summary>Yeni bir Windows bildirimi (UI iş parçacığında).</summary>
        public event Action<WinNotification> Received;

        public bool Running => cts != null;

        /// <summary>Erişim durumu; gerekirse Windows'un izin sorusunu gösterir. UI iş parçacığından çağrılmalı.</summary>
        public static async Task<UserNotificationListenerAccessStatus> EnsureAccessAsync()
        {
            var l = UserNotificationListener.Current;
            var s = l.GetAccessStatus();
            if (s == UserNotificationListenerAccessStatus.Unspecified) s = await l.RequestAccessAsync();
            return s;
        }

        public void Start(Dispatcher dispatcher)
        {
            if (cts != null) return;
            ui = dispatcher;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            _ = Task.Run(() => Loop(token));
        }

        public void Stop()
        {
            cts?.Cancel();
            cts = null;
        }

        async Task Loop(CancellationToken ct)
        {
            var l = UserNotificationListener.Current;
            bool first = true;
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                try
                {
                    var list = await l.GetNotificationsAsync(NotificationKinds.Toast);
                    var fresh = new List<UserNotification>();
                    foreach (var n in list)
                        if (seen.Add(n.Id) && !first) fresh.Add(n);
                    // Silinenleri unut (kimlikler yeniden kullanılabilir)
                    if (seen.Count > 500) seen.IntersectWith(list.Select(n => n.Id));
                    first = false;

                    foreach (var n in fresh.OrderBy(n => n.CreationTime))
                    {
                        var w = Read(n);
                        if (w == null || IsMuted(w.App)) continue;
                        _ = ui.InvokeAsync(() => Received?.Invoke(w));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { /* erişim kaldırıldı vb.: sessizce devam */ }
            }
            while (await SafeWait(timer, ct));
        }

        static async Task<bool> SafeWait(PeriodicTimer t, CancellationToken ct)
        {
            try { return await t.WaitForNextTickAsync(ct); }
            catch (OperationCanceledException) { return false; }
        }

        static bool IsMuted(string app)
        {
            var muted = Settings.Current.NotifyMutedApps ?? "";
            return muted.Split(',', ';', '\n').Select(s => s.Trim()).Where(s => s.Length > 0)
                        .Any(m => string.Equals(m, app, StringComparison.OrdinalIgnoreCase));
        }

        WinNotification Read(UserNotification n)
        {
            try
            {
                var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                var texts = binding?.GetTextElements().Select(t => t.Text?.Trim()).Where(t => !string.IsNullOrEmpty(t)).ToList() ?? new List<string>();
                string app = null;
                try { app = n.AppInfo?.DisplayInfo?.DisplayName; } catch { }
                app = string.IsNullOrWhiteSpace(app) ? "Bildirim" : app;
                if (texts.Count == 0) return null;
                return new WinNotification
                {
                    App = app,
                    Title = texts[0],
                    Body = string.Join(" · ", texts.Skip(1)),
                    Logo = LogoOf(n, app)
                };
            }
            catch { return null; }
        }

        ImageSource LogoOf(UserNotification n, string app)
        {
            lock (logos)
                if (logos.TryGetValue(app, out var cached)) return cached;
            ImageSource img = null;
            try
            {
                var r = n.AppInfo.DisplayInfo.GetLogo(new Windows.Foundation.Size(64, 64));
                using var s = r.OpenReadAsync().AsTask().GetAwaiter().GetResult();
                using var ms = new MemoryStream();
                s.AsStreamForRead().CopyTo(ms);
                ms.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 64;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                img = bmp;
            }
            catch { }
            lock (logos) logos[app] = img;
            return img;
        }
    }
}
