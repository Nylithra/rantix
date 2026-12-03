using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Rantix
{
    /// <summary>Sürükle-bırak verisini gönderilebilir öğelere çevirir. Bırakma anında çağrılmalı (veri sonra geçersizleşir).</summary>
    public static class DropExtractor
    {
        static string TempDir
        {
            get
            {
                var d = Path.Combine(Path.GetTempPath(), "rantix-send");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static List<SendItem> Extract(IDataObject d)
        {
            var items = new List<SendItem>();

            // 1) Gerçek dosyalar / klasörler (Gezgin, masaüstü)
            if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
            {
                foreach (var p in paths)
                {
                    if (Directory.Exists(p)) items.Add(ZipFolder(p));
                    else if (File.Exists(p)) items.Add(new SendItem { Path = p, Name = Path.GetFileName(p) });
                }
                return items;
            }

            // 2) Sanal dosyalar (tarayıcıdan sürüklenen resim, Outlook eki vb.)
            if (d.GetDataPresent("FileGroupDescriptorW"))
            {
                var name = VirtualFileName(d);
                if (name != null && d.GetData("FileContents") is MemoryStream ms && ms.Length > 0)
                {
                    var path = Path.Combine(TempDir, Guid.NewGuid().ToString("N")[..8] + "-" + name);
                    File.WriteAllBytes(path, ms.ToArray());
                    items.Add(new SendItem { Path = path, Name = name, Temp = true });
                    return items;
                }
            }

            // 3) Bellekteki resim
            if (d.GetDataPresent(DataFormats.Bitmap) && d.GetData(DataFormats.Bitmap) is BitmapSource bmp)
            {
                var name = $"resim-{DateTime.Now:yyyyMMdd-HHmmss}.png";
                var path = Path.Combine(TempDir, name);
                using (var fs = File.Create(path))
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    enc.Save(fs);
                }
                items.Add(new SendItem { Path = path, Name = name, Temp = true });
                return items;
            }

            // 4) Metin / bağlantı
            var text = d.GetData(DataFormats.UnicodeText) as string ?? d.GetData(DataFormats.Text) as string;
            if (!string.IsNullOrEmpty(text)) items.Add(new SendItem { Text = text });
            return items;
        }

        public static SendItem ZipFolder(string dir)
        {
            var name = new DirectoryInfo(dir).Name + ".zip";
            var path = Path.Combine(TempDir, Guid.NewGuid().ToString("N")[..8] + "-" + name);
            ZipFile.CreateFromDirectory(dir, path, CompressionLevel.Fastest, includeBaseDirectory: true);
            return new SendItem { Path = path, Name = name, Temp = true };
        }

        /// <summary>FILEGROUPDESCRIPTORW içinden ilk dosyanın adını okur.</summary>
        static string VirtualFileName(IDataObject d)
        {
            try
            {
                if (d.GetData("FileGroupDescriptorW") is not MemoryStream ms) return null;
                var b = ms.ToArray();
                if (b.Length < 4 + 592 || BitConverter.ToUInt32(b, 0) < 1) return null;
                // FILEDESCRIPTORW: cFileName WCHAR[260], yapının 72. baytından başlar
                var name = Encoding.Unicode.GetString(b, 4 + 72, 520);
                int z = name.IndexOf('\0');
                if (z >= 0) name = name[..z];
                name = Path.GetFileName(name);
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
            catch { return null; }
        }
    }
}
