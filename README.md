# TeamToPhone Host (masaüstü ajanı)

Bu bilgisayardaki **Microsoft Teams (yeni Teams)** sohbetlerini telefondan görebilmek için masaüstünde çalışan ajan (host) uygulaması.

Teams önbelleğini (WebView2 IndexedDB) salt okunur şekilde okur, yerel ağda küçük bir HTTP sunucusu açar ve mobil uyumlu bir web arayüzü + JSON API sunar. Telefon uygulaması ayrı depodadır: https://github.com/dincer552/teamtophone-apk

- `dist/TeamToPhone.exe` — hazır Windows uygulaması (ek kurulum gerekmez, .NET Framework 4.x yeterlidir)
- `add-firewall-rule.bat` — Windows Güvenlik Duvarı'nda gelen bağlantı izni ekler (yönetici gerekir)
- `desktop/TeamToPhone/*.cs` — kaynak kod (C#)
- `build-desktop.bat` — EXE'yi yeniden derler

## Güvenlik notu

Mevcut sürüm yerel ağda şifresiz HTTP kullanır ve token'ı URL parametresiyle taşır. Bu nedenle yalnızca güvendiğiniz özel ağda deneyin; şirket ağı veya internet üzerinden kullanmadan önce TLS, daha güçlü kimlik doğrulama ve kurum BT onayı gereklidir. Portu internete açmayın. Ayrı ağlardan erişim için relay henüz uygulanmış değildir.

Qoder ile yapılacak teknik denetim ve güvenli bağlantı geliştirme planı için [QODER_TASK.md](QODER_TASK.md) dosyasına bakın.

## Kullanım

1. `dist/TeamToPhone.exe` dosyasını çalıştırın. Microsoft Teams açık ve oturum açık olmalıdır (sohbetler önbelleğe geldikçe otomatik yenilenir; ajan 8 saniyede bir değişiklikleri kontrol eder).
2. Pencere size şunları gösterir:
   - **Adres**: örn. `http://10.90.33.118:5088`
   - **Giriş anahtarı (token)**: ilk çalıştırmada üretilir, `%LOCALAPPDATA%\TeamToPhone\config.ini` dosyasında saklanır
3. Telefonun bağlanabilmesi için Windows Güvenlik Duvarı'nda izin gerekir: ilk çalıştırmada soru çıkarsa **Özel ağlar** için izin verin. Soru görünmediyse veya telefon "Sunucuya bağlanılamadı" diyorsa `add-firewall-rule.bat` dosyasına sağ tıklayıp **Yönetici olarak çalıştır**'ı seçin.
4. Telefon uygulamasında (https://github.com/dincer552/teamtophone-apk) adres ve giriş anahtarını girip **Bağlan**'a dokunun. Telefon bilgisayarla aynı Wi-Fi ağında olmalıdır.
5. Dilerseniz arayüzü bilgisayarın tarayıcısında da kullanabilirsiniz: `http://127.0.0.1:5088/?t=<token>`.

Salt okunurdur: mesaj gönderilemez, Teams verisine yazılmaz. Veriler bilgisayardan dışarı (internete) çıkmaz; yalnızca aynı yerel ağdaki telefonun tarayıcısına/uygulamasına sunulur ve token ile korunur.

## Teşhis

Gelen her istek `%LOCALAPPDATA%\TeamToPhone\access.log` dosyasına yazılır (tarih, istemci IP, metod, yol, HTTP kodu). Telefondan bağlanamıyorsanız bu dosyaya bakın:

- Dosyada telefonun IP'si görünüyorsa istek bilgisayara ulaşıyor demektir (sorun uygulamada/token'da olabilir).
- Hiç satır yoksa istek bilgisayara ulaşmıyor: güvenlik duvarı kuralı (`add-firewall-rule.bat`) ve telefonun aynı ağda olduğundan emin olun.

## Ne görünür?

- Sohbetteki metin mesajları (HTML biçimiyle: paragraf, tablo, bağlantı, liste, mention), dosya ekleri (SharePoint/OneDrive bağlantıları), resimler (yüklenemezse "Resim (açmak için dokun)" bağlantısı).
- Sohbet listesi: kişi/grup adı, son mesaj önizlemesi, saat, mesaj sayısı; arama kutusu ile filtre.
- Sohbet ekranında "Daha eski mesajlar" ile geçmişe doğru sayfalama; yeni mesajlar 4 saniyede bir otomatik gelir.
- Toplantı sohbetleri (mesaj içerenler) ve kanal (Space) kayıtları.
- Sistem/etkinlik kayıtları (arama, üye eklendi, konu değişti vb.) listelenmez.

## Nasıl çalışır? (teknik)

- Kaynak: `%LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\WV2Profile_*\IndexedDB\https_teams.microsoft.com_0.indexeddb.leveldb` (LevelDB `.ldb` / `.log` dosyaları).
- `LevelDb.cs`: saf C# LevelDB tablo/log okuyucu + Snappy açıcı.
- `V8Deser.cs`: Blink SerializedScriptValue (v21) + V8 ValueSerializer (v15) çözücü.
- `TeamsStore.cs`: kayıtları sohbet/mesaj/kullanıcı modeline dönüştürür (değişen dosyalar artımlı okunur; hiçbir dosya değişmediyse yeniden derleme yapılmaz).
- `HttpServer.cs`: TcpListener üzerinde küçük HTTP sunucusu + JSON API + gömülü web arayüzü (`web/index.html`) + `access.log`.
- `Program.cs`: WinForms penceresi (adres, token, durum).

### HTTP API

Tüm uçlar `t=<token>` parametresi ister.

| Uç | Açıklama |
| --- | --- |
| `GET /api/ping` | `{"ok":true,"app":"TeamToPhone","version":"1.0.2"}` (token gerekmez) |
| `GET /api/state?t=...` | Kullanıcı adı, toplam mesaj ve sohbet listesi (başlık, son mesaj, saat, adet, üye sayısı) |
| `GET /api/messages?t=...&chat=<id>&limit=60&before=<anahtar>` | Bir sohbetin son mesajları; `before` verilirse ondan önceki sayfa |
| `GET /?t=...` | Mobil web arayüzü |

## Derleme

Windows ile birlikte gelen .NET Framework 4 `csc.exe` kullanılır; ek SDK gerekmez.

```bat
build-desktop.bat   :: -> dist\TeamToPhone.exe
```

## Sınırlamalar

- Yalnızca bu bilgisayardaki Teams önbelleğinde bulunan sohbetler görünür (Teams'in senkronize ettiği son mesajlar). Teams kapalıysa önbellekteki son hâli gösterilir.
- Teams resimleri kimlik doğrulaması isteyebilir; uygulama içinde görünmezse bağlantı olarak açılır.
- Mesaj gönderme, silme, arama yapma yoktur (salt okunur).
- Token, yerel ağda yetkisiz erişime karşı koruma içindir; güvendiğiniz ağlarda kullanın.

## Sürüm Notları

- **v1.0.2** — Gelen istekler `access.log` dosyasına yazılır; Teams önbelleği değişmediğinde gereksiz yeniden derleme yapılmaz; `add-firewall-rule.bat` eklendi.
- **v1.0.1** — Masaüstü ajanı güncellemeleri (access.log, bellek iyileştirmesi) yayınlandı.
- **v1.0.0** — İlk sürüm: Teams IndexedDB okuyucu, HTTP API, mobil web arayüzü, WinForms penceresi.
