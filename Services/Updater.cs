using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Rantix
{
    public class ReleaseInfo
    {
        public Version Version { get; init; }
        public string Tag { get; init; }
        public string Name { get; init; }
        public string Notes { get; init; }
        public string PageUrl { get; init; }
        public string ZipUrl { get; init; }
        public long Size { get; init; }
        /// <summary>GitHub'ın verdiği SHA-256 (küçük harf, hex). Yoksa null.</summary>
        public string Sha256 { get; init; }
    }

    /// <summary>
    /// GitHub sürümlerinden güncelleme. Sürüm numarası etiketten okunur ("v3" → 3.0.0, "v3.1" → 3.1.0)
    /// ve programın kendi sürümüyle (csproj &lt;Version&gt;) karşılaştırılır.
    /// </summary>
    public static class Updater
    {
        public const string Repo = "Nylithra/rantix";
        const string Asset = "rantix.zip";

        static readonly HttpClient api = MakeClient(TimeSpan.FromSeconds(20));
        static readonly HttpClient download = MakeClient(Timeout.InfiniteTimeSpan);

        static HttpClient MakeClient(TimeSpan timeout)
        {
            var c = new HttpClient { Timeout = timeout };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("rantix-updater");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return c;
        }

        public static Version Current => Normalize(Assembly.GetExecutingAssembly().GetName().Version);

        static Version Normalize(Version v) => new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));

        /// <summary>"v3", "v3.1.2", "v0.1.5-alpha" → sürüm; anlaşılmazsa null.</summary>
        public static Version ParseTag(string tag)
        {
            var m = Regex.Match(tag ?? "", @"^\s*v?(\d+)(?:\.(\d+))?(?:\.(\d+))?");
            if (!m.Success) return null;
            int P(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
            return new Version(P(1), P(2), P(3));
        }

        /// <summary>En son yayımlanmış sürüm (taslak ve ön sürümler hariç). Zip'i yoksa null.</summary>
        public static async Task<ReleaseInfo> GetLatestAsync(CancellationToken ct = default)
        {
            using var res = await api.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            res.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var r = doc.RootElement;
            var tag = r.GetProperty("tag_name").GetString();
            var ver = ParseTag(tag);
            if (ver == null) return null;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                if (!string.Equals(a.GetProperty("name").GetString(), Asset, StringComparison.OrdinalIgnoreCase)) continue;
                string sha = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String && d.GetString().StartsWith("sha256:")
                    ? d.GetString()[7..].ToLowerInvariant() : null;
                return new ReleaseInfo
                {
                    Version = ver,
                    Tag = tag,
                    Name = r.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : tag,
                    Notes = r.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : "",
                    PageUrl = r.GetProperty("html_url").GetString(),
                    ZipUrl = a.GetProperty("browser_download_url").GetString(),
                    Size = a.GetProperty("size").GetInt64(),
                    Sha256 = sha
                };
            }
            return null;
        }

        /// <summary>Yeni sürüm var ve kullanıcı onu atlamadıysa döndürür.</summary>
        public static async Task<ReleaseInfo> CheckAsync(bool ignoreSkipped, CancellationToken ct = default)
        {
            var r = await GetLatestAsync(ct);
            if (r == null || r.Version <= Current) return null;
            if (!ignoreSkipped && Settings.Current.SkipVersion == r.Tag) return null;
            return r;
        }

        /// <summary>Program klasörüne yazılabiliyor mu (Program Files gibi yerlerde kendini güncelleyemez).</summary>
        public static bool CanSelfUpdate()
        {
            try
            {
                var dir = Path.GetDirectoryName(Environment.ProcessPath);
                var probe = Path.Combine(dir, ".rantix-yazma-denemesi");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Zip'i indirir, SHA-256'yı doğrular ve açar. Yeni rantix.exe'nin bulunduğu klasörü döndürür.</summary>
        public static async Task<string> DownloadAsync(ReleaseInfo r, IProgress<double> progress, CancellationToken ct)
        {
            var work = Path.Combine(Path.GetTempPath(), "rantix-update-" + r.Tag);
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);
            var zip = Path.Combine(work, Asset);

            using (var res = await download.GetAsync(r.ZipUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                res.EnsureSuccessStatusCode();
                long total = res.Content.Headers.ContentLength ?? r.Size;
                await using var src = await res.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(zip);
                var buf = new byte[81920];
                long done = 0; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (total > 0) progress?.Report((double)done / total);
                }
            }

            if (r.Sha256 != null)
            {
                string got;
                await using (var fs = File.OpenRead(zip)) got = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
                if (got != r.Sha256) throw new InvalidDataException("İndirilen dosya doğrulanamadı (SHA-256 tutmuyor). Güncelleme iptal edildi.");
            }

            var outDir = Path.Combine(work, "x");
            ZipFile.ExtractToDirectory(zip, outDir);
            var exe = Directory.EnumerateFiles(outDir, "rantix.exe", SearchOption.AllDirectories).FirstOrDefault()
                      ?? throw new InvalidDataException("Zip içinde rantix.exe bulunamadı.");
            return Path.GetDirectoryName(exe);
        }

        /// <summary>
        /// rantix kapandıktan sonra yeni dosyaları yerine kopyalayıp yeniden başlatan gizli bir işlem başlatır.
        /// Çağırdıktan sonra uygulama kapatılmalı.
        /// </summary>
        public static void InstallAndRestart(string newDir)
        {
            var exe = Environment.ProcessPath;
            var dir = Path.GetDirectoryName(exe);
            static string Q(string s) => "'" + s.Replace("'", "''") + "'";
            var newExe = Path.Combine(newDir, "rantix.exe");
            var newReadme = Path.Combine(newDir, "OKU-BENI.txt");
            var temp = Path.Combine(Path.GetTempPath(), "rantix-update-*");

            var script =
                $"Wait-Process -Id {Environment.ProcessId} -Timeout 30 -ErrorAction SilentlyContinue; " +
                "$ok = $false; for ($i = 0; $i -lt 20 -and -not $ok; $i++) { try { " +
                $"Copy-Item -LiteralPath {Q(newExe)} -Destination {Q(exe)} -Force -ErrorAction Stop; $ok = $true }} catch {{ Start-Sleep -Milliseconds 500 }} }}; " +
                $"if (Test-Path -LiteralPath {Q(newReadme)}) {{ Copy-Item -LiteralPath {Q(newReadme)} -Destination {Q(Path.Combine(dir, "OKU-BENI.txt"))} -Force -ErrorAction SilentlyContinue }}; " +
                $"Start-Process -FilePath {Q(exe)} -WorkingDirectory {Q(dir)}; " +
                $"Start-Sleep -Seconds 3; Remove-Item -Path {Q(temp)} -Recurse -Force -ErrorAction SilentlyContinue";
            var enc = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {enc}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath()
            });
        }
    }
}
