# rantix

Windows 10 (2004+) ve 11 için Dynamic Island tarzı çentik. .NET 10 + WPF.

## Çalıştırma

```powershell
dotnet build -c Release
.\bin\Release\net10.0-windows10.0.19041.0\rantix.exe
```

Tek dosya halinde dağıtmak için:

```powershell
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

## Şu an olanlar (v0.1)

| Özellik | Not |
|---|---|
| Üst ortada çentik / ada | İmleç gelince kart açılır, gidince kapanır. Saydam alanlar tıklamaları geçirir. |
| Müzik | Spotify, tarayıcı vb. tüm Windows medya oturumları: kapak, başlık, ilerleme, oynat/duraklat/atla/sar. Kapak renginde ekolayzer. |
| Ses göstergesi | Ses tuşlarına basınca çentikte ses çubuğu belirir. Kapalı çentiğin üstünde fare tekerleği sesi açar/kısar, orta tık müziği durdurur/sürdürür. |
| Mikrofon | `Ctrl+Alt+M` mikrofonu Windows düzeyinde susturur (tüm uygulamalar). Mikrofon kullanımdayken arama sayacı. |
| Gizlilik noktası | Kamera kullanımdayken turuncu nokta. |
| Hızlı anahtarlar | Wi-Fi, Bluetooth, ekran alıntısı, renk seçici, odak zamanlayıcısı (sağ tık: süre seç, hatırlatıcı ekle); ses ve parlaklık kaydırıcıları. |
| Pil | Şarj takılınca/çıkınca, pil %20 ve %10'a düşünce ve dolunca çentikte gösterir. |
| İndirmeler | İndirilenler'e dosya inince bildirim: Aç, Klasörde göster, eşli bilgisayara Gönder. |
| Ekran görüntüsü | Önizlemeli bildirim: Kopyala, Klasörde göster, Gönder. |
| Hatırlatıcılar | `10dk`, `1sa30dk`, `14:30` gibi; Akış sekmesinde kutucuk olarak görünür, sağ tık iptal eder. Bilgisayar kapalıyken geçenler açılınca gösterilir. |
| Renk seçici | `Ctrl+Alt+C` imlecin altındaki rengin hex kodunu kopyalar. |
| Pano geçmişi | DPAPI ile şifreli saklanır, sabitleme var, parola yöneticisi kopyaları atlanır. Arama kutusu ve Tümü / Bağlantılar / Sabitler süzgeci; Enter ilk sonucu kopyalar. |
| Tam ekran | Oyun ve videoda çentik kenara çekilir; bildirimler yine görünür. |
| Betik API'si | `127.0.0.1:7781` (yalnızca bu bilgisayardan). |
| Ayarlar | Çentik/ada, boyut, köşe, gecikme, otomatik gizleme, kısayollar, Windows ile başlat. 8 hazır tema; görünüm `.rantix-theme` dosyası olarak dışa/içe aktarılabilir. |

Kartı açıp kapatma kısayolu: `Ctrl+Alt+N`. Ayarlarda "İmleç gelince kartı aç" kapatılırsa kart fareyle açılmaz, yalnızca bu kısayolla açılır.

Çentiğin yerini değiştirmek için tutup sağa sola sürükleyin (kart açıkken üstteki sekme şeridinden). Konum kaydedilir; Ayarlar → *Ortaya al* ile ortaya döner.

## Bilgisayara gönderme (PC ID)

1. İki bilgisayarda da rantix açık olsun, aynı ağda olsunlar ve ağ Windows'ta **Özel** olsun. Güvenlik Duvarı sorarsa **İzin ver**.
2. Kart → **Cihazlar** (veya tepsi → *Bilgisayarlar*) bölümünde kendi PC ID'nizi görürsünüz. Diğer bilgisayarda bu ID'yi girip **Eşle**'ye basın.
3. İki ekranda da aynı 6 haneli kod görünür. Kod aynıysa karşı tarafta **Kabul et**.
4. Artık bir dosyayı, klasörü, fotoğrafı ya da seçili metni çentiğe sürükleyin. Çentik açılır ve eşli bilgisayarlar kutucuk olarak görünür. Birinin üstüne bırakın. Tek eşli bilgisayar varsa çentiğin herhangi bir yerine bırakmak yeterlidir.

Aynı ağda değilseniz gönderim aktarma sunucusu üzerinden yapılır (bkz. aşağı). Gelen dosyalar `İndirilenler\rantix` klasörüne kaydedilir. Klasörler zip olarak gider. Gelen metin panoya kopyalanır (Ayarlar → *Gelen metni otomatik panoya kopyala* kapatılırsa kopyalanmaz, mesaj olarak görünür). Aktarım uçtan uca şifrelidir (ECDH + AES-GCM) ve yalnızca eşli bilgisayarlar gönderebilir.

```powershell
rantix devices
rantix send 453012388 C:\yol\dosya.pdf
rantix send RARA --text "merhaba"
```

### Bilgisayar adı, mesajlaşma, açılış bildirimi

- **Ad:** *Bilgisayarlar* penceresinin üstünden bu bilgisayarın adını değiştirin. Ad her gönderimde karşı tarafa iletilir ve orada güncellenir.
- **Mesajlar:** Çentikte *Cihazlar* sekmesinde bir bilgisayara tıklayın (ya da tepsi → *Mesajlar*). Sohbet varsayılan olarak çentiğin içinde açılır; Esc ya da başka yere tıklamak kapatır, sağ üstteki düğme ayrı pencerede açar. Ayrı pencereyi tercih ederseniz Ayarlar → *Mesajları çentiğin içinde aç* kutusunu kapatın. Çentikte mesaja tıklamak metni kopyalar ya da dosyayı açar; sağ tık dosyayı panoya alır. Enter mesaj gönderir. **Ctrl+V** panodaki dosya, fotoğraf ya da ekran görüntüsünü gönderir. **Ctrl+C** seçili mesajları kopyalar; dosyalar Gezgin'e yapıştırılabilir. Pencereye sürükle-bırak ve ataş düğmesi de çalışır. Geçmiş `%AppData%\rantix\chats` altında DPAPI ile şifreli tutulur (bilgisayar başına son 300 satır).
- **Açılınca haber ver:** Eşli bilgisayarın altındaki kutu işaretliyse, bu bilgisayar açıldığında (rantix Windows ile başladığında) ya da uykudan uyandığında karşı tarafın çentiğinde "… açıldı" bildirimi çıkar. Ağ geç gelirse birkaç kez denenir.
- **Çevrimiçi durumu:** Eşli bilgisayarların yanında renkli nokta görünür: yeşil *Çevrimiçi*, sarı *Boşta* (5 dakikadır klavye/fare kullanılmadı), gri *Çevrimdışı · son görülme …*. Durum aktarma sunucusu üzerinden ve yalnızca iki bilgisayar da birbiriyle eşliyse paylaşılır; her iki tarafta da v3.2 veya üstü gerekir. Ayarlar → *Çevrimiçi durumumu eşli bilgisayarlarla paylaş* kapatılırsa kimse sizin durumunuzu, siz de başkalarınınkini görmezsiniz. `GET /devices` yanıtında da `online`, `state`, `lastSeen` alanları bulunur.

```powershell
curl.exe -X POST http://127.0.0.1:7781/send -H "Content-Type: application/json" -d '{\"to\":\"Salon PC\",\"text\":\"geliyorum\",\"chat\":true}'
curl.exe -X POST http://127.0.0.1:7781/chat -H "Content-Type: application/json" -d '{\"to\":\"Salon PC\"}'
```

### Cihazlarım (aynı hesap)

Laptopunuz ve masaüstünüz gibi **kendi** bilgisayarlarınızı birbirine bağlayınca ikisi aynı hesap gibi çalışır:

1. Bilgisayarlar penceresinde **Cihazlarım** bölümüne diğer bilgisayarınızın PC ID'sini girip **Cihazımı ekle**'ye basın.
2. Diğer bilgisayarda "kendi cihazı olarak eklemek istiyor" isteği ve 6 haneli kod çıkar; kod aynıysa **Kabul et**.
3. İki cihaz hesap anahtarını, eşli kişileri (ortak anahtarlarıyla), grupları ve mesaj geçmişini eşitler. Eşli kişilerinize yeni cihazınız otomatik bildirilir.

Örnek: laptopta Fatih ile eşlisiniz ve yazışıyorsunuz. Masaüstünü Cihazlarım'dan ekleyince Fatih masaüstünde de kişi olarak görünür, eski yazışmalar oradadır ve yazışmaya masaüstünden devam edebilirsiniz. Fatih'in yazdıkları iki cihazınıza da gelir; birinden gönderdiğiniz mesaj diğerinde de "· Laptop" etiketiyle görünür. Dosyalar gönderildiği/alındığı cihazda kalır, diğerinde yalnızca adı görünür. Cihazlarım'daki **Eşitle** düğmesi eşitlemeyi elle tekrarlar. Bir cihazı **Kaldır** yalnızca o bilgisayardan kaldırır.

### Pano eşitleme ve uzaktan müzik (Cihazlarım, v4.2)

Yalnızca **Cihazlarım**'a eklediğiniz kendi bilgisayarlarınız arasında çalışır; eşli kişilere hiçbir zaman gitmez, onlardan gelirse yok sayılır. İletiler var olan uçtan uca şifreli kanaldan gider. İki tarafta da v4.2 gerekir.

- **Pano:** Ayarlar → Cihazlarım → *Panoyu eşitle* (varsayılan kapalı). Bir cihazda kopyalanan metin (en çok 20.000 karakter) diğerlerinin panosuna yazılır. Parola yöneticisi kopyaları gönderilmez. Posta kutusunda 5 dakikadan uzun bekleyen pano iletisi yazılmaz.
- **Müzik:** Ayarlar → Cihazlarım → *Müzik* (varsayılan açık). Diğer cihazınızda çalan şarkı kartın Ana sekmesinin altında görünür; oradan oynat/duraklat, ileri, geri. 1 dakikadan eski komutlar çalıştırılmaz.

### Gruplar

Çentikte *Cihazlar* → **Grup kur…** (ya da Bilgisayarlar penceresi → Gruplar) ile eşli kişilerinizden bir grup kurun. Grup mesajları kurucunun ürettiği grup anahtarıyla uçtan uca şifrelenir ve aktarma sunucusu üzerinden her üyenin bütün cihazlarına gider; çevrimdışı olan üye açılınca alır (14 güne kadar). Üyelerin birbirleriyle ayrıca eşli olması gerekmez. Üyeleri yalnızca kurucu ekleyebilir; herkes gruptan ayrılabilir. Gruplarda şimdilik yalnızca metin gönderilir. Tüm üyelerde rantix v4 ve güncel aktarma sunucusu gerekir.

### Çevrimdışı mesajlar

Sunucu v2 ve karşı taraf v4 ise sohbet metni sunucunun posta kutusuna bırakılır: karşı taraf kapalıysa açılınca alır ve mesaj kişinin bütün cihazlarına gider. Eski sürümlerle eskisi gibi doğrudan bağlantı kullanılır.

## Üst barda şarkı sözleri

Müzik çalarken kapalı çentiğin ortasında ne görüneceği Ayarlar → *Müzik çalarken üst barda* ile seçilir: **süre çubuğu**, **şarkı sözleri**, **sözler + altında ince süre çizgisi** ya da **sade** (yalnızca kapak ve ekolayzer). Kartta şarkı adının yanındaki **♪ Sözler** düğmesi sözleri hızlıca açıp kapatır. Sözler modunda çentik biraz genişler ve o anki satır görünür; satır bitince yenisi alttan kayarak gelir. Zamanlı sözler [LRCLIB](https://lrclib.net)'ten alınır (yalnızca şarkı adı, sanatçı, albüm ve süre gönderilir). Şarkının zamanlı sözü yoksa çentik şarkı durumunu göstermeye devam eder.

## Araçlar sekmesi

- **Sayaç / kronometre:** 1, 5, 10, 15 dk ya da *+1 dk*; kapalı çentiğin sağında geri sayar, bitince ses ve bildirim (*aynı süreyi yeniden başlat* düğmesiyle).
- **Hızlı not:** tek sayfalık not; Windows hesabınıza bağlı şifreli (`note.bin`, DPAPI) saklanır.
- **Sistem:** işlemci, bellek, indirme/yükleme hızı (yalnızca sekme açıkken ölçülür).
- **Takvim:** Ayarlar → *Takvim*'e iCal (.ics) adresi ya da dosya yolu girin (Google Takvim'in *gizli iCal adresi*, Outlook'un yayımlanan ICS bağlantısı). Toplantıdan önce (5/10/15/30 dk, ayarlanabilir) ve başlarken bildirim; kapalı çentikte "8 dk" geri sayımı. Meet/Teams/Zoom bağlantısı varsa bildirimden tek tıkla açılır. Saatli etkinlikler ve DAILY/WEEKLY/MONTHLY/YEARLY tekrarları desteklenir; tüm gün etkinlikleri gösterilmez.
- **Kulaklık pili:** bağlı Bluetooth aygıtlarının pil düzeyi (Windows'a pil bildiren aygıtlarda); bağlanınca ve %20'nin altına inince bildirim.
- **Raf:** öğeyi çentiğe sürükleyin, "Raf" kutusuna bırakın; sonra raftan istediğiniz yere sürükleyin. Dosyalar yerinde kalır, raf yalnızca yolları tutar. Sürüklenen metin/resim rantix klasöründe `raf\` altına kaydedilir ve raftan çıkınca silinir. Sağ tık: Aç, Klasörde göster, Kopyala, Gönder, Raftan kaldır.

Ayrıca: **kamera** açılınca hangi programın açtığı, dizüstünde **parlaklık** tuşlarıyla parlaklık düzeyi çentikte görünür. Cihazlar sekmesinde eşli bir bilgisayara **sağ tıklayıp** onu dürtebilir (👋 ❤️ 😂 🔥 👍 🎉) ya da çalan şarkıyı gönderebilirsiniz; karşı tarafta Spotify / YouTube düğmeleriyle çıkar (iki tarafta da v4.2 gerekir, Ayarlar'dan kapatılabilir).

## Betik API'si

```powershell
rantix notify "Derleme" "Bitti ✓"
rantix tile build "CI" "%87"
rantix tile build --remove
rantix tile ci "CI" "geçti" --open https://github.com/…   # tıklanınca açılır, sağ tık kaldırır
rantix notify "Derleme" "Bitti" --open C:\cikti
rantix remind 10dk "Çayı kapat"
rantix reminders
```

```powershell
curl.exe -X POST http://127.0.0.1:7781/timer -H "Content-Type: application/json" -d '{\"minutes\":\"25\"}'
curl.exe http://127.0.0.1:7781/tools
```

```powershell
curl.exe -X POST http://127.0.0.1:7781/notify -H "Content-Type: application/json" -d '{\"title\":\"Test\",\"text\":\"merhaba\",\"duration\":5}'
```

Uç noktalar: `GET /status`, `POST /notify {title,text,icon,duration,open}`, `POST /tile {id,title,value,open,remove}`, `POST /remind {in|at,text}`, `GET /reminders`, `POST /reminders/remove {id}`, `GET /devices`, `POST /send`, `POST /chat`, `GET /tools` (sistem, sayaç, takvim, kulaklık, raf), `POST /timer {minutes}`, `POST /timer/stop`, `POST /shelf {path}`.

`Origin` başlığı taşıyan istekler (tarayıcılar) reddedilir (403); gövde `application/json` olmalıdır.

## Yol haritası

- Telefona QR ile dosya gönderme ve telefondan alma (aynı Wi-Fi)
- PC Deck (telefonu kumandaya çevirme)
- Oyunlarda FPS/CPU/GPU/RAM şeridi (ETW)
- Twitch/YouTube sohbet paneli, OBS REC/LIVE etiketi, render klasörü izleme
- Takvim, hava durumu, uygulama yuvaları, ekran kaydı
- Windows bildirimlerini yansıtma (MSIX paket kimliği gerekir)
- Çoklu dil

## Aktarma sunucusu (farklı ağlar)

`relay/` klasöründeki küçük ASP.NET sunucusu (kaynağı: `nylithra/rantix-relay`) iki bilgisayarı WebSocket ile buluşturur ve şifreli baytları taşır; içeriği göremez. v2'den itibaren küçük şifreli iletiler için bir posta kutusu da tutar (sohbet metni, grup mesajları, cihazlar arası eşitleme; alıcı başına en çok 500 ileti / 14 gün). İleti yalnızca alıcı göndereni kabul listesine eklemişse (eşli kişi, kendi cihazı ya da grup üyesi) bırakılır. Eşlemede başlatan taraf önce anahtar özetini gönderdiği için sunucu 6 haneli kodu da tutturamaz.

- Yerelde: `dotnet run --project relay` (`PORT` ortam değişkeni, varsayılan 8080)
- Docker / Railway / Fly: `relay/Dockerfile`
- Ortam değişkenleri: `PORT`, `DATA_DIR` (kimlik kayıtları, posta kutusu ve kabul listeleri kalıcı olsun), `MAX_PIPE_MB` (aktarım başına sınır, varsayılan 4096)
- İstemci: `settings.json` içinde `"RelayUrl": "https://sunucu-adresi"` (boş metin = kapalı)

## Önerilen şarkılar

Müzik çalarken kartın altında benzer 5 şarkı görünür (Deezer'ın açık API'si; yalnızca sanatçı/şarkı adı gönderilir). Tıklayınca Spotify'da, Apple Music'te ya da YouTube'da aranır. Ayarlar'dan kapatılabilir.

## Windows bildirimleri

Diğer uygulamaların Windows bildirimleri de çentikte gösterilir (başlık, metin, uygulama adı) ve *Akış* sekmesine düşer. Sağ alttaki Windows kutusunun çıkmaması için Windows'ta **Rahatsız etmeyin**'i açın: bildirimler bildirim merkezine gider, rantix onları oradan okur (saniyede bir). Ayarlar → *Windows bildirimleri* bölümünden kapatılabilir; gösterilmeyecek uygulamalar virgülle yazılabilir. Çentikteki bildirime tıklamak bildirim merkezini açar; bildirimin kendi düğmeleri (Yanıtla vb.) dışarıdan tetiklenemez. Kart açıkken ya da tam ekranda yalnızca *Akış*'a yazılır.

## Güncelleme

rantix açıldıktan birkaç saniye sonra GitHub'daki son sürüme bakar. Daha yeni bir sürüm varsa notlarıyla birlikte sorar: **İndir ve kur**, **Daha sonra** ya da **Bu sürümü atla**. Onaylanırsa `rantix.zip` indirilir, GitHub'ın verdiği SHA-256 ile doğrulanır, program dosyası değiştirilir ve rantix yeniden açılır. Ayarlar → *Güncelleme* bölümünden kapatılabilir ya da *Şimdi denetle* ile elle bakılabilir.

Yeni sürüm yayımlamak için: `rantix.csproj` içindeki `<Version>` değerini artırın (ör. `4.0.0`), tek dosya olarak yayımlayıp `dist\rantix.zip`'i oluşturun ve aynı numarayla etiketlenmiş bir GitHub sürümüne (`v4`) `rantix.zip` adıyla ekleyin.

## Kaldırma

Ayarlar → *Programı kaldır…*: onaydan sonra rantix kapanır; program dosyası (yanındaki OKU-BENI.txt ve boş kalırsa klasörü), `%AppData%\rantix` (ayarlar, eşli bilgisayarlar, mesaj ve pano geçmişi) ve *Windows ile başlat* kaydı silinir. Gelen dosyalar (`İndirilenler\rantix`) silinmez.

## Lisans

MIT — bkz. [LICENSE](LICENSE).
