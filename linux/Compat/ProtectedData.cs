// Windows'ta anahtarlar DPAPI (kullanıcı hesabına bağlı) ile korunur. Linux'ta karşılığı:
// ~/.config/rantix/.anahtar dosyasındaki (yalnızca kullanıcı okuyabilir, 0600) rastgele 32 baytlık anahtarla AES-GCM.
using System.IO;

namespace System.Security.Cryptography
{
    public enum DataProtectionScope { CurrentUser, LocalMachine }

    public static class ProtectedData
    {
        static byte[] master;
        static readonly object gate = new();

        static byte[] Master()
        {
            lock (gate)
            {
                if (master != null) return master;
                var f = Path.Combine(Rantix.Settings.Dir, ".anahtar");
                if (File.Exists(f))
                {
                    var b = File.ReadAllBytes(f);
                    if (b.Length == 32) return master = b;
                    throw new CryptographicException("Anahtar dosyası bozuk: " + f);
                }
                var k = RandomNumberGenerator.GetBytes(32);
                using (var fs = new FileStream(f, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                }))
                    fs.Write(k);
                try { File.SetUnixFileMode(f, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
                return master = k;
            }
        }

        // Biçim: "RX1" | nonce(12) | etiket(16) | şifreli
        public static byte[] Protect(byte[] data, byte[] entropy, DataProtectionScope scope)
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var tag = new byte[16];
            var ct = new byte[data.Length];
            using (var aes = new AesGcm(Master(), 16)) aes.Encrypt(nonce, data, ct, tag, entropy);
            var o = new byte[3 + 12 + 16 + ct.Length];
            o[0] = (byte)'R'; o[1] = (byte)'X'; o[2] = (byte)'1';
            nonce.CopyTo(o, 3); tag.CopyTo(o, 15); ct.CopyTo(o, 31);
            return o;
        }

        public static byte[] Unprotect(byte[] data, byte[] entropy, DataProtectionScope scope)
        {
            if (data.Length < 31 || data[0] != 'R' || data[1] != 'X' || data[2] != '1') throw new CryptographicException("Bilinmeyen biçim.");
            var pt = new byte[data.Length - 31];
            using (var aes = new AesGcm(Master(), 16)) aes.Decrypt(data.AsSpan(3, 12), data.AsSpan(31), data.AsSpan(15, 16), pt, entropy);
            return pt;
        }
    }
}
