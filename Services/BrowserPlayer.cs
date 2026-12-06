using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Rantix
{
    /// <summary>
    /// Tarayıcıda çalan videonun sekmesini bulur ve o sekmeyi yeni adrese götürür (yeni sekme açmadan).
    /// Yöntem: video sekmesini taşıyan pencereyi öne alır (gerekirse Ctrl+Tab ile sekmeyi bulur),
    /// Ctrl+L ile adres çubuğuna adresi yazar, Enter'a basar; sonra eski pencereyi geri öne getirir.
    /// </summary>
    public static class BrowserPlayer
    {
        static readonly string[] Browsers = { "chrome", "msedge", "opera", "opera_gx", "brave", "vivaldi", "firefox", "yandex", "arc" };

        /// <summary>Çalan sekmeyi bulup adrese götürür. Bulamazsa false (çağıran yeni sekmede açar).</summary>
        /// <summary>Tanılama için (test).</summary>
        public static Action<string> Log;

        public static bool TryNavigate(string sourceApp, string playingTitle, string url)
        {
            try
            {
                var wins = BrowserWindows();
                if (wins.Count == 0) return false;
                var want = Norm(playingTitle);

                // 1) Etkin sekmesi zaten çalan video olan pencere
                var hit = want.Length >= 3 ? wins.FirstOrDefault(w => Norm(w.Title).Contains(want)) : null;

                var prev = GetForegroundWindow();
                bool wasMin = false;
                int steps = 0;   // çalan sekmeye ulaşmak için kaç sekme ilerledik (sonra geri döneriz)
                string startTitle = null;
                if (hit == null)
                {
                    // 2) Çalan uygulamanın penceresinde sekmeleri sırayla gezerek ara.
                    //    Ctrl+Tab değil Ctrl+PageDown: Opera'da Ctrl+Tab son kullanılan iki sekme arasında gidip gelir.
                    var src = (sourceApp ?? "").ToLowerInvariant();
                    var cands = wins.Where(w => src.Length > 0 && (src.Contains(w.Process) || w.Process.Contains(src.Split('.')[0]))).ToList();
                    if (cands.Count == 0 && wins.Count == 1) cands.Add(wins[0]);
                    if (want.Length < 3 || cands.Count == 0) return false;
                    foreach (var w in cands)
                    {
                        wasMin = IsIconic(w.Hwnd);
                        if (!Activate(w.Hwnd)) { Log?.Invoke("activate failed " + w.Title); continue; }
                        Thread.Sleep(120);   // pencere klavye odağını alsın
                        var start = startTitle = GetTitle(w.Hwnd);
                        steps = 0;
                        for (int i = 0; i < 60; i++)
                        {
                            var before = GetTitle(w.Hwnd);
                            Keys(VK_CONTROL, VK_NEXT);
                            steps++;
                            var now = WaitTitleChange(w.Hwnd, before);
                            Log?.Invoke($"step {steps}: '{before}' -> '{now}'");
                            if (Norm(now).Contains(want)) { hit = w; break; }
                            if (now == start || now == before) break;   // tam tur döndük ya da tek sekme
                        }
                        if (hit != null) break;
                        // Bulunamadı: başlangıç sekmesine dön
                        for (int k = 0; k < steps && GetTitle(w.Hwnd) != start; k++) { Keys(VK_CONTROL, VK_PRIOR); WaitTitleChange(w.Hwnd, GetTitle(w.Hwnd)); }
                        if (wasMin) ShowWindow(w.Hwnd, SW_MINIMIZE);
                    }
                    if (hit == null) { Restore(prev); return false; }
                }
                else
                {
                    wasMin = IsIconic(hit.Hwnd);
                    if (!Activate(hit.Hwnd)) return false;
                }

                // Adres çubuğuna yaz ve git
                Keys(VK_CONTROL, (ushort)'L');
                Thread.Sleep(80);
                // Adresi harf harf yazmak yerine adres çubuğuna tek seferde koy (görünür yazma olmasın)
                if (!SetFocusedValue(url))
                {
                    Type(url);
                    Thread.Sleep(30);
                    Keys(VK_DELETE);    // satır içi otomatik tamamlamayı sil
                }
                Keys(VK_RETURN);

                // Kullanıcıyı rahatsız etme: önceki sekmeye, tarayıcıyı eski haline, odağı eski pencereye döndür
                if (steps > 0 && startTitle != null)
                {
                    // Gezinme başladıktan hemen sonra eski sekmeye dön (sayfa arkada yüklenir)
                    Thread.Sleep(200);
                    for (int k = 0; k < steps + 3 && GetTitle(hit.Hwnd) != startTitle; k++)
                        { var b = GetTitle(hit.Hwnd); Keys(VK_CONTROL, VK_PRIOR); WaitTitleChange(hit.Hwnd, b); }
                }
                else Thread.Sleep(300);
                if (wasMin) ShowWindow(hit.Hwnd, SW_MINIMIZE);
                else if (prev != hit.Hwnd) Restore(prev);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Odaktaki öğe (adres çubuğu) yazılabilir bir metin kutusuysa değerini UI Automation ile doğrudan ayarlar.</summary>
        static bool SetFocusedValue(string text)
        {
            try
            {
                for (int i = 0; i < 10; i++)
                {
                    var el = System.Windows.Automation.AutomationElement.FocusedElement;
                    if (el != null && el.TryGetCurrentPattern(System.Windows.Automation.ValuePattern.Pattern, out var o)
                        && o is System.Windows.Automation.ValuePattern vp && !vp.Current.IsReadOnly)
                    {
                        vp.SetValue(text);
                        return true;
                    }
                    Thread.Sleep(30);
                }
            }
            catch { }
            return false;
        }

        /// <summary>Sekme değişince pencere başlığı güncellenir; değişene kadar (en çok ~0,6 sn) bekler.</summary>
        static string WaitTitleChange(IntPtr h, string before)
        {
            for (int i = 0; i < 30; i++)
            {
                Thread.Sleep(20);
                var t = GetTitle(h);
                if (t != before) { Thread.Sleep(30); return GetTitle(h); }
            }
            return GetTitle(h);
        }

        record Win(IntPtr Hwnd, string Title, string Process);

        static List<Win> BrowserWindows()
        {
            var pids = new Dictionary<uint, string>();
            foreach (var name in Browsers)
                foreach (var p in Process.GetProcessesByName(name))
                {
                    pids[(uint)p.Id] = name;
                    p.Dispose();
                }
            var res = new List<Win>();
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
                GetWindowThreadProcessId(h, out var pid);
                if (!pids.TryGetValue(pid, out var proc)) return true;
                var t = GetTitle(h);
                if (t.Length > 0) res.Add(new Win(h, t, proc));
                return true;
            }, IntPtr.Zero);
            return res;
        }

        static string GetTitle(IntPtr h)
        {
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        static string Norm(string s) =>
            new string((s ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit).ToArray());

        static bool Activate(IntPtr h)
        {
            if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
            var fg = GetForegroundWindow();
            uint me = GetCurrentThreadId(), other = GetWindowThreadProcessId(fg, out _);
            bool attached = other != me && AttachThreadInput(me, other, true);
            try
            {
                BringWindowToTop(h);
                if (!SetForegroundWindow(h))
                {
                    // Ön plan kilidi: Alt bas-bırak sonrası Windows izin verir
                    Keys(VK_MENU);
                    SetForegroundWindow(h);
                }
            }
            finally { if (attached) AttachThreadInput(me, other, false); }
            for (int i = 0; i < 20 && GetForegroundWindow() != h; i++) Thread.Sleep(15);
            return GetForegroundWindow() == h;
        }

        static void Restore(IntPtr prev)
        {
            if (prev == IntPtr.Zero) return;
            try { Activate(prev); } catch { }
        }

        // ---------------------------------------------------------------- klavye

        const ushort VK_CONTROL = 0x11, VK_NEXT = 0x22, VK_PRIOR = 0x21, VK_MENU = 0x12, VK_RETURN = 0x0D, VK_DELETE = 0x2E;

        /// <summary>Tuşları sırayla basar, ters sırayla bırakır (ör. Ctrl+L).</summary>
        static void Keys(params ushort[] vks)
        {
            // Tek paket halinde gönderilince tarayıcı bazen Ctrl'yi kaçırıyor: olaylar arasında kısa ara ver
            foreach (var vk in vks) { Send(Key(vk, 0)); Thread.Sleep(12); }
            foreach (var vk in vks.Reverse()) { Send(Key(vk, KEYEVENTF_KEYUP)); Thread.Sleep(12); }
        }

        static void Send(INPUT i) => SendInput(1, new[] { i }, Marshal.SizeOf<INPUT>());

        static void Type(string text)
        {
            var list = new List<INPUT>();
            foreach (var ch in text)
            {
                list.Add(new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } } });
                list.Add(new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } });
            }
            SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<INPUT>());
        }

        static INPUT Key(ushort vk, uint flags)
        {
            // PageUp/PageDown/Delete gezinme bloğundaki "genişletilmiş" tuşlar; bayrak yoksa sayısal tuş takımı sanılır
            if (vk is VK_NEXT or VK_PRIOR or VK_DELETE) flags |= KEYEVENTF_EXTENDEDKEY;
            return new() { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKey(vk, 0), dwFlags = flags } } };
        }

        const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_UNICODE = 0x4;
        const int SW_RESTORE = 9, SW_MINIMIZE = 6;
        const uint GW_OWNER = 4;

        [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
        [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    }
}
