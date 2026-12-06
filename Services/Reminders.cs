using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rantix
{
    public class Reminder
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public DateTime At { get; set; }
        public string Text { get; set; }
    }

    /// <summary>Tek satırlık hatırlatıcılar. %AppData%\rantix\reminders.json içinde saklanır, açılışta geri yüklenir.</summary>
    public class ReminderStore
    {
        public List<Reminder> Items { get; private set; } = new();
        public event Action Changed;
        static string FilePath => Path.Combine(Settings.Dir, "reminders.json");

        public void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    Items = JsonSerializer.Deserialize<List<Reminder>>(File.ReadAllText(FilePath)) ?? new();
            }
            catch { Items = new(); }
        }

        void Save()
        {
            if (Settings.ReadOnly) return;
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Items)); } catch { }
        }

        public Reminder Add(DateTime at, string text)
        {
            var r = new Reminder { At = at, Text = string.IsNullOrWhiteSpace(text) ? "Hatırlatıcı" : text.Trim() };
            if (r.Text.Length > 200) r.Text = r.Text[..200];
            Items.Add(r);
            Items.Sort((a, b) => a.At.CompareTo(b.At));
            Save();
            Changed?.Invoke();
            return r;
        }

        public void Remove(string id)
        {
            if (Items.RemoveAll(x => x.Id == id) > 0) { Save(); Changed?.Invoke(); }
        }

        /// <summary>Zamanı gelenleri listeden çıkarıp döndürür (bilgisayar kapalıyken geçenler dahil).</summary>
        public List<Reminder> TakeDue(DateTime now)
        {
            var due = Items.Where(x => x.At <= now).ToList();
            if (due.Count == 0) return due;
            Items.RemoveAll(x => x.At <= now);
            Save();
            Changed?.Invoke();
            return due;
        }

        static readonly Regex Clock = new(@"^\s*(\d{1,2})[:.](\d{2})\s*$", RegexOptions.Compiled);
        static readonly Regex Part = new(@"(\d+(?:[.,]\d+)?)\s*(saniye|saat|sa|sec|sn|s|h|dakika|dk|min|m|d)?", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// "10" (dakika), "10dk", "1sa30dk", "1h30m", "90sn", "14:30" (bugün, geçtiyse yarın) biçimlerini anlar.
        /// </summary>
        public static bool TryParseWhen(string s, DateTime now, out DateTime at)
        {
            at = default;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim().ToLowerInvariant();

            var c = Clock.Match(s);
            if (c.Success)
            {
                int h = int.Parse(c.Groups[1].Value), m = int.Parse(c.Groups[2].Value);
                if (h > 23 || m > 59) return false;
                at = now.Date.AddHours(h).AddMinutes(m);
                if (at <= now) at = at.AddDays(1);
                return true;
            }

            double total = 0;
            int pos = 0;
            foreach (Match p in Part.Matches(s))
            {
                // Eşleşmeyen karakter kalmasın (boşluklar hariç)
                if (s[pos..p.Index].Trim().Length > 0) return false;
                pos = p.Index + p.Length;
                double v = double.Parse(p.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                var unit = p.Groups[2].Value;
                total += unit switch
                {
                    "sa" or "saat" or "s" or "h" => v * 3600,   // Türkçede "1s" çoğunlukla saat
                    "sn" or "saniye" or "sec" => v,
                    _ => v * 60   // dk, dakika, min, m, d ya da birimsiz: dakika
                };
            }
            if (pos == 0 || s[pos..].Trim().Length > 0) return false;
            if (total < 1 || total > 60 * 60 * 24 * 30) return false;
            at = now.AddSeconds(total);
            return true;
        }
    }
}
