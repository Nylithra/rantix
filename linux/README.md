# rantix — Linux

Avalonia ile yazılmış Linux arayüzü. Eşleme, şifreleme, aktarma sunucusu, sohbet, gruplar ve hesap kodu
Windows sürümüyle **aynı dosyalardan** derlenir (`../Services/*`); `Compat/` bu ortak kodun kullandığı
WPF/DPAPI türlerinin Linux karşılıklarıdır.

- Anahtarlar: Windows'ta DPAPI, Linux'ta `~/.config/rantix/.anahtar` (0600) ile AES-GCM.
- Ayarlar ve geçmiş: `~/.config/rantix/`, gelen dosyalar: `~/İndirilenler/rantix` (xdg-user-dir).
- "Ne yapıyor": MPRIS (gdbus) ve X11 (xprop); pencere başlıkları okunmaz.

Derleme: `dotnet run --project linux` · Paket: `linux/paketle.sh 4.2.0 cikti/`
