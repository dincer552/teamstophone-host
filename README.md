# TeamToPhone Host

Windows masaüstü ajanı, Microsoft Teams'in yeni istemcisindeki WebView2 IndexedDB önbelleğini salt okunur olarak okur ve yetkilendirilmiş Android cihazlara Google Cloud Relay üzerinden veri sağlar.

## Hazır bağlantı ayarları

- Relay WebSocket adresi: `wss://35.208.151.239.nip.io`
- WebSocket uçları: Host `/v1/host`, Android `/v1/device`
- Sağlık kontrolü: https://35.208.151.239.nip.io/health
- TLS: Let's Encrypt sertifikası, Caddy otomatik yenileme
- Host varsayılan Relay adresi bu sürümde önceden doldurulur.

**Güvenlik:** İlk kayıt anahtarı (enrollment token) gizlidir ve GitHub deposuna, kaynak koda, README'ye veya build artifact'ına konulmaz. Anahtar yalnızca Google VM'deki `/etc/teamtophone-relay/relay.env` dosyasında root erişimiyle korunur. Host ilk kez kaydedilirken bu anahtar güvenli bir kanaldan alınarak uygulamadaki parola alanına girilmelidir. Host kaydı tamamlanınca anahtar Relay tarafında tek kullanımlık olarak geçersizleşir; Host kalıcı kimlik bilgisini Windows DPAPI ile korur.

## Mimari

- Windows Host: Teams önbelleğini salt okunur okur; dışarıya doğru TLS WebSocket bağlantısı açar.
- Google Cloud Relay: Host ve telefon arasındaki bağlantıyı yönlendirir; mesaj içeriğini veya şifreli zarfları kalıcı olarak depolamaz.
- Android APK: Relay üzerinden Host'a istek gönderir ve sohbetleri görüntüler.

Ortak iletişim sözleşmesi: [RELAY_PROTOCOL.md](RELAY_PROTOCOL.md)

## Güvenlik ve veri kullanımı

- Host üzerinde internetten erişilebilen gelen port açılmaz.
- Host yalnızca `wss://` bağlantısı kurar. Sertifika/hostname doğrulaması varsayılan .NET doğrulamasıyla yapılır.
- Enrollment ve Host kimlik bilgileri Windows DPAPI CurrentUser kapsamında şifrelenir.
- Telefon eşleştirme sırrı Host tarafından üretilir, DPAPI ile korunur ve Relay'ye gönderilmez.
- Mesaj JSON'u AES-256-CBC + HMAC-SHA256 ile uygulama katmanında şifrelenir. Relay yalnızca şifreli zarfı ve yönlendirme metaverisini görür.
- Teams önbelleği salt okunurdur; Host mesaj göndermez veya Teams verisine yazmaz.
- Loglara token, eşleştirme sırrı veya mesaj içeriği yazılmaz.

**Kurum politikası:** Şirket Teams verisini kişisel Google Cloud projesine yönlendirmek için şirket BT/veri güvenliği onayı alınmalıdır. Kurum onayı ve uçtan uca testler tamamlanmadan gerçek şirket mesajlarını Relay üzerinden aktarmayın.

## Qoder / Windows kurulum adımları

1. Bu depoyu `main` branch'inden klonlayın.
2. `build-desktop.bat` dosyasını Windows üzerinde çalıştırın.
3. Başarılı derlemede `dist\\TeamToPhone.exe` oluşur.
4. EXE'yi çalıştırın. Relay adresi otomatik olarak `wss://35.208.151.239.nip.io` gelir.
5. İlk kayıt anahtarını güvenli kanaldan alın ve **İlk kayıt anahtarı** alanına girin.
6. **Ayarları kaydet ve bağlan** düğmesine basın. Host kimliği alındığında bağlantı durumunu doğrulayın.
7. Host kaydı tamamlandıktan sonra enrollment token artık gerekmez; Host kimlik bilgisi DPAPI ile yerel Windows kullanıcısına bağlı saklanır.
8. Android APK aynı Relay protokolüne geçirilip uçtan uca test edilmeden eski APK ile yeni Host'u birlikte kullanmayın.

Kurulum sırasında eski TeamToPhone kurulumunu veya Teams verilerini kaldırmayın. Qoder otomatik başlangıç kaydı yapacaksa kullanıcı onayı ve kurumsal cihaz politikası kontrol edilmelidir.

## Yapılandırma

Yapılandırma dosyası:

    %LOCALAPPDATA%\\TeamToPhone\\config.ini

Relay URL ve Host/pair kimlikleri dosyada bulunabilir. Enrollment token, Host credential ve pair secret DPAPI ile şifrelenmiş değerler olarak saklanır. Şifrelenmiş kimlik bilgileri aynı Windows kullanıcı hesabına bağlıdır; başka Windows hesabına taşınırsa yeniden eşleştirme gerekir.

## Teams önbelleği

Kaynak:

    %LOCALAPPDATA%\\Packages\\MSTeams_8wekyb3d8bbwe\\LocalCache\\Microsoft\\MSTeams\\EBWebView\\WV2Profile_*\\IndexedDB\\https_teams.microsoft.com_0.indexeddb.leveldb

- LevelDb.cs: LevelDB tablo/log okuyucu ve Snappy açıcı.
- V8Deser.cs: Blink/V8 serialized value çözücü.
- TeamsStore.cs: kayıtları sohbet/mesaj modeline dönüştürür; değişen dosyaları artımlı okur.
- RelayClient.cs: dışarı yönlü TLS WebSocket, reconnect, cihaz eşleştirme doğrulaması, şifreli veri aktarımı.
- RelayCrypto.cs: TTP1 cihaz kanıtı ve AES-256-CBC + HMAC-SHA256 zarfı.
- HttpServer.cs: eski LAN API ve JSON serileştirme işlevleri. Yeni Relay modunda yerel HTTP dinleyicisi başlatılmaz.

## Derleme ve doğrulama

Windows üzerinde:

    build-desktop.bat

GitHub Actions, Windows runner üzerinde Host'u derler ve sentetik şifreleme testlerini çalıştırır. Başarılı derleme `TeamToPhone-Host` artifact'ı olarak yüklenir.

## Durum

- [x] Host tarafında dışarı yönlü WSS istemcisi
- [x] Host enrollment / resume protokolü
- [x] Windows DPAPI ile kimlik bilgisi ve eşleştirme sırrı koruması
- [x] Telefon eşleştirme daveti
- [x] Cihaz HMAC kanıtı doğrulaması
- [x] E2E şifreli veri zarfı ve replay filtresi
- [x] Sentetik kripto testleri (Windows CI)
- [x] Google Cloud Relay servisi ve HTTPS/TLS
- [ ] Windows bilgisayarda canlı Host enrollment testi
- [ ] Android APK entegrasyonu
- [ ] Üç bileşen arasında canlı entegrasyon testi
