using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;

namespace Rantix
{
    /// <summary>Yeni sürüm bulununca indirip indirmeyeceğini sorar; onaylanırsa indirir, doğrular ve yeniden başlatır.</summary>
    public partial class UpdateWindow : Window
    {
        readonly ReleaseInfo release;
        CancellationTokenSource cts;

        public UpdateWindow(ReleaseInfo r)
        {
            release = r;
            InitializeComponent();
            Theme.ApplyTo(this);
            Head.Text = $"rantix'in yeni sürümü çıktı: {r.Tag}";
            Sub.Text = $"Şu anki sürüm: v{Updater.Current.ToString(3)} · İndirme boyutu: {r.Size / 1048576.0:0.#} MB";
            Notes.Text = string.IsNullOrWhiteSpace(r.Notes) ? r.Name : PlainText(r.Notes);
            Loaded += (s, e) => Notes.ScrollToHome();
            if (!Updater.CanSelfUpdate())
            {
                InstallBtn.Content = "İndirme sayfasını aç";
                SetStatus("rantix bulunduğu klasöre yazamıyor; yeni sürümü sayfadan indirip elle değiştirin.");
            }
        }

        /// <summary>Sürüm notlarındaki basit Markdown işaretlerini kaldırır (**kalın**, `kod`, ## başlık, - madde).</summary>
        static string PlainText(string md)
        {
            var lines = md.Replace("\r\n", "\n").Split('\n').Select(l =>
            {
                l = System.Text.RegularExpressions.Regex.Replace(l, @"^\s{0,3}#{1,6}\s*", "");
                l = System.Text.RegularExpressions.Regex.Replace(l, @"^(\s*)[-*]\s+", "$1• ");
                return l.Replace("**", "").Replace("`", "");
            });
            return string.Join(Environment.NewLine, lines).Trim();
        }

        void SetStatus(string s)
        {
            Status.Text = s;
            Status.Visibility = string.IsNullOrEmpty(s) ? Visibility.Collapsed : Visibility.Visible;
        }

        async void Install_Click(object sender, RoutedEventArgs e)
        {
            if (!Updater.CanSelfUpdate())
            {
                try { Process.Start(new ProcessStartInfo(release.PageUrl) { UseShellExecute = true }); } catch { }
                Close();
                return;
            }
            InstallBtn.IsEnabled = SkipBtn.IsEnabled = false;
            LaterBtn.Content = "İptal";
            Bar.Visibility = Visibility.Visible;
            SetStatus("İndiriliyor…");
            cts = new CancellationTokenSource();
            try
            {
                var prog = new Progress<double>(f => { Bar.Value = f; SetStatus($"İndiriliyor… %{Math.Round(f * 100)}"); });
                var dir = await Updater.DownloadAsync(release, prog, cts.Token);
                SetStatus("Kuruluyor; rantix birkaç saniye içinde yeniden açılacak…");
                LaterBtn.IsEnabled = false;
                Updater.InstallAndRestart(dir);
                await System.Threading.Tasks.Task.Delay(400);
                ((App)Application.Current).Quit();
            }
            catch (OperationCanceledException) { Close(); }
            catch (Exception ex)
            {
                Bar.Visibility = Visibility.Collapsed;
                SetStatus("Güncellenemedi: " + ex.Message);
                InstallBtn.IsEnabled = SkipBtn.IsEnabled = true;
                InstallBtn.Content = "Yeniden dene";
                LaterBtn.Content = "Daha sonra";
            }
            finally { cts = null; }
        }

        void Later_Click(object sender, RoutedEventArgs e)
        {
            if (cts != null) { cts.Cancel(); return; }
            Close();
        }

        void Skip_Click(object sender, RoutedEventArgs e)
        {
            Settings.Current.SkipVersion = release.Tag;
            Settings.Save();
            Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            cts?.Cancel();
            base.OnClosing(e);
        }
    }
}
