using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Rantix
{
    /// <summary>Sohbet edilebilen şey: eşli bir kişi/bilgisayar ya da bir grup.</summary>
    public interface IConversation : INotifyPropertyChanged
    {
        /// <summary>Sohbet geçmişinin anahtarı (kişide PC ID, grupta "g-…").</summary>
        string ChatKey { get; }
        string Name { get; }
        string IdText { get; }
        string Presence { get; }
        System.Windows.Media.Brush PresenceBrush { get; }
        bool IsGroup { get; }
    }

    /// <summary>Grubun bir üyesi: bir kişi (hesap) ve o kişinin bütün cihazları.</summary>
    public class GroupMember
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<string> Devices { get; set; } = new();
        [JsonIgnore] public IEnumerable<string> AllIds => new[] { Id }.Concat(Devices ?? new()).Where(x => x != null).Distinct();
        public bool Has(string deviceId) => Id == deviceId || (Devices?.Contains(deviceId) ?? false);

        internal JsonObject ToJson() => new()
        {
            ["id"] = Id, ["name"] = Name, ["devices"] = new JsonArray((Devices ?? new()).Select(d => (JsonNode)d).ToArray())
        };

        internal static GroupMember FromJson(JsonNode j)
        {
            var id = (string)j?["id"];
            if (!PeerService.ValidId(id)) return null;
            return new GroupMember
            {
                Id = id,
                Name = Trim((string)j["name"] ?? id, 40),
                Devices = (j["devices"] as JsonArray)?.Select(d => (string)d).Where(d => PeerService.ValidId(d) && d != id).Distinct().Take(16).ToList() ?? new()
            };
        }

        internal static string Trim(string s, int n) => s == null ? null : s.Length > n ? s[..n] : s;
    }

    /// <summary>
    /// Mesajlaşma grubu. Grup anahtarı kurucunun ürettiği rastgele bir anahtardır ve üyelere eşli kanallardan şifreli dağıtılır;
    /// grup mesajları bu anahtarla şifrelenip aktarma sunucusunun posta kutusu üzerinden her üyenin her cihazına gönderilir.
    /// </summary>
    public class Group : IConversation
    {
        string name;
        public string Id { get; set; }
        public string Name { get => name; set { name = value; Raise(nameof(Name)); } }
        public string Key { get; set; }          // DPAPI ile korunan grup anahtarı (base64)
        /// <summary>Grubu kuran kişinin (hesabın) PC ID'si. Yalnızca o üye ekleyip çıkarabilir.</summary>
        public string Owner { get; set; }
        public List<GroupMember> Members { get; set; } = new();
        public DateTime Created { get; set; } = DateTime.Now;

        [JsonIgnore] public string ChatKey => "g-" + Id;
        [JsonIgnore] public bool IsGroup => true;
        [JsonIgnore] public string IdText => $"{Members.Count} üye";
        [JsonIgnore] public string Presence => string.Join(", ", Members.Select(m => m.Name));
        [JsonIgnore] public System.Windows.Media.Brush PresenceBrush => GroupBrush;
        [JsonIgnore] public IEnumerable<string> AllDeviceIds => Members.SelectMany(m => m.AllIds).Distinct();

        static readonly System.Windows.Media.Brush GroupBrush = Frozen();
        static System.Windows.Media.Brush Frozen()
        {
            var b = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA7, 0x8B, 0xFA));
            b.Freeze();
            return b;
        }

        public GroupMember MemberOf(string deviceId) => Members.FirstOrDefault(m => m.Has(deviceId));

        public void Changed() { Raise(nameof(Members)); Raise(nameof(IdText)); Raise(nameof(Presence)); }

        internal byte[] RawKey() => ProtectedData.Unprotect(Convert.FromBase64String(Key), Ent, DataProtectionScope.CurrentUser);
        internal static string Protect(byte[] k) => Convert.ToBase64String(ProtectedData.Protect(k, Ent, DataProtectionScope.CurrentUser));
        static readonly byte[] Ent = Encoding.UTF8.GetBytes("rantix-group");

        /// <summary>Üyelere gönderilen tanım (anahtar dahil; yalnızca şifreli kanallardan gider).</summary>
        internal JsonObject ToJson(bool withKey)
        {
            var j = new JsonObject
            {
                ["id"] = Id, ["name"] = Name, ["owner"] = Owner,
                ["members"] = new JsonArray(Members.Select(m => (JsonNode)m.ToJson()).ToArray())
            };
            if (withKey) j["key"] = Convert.ToBase64String(RawKey());
            return j;
        }

        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>
    /// Posta kutusu iletilerinin şifrelenmesi. Biçim: "tür.grup.base64(nonce|şifreli|etiket)".
    /// tür: "p" eşli kişi (ortak anahtar), "o" kendi cihazlarım (hesap anahtarı), "g" grup (grup anahtarı).
    /// Tür ve grup kimliği ek doğrulanmış veri olarak bağlanır.
    /// </summary>
    public static class Envelope
    {
        static readonly byte[] Label = Encoding.UTF8.GetBytes("rantix-mbox-v1");

        public static string Seal(byte[] key, string kind, string gid, JsonObject payload)
        {
            var head = kind + "." + (gid ?? "");
            using var aes = new AesGcm(HMACSHA256.HashData(key, Label), 16);
            var nonce = RandomNumberGenerator.GetBytes(12);
            var plain = Encoding.UTF8.GetBytes(payload.ToJsonString());
            var buf = new byte[12 + plain.Length + 16];
            nonce.CopyTo(buf, 0);
            aes.Encrypt(nonce, plain, buf.AsSpan(12, plain.Length), buf.AsSpan(12 + plain.Length), Encoding.UTF8.GetBytes(head));
            return head + "." + Convert.ToBase64String(buf);
        }

        /// <summary>Başlığı ayırır (şifre çözmeden): tür, grup kimliği.</summary>
        public static bool TryHead(string data, out string kind, out string gid)
        {
            kind = gid = null;
            var parts = data?.Split('.');
            if (parts == null || parts.Length != 3) return false;
            kind = parts[0]; gid = parts[1].Length == 0 ? null : parts[1];
            return kind is "p" or "o" or "g";
        }

        public static JsonObject Open(byte[] key, string data)
        {
            var parts = data.Split('.');
            var head = parts[0] + "." + parts[1];
            var buf = Convert.FromBase64String(parts[2]);
            if (buf.Length < 28) return null;
            using var aes = new AesGcm(HMACSHA256.HashData(key, Label), 16);
            var plain = new byte[buf.Length - 28];
            try { aes.Decrypt(buf.AsSpan(0, 12), buf.AsSpan(12, plain.Length), buf.AsSpan(12 + plain.Length), plain, Encoding.UTF8.GetBytes(head)); }
            catch (CryptographicException) { return null; }
            return JsonNode.Parse(plain) as JsonObject;
        }
    }
}
