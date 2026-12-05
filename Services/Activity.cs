using System.Linq;
using System.Text.Json.Nodes;

namespace Rantix
{
    /// <summary>Şu an ne yapıyor: "listen" (dinliyor), "watch" (izliyor), "play" (oynuyor), "app" (programda).</summary>
    public sealed record Activity(string Kind, string Name, string Detail = null)
    {
        public string Text => Kind switch
        {
            "listen" => (string.IsNullOrEmpty(Detail) ? Name : $"{Name} – {Detail}") + " dinliyor",
            "watch" => Name + " izliyor",
            "play" => Name + " oynuyor",
            "app" => ActivityText.Locative(Name),
            _ => null
        };

        /// <summary>Etkinlik satırının başındaki simge (Segoe MDL2 Assets).</summary>
        public string Glyph => Kind switch { "listen" => "\uEC4F", "watch" => "\uE714", "play" => "\uE7FC", _ => "\uE7F4" };

        public JsonObject ToJson() => new() { ["k"] = Kind, ["n"] = Name, ["d"] = Detail };

        public static Activity FromJson(JsonNode j)
        {
            var k = (string)j?["k"];
            var n = Clean((string)j?["n"]);
            if (k is not ("listen" or "watch" or "play" or "app") || string.IsNullOrEmpty(n)) return null;
            return new Activity(k, n, Clean((string)j["d"]));
        }

        internal static string Clean(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
            return s.Length > 60 ? s[..60] + "…" : s;
        }
    }

    public static class ActivityText
    {
        /// <summary>Türkçe bulunma eki: "Chrome'da", "Excel'de", "Photoshop'ta", "Discord'da".</summary>
        public static string Locative(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var word = new string(name.TrimEnd().Reverse().TakeWhile(c => c != ' ').Reverse().ToArray());
            var w = word.ToLowerInvariant().TrimEnd('.', ')', ']');
            if (w.Length == 0 || !char.IsLetter(w[^1])) return name + "'da";      // "Photoshop 2025" gibi
            // İngilizce sondaki okunmayan "e": "Chrome" (krom), "Code" (kod)
            if (w.Length > 3 && w[^1] == 'e' && !"aeıioöuü".Contains(w[^2]) && w.All(c => c < 128)) w = w[..^1];
            char last = w.Reverse().FirstOrDefault(c => "aeıioöuü".Contains(c));
            bool front = last is 'e' or 'i' or 'ö' or 'ü';
            bool hard = "fstkçşhpx".Contains(w[^1]);
            return name + "'" + (hard ? "t" : "d") + (front ? "e" : "a");
        }
    }
}
