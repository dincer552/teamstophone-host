# TeamToPhone Host

Windows masaüstü ajanı, Microsoft Teams'in yeni istemcisindeki WebView2 IndexedDB önbelleğini salt okunur olarak okur ve yetkilendirilmiş Android cihazlara Relay üzerinden veri sağlar.

## Mimari

- Windows Host: Teams önbelleğini okur; dışarıya doğru TLS WebSocket bağlantısı açar.
- Google Cloud Relay: Host ve telefon arasındaki bağlantıyı yönlendirir; mesaj içeriği, şifreli zarf veya eşleştirme sırrı depolamaz.
- Android APK: Relay üzerinden Host'a istek gönderir ve sohbetleri görüntüler.

Ortak iletişim sözleşmesi: [RELAY_PROTOCOL.md](RELAY_PROTOCOL.md)

## Güvenlik

- Host üzerinde internetten erişilebilen gelen port açılmaz.
- Host yalnızca wss:// bağlantısı kurar. Sertifika/hostname doğrulaması varsayılan .NET doğrulamasıyla yapılır.
- Enrollment ve Host kimlik bilgileri Windows DPAPI CurrentUser kapsamında şifrelenir.
- Telefon eşleştirme sırrı Host tarafından üretilir, DPAPI ile korunur ve Relay'ye gönderilmez.
- Mesaj JSON'u, sohbet kimlikleri, mesaj HTML'i ve ek URL'leri AES-256-CBC + HMAC-SHA256 ile uygulama katmanında şifrelenir. Relay yalnızca şifreli zarfı ve yönlendirme metaverisini görür.
- Teams önbelleği salt okunurdur; Host mesaj göndermez veya Teams verisine yazmaz.
- Loglara token, eşleştirme sırrı veya mesaj içeriği yazılmaz.

**Önemli:** Şirket Teams verisini kişisel Google Cloud projesine yönlendirmek için şirket BT/veri güvenliği onayı alınmalıdır. Kurum onayı ve uçtan uca testler tamamlanmadan gerçek şirket mesajlarını Relay üzerinden aktarmayın.

## Kurulum

1. Microsoft Teams'i açın ve şirket hesabınızla oturum açın.
2. Host uygulamasını Windows'ta çalıştırın.
3. Relay adresi alanına VM'nin TLS WebSocket adresini (wss://...) girin.
4. İlk kayıt anahtarını yalnızca ilk bağlantıda girin. Relay Host'u kaydedince bir Host kimliği ve kalıcı Host kimlik bilgisi alır. Kalıcı kimlik bilgisi DPAPI ile şifrelenerek saklanır.
5. Host bağlantısı doğrulandıktan sonra **Yeni eşleştirme anahtarı** düğmesi ile telefon daveti üretin.
6. Davet metnini yalnızca kendi telefonunuza aktarın. Bu davet 256 bit eşleştirme sırrı içerir; başkalarıyla paylaşmayın. Yeni davet üretmek önceki daveti geçersiz kılar.
7. Android APK henüz bu protokole geçirilene kadar mevcut yayınlanmış APK ile yeni Host sürümünü birlikte kullanmayın.

## Yapılandırma

Yapılandırma dosyası:

    %LOCALAPPDATA%\TeamToPhone\config.ini

Relay URL ve Host/pair kimlikleri dosyada bulunabilir. Enrollment token, Host credential ve pair secret DPAPI ile şifrelenmiş değerler olarak saklanır. Şifrelenmiş kimlik bilgileri aynı Windows kullanıcı hesabına bağlıdır; başka Windows hesabına taşınırsa yeniden eşleştirme gerekir.

## Teams önbelleği

Kaynak:

    %LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\WV2Profile_*\IndexedDB\https_teams.microsoft.com_0.indexeddb.leveldb

- LevelDb.cs: LevelDB tablo/log okuyucu ve Snappy açıcı.
- V8Deser.cs: Blink/V8 serialized value çözücü.
- TeamsStore.cs: kayıtları sohbet/mesaj modeline dönüştürür; değişen dosyaları artımlı okur.
- RelayClient.cs: dışarı yönlü TLS WebSocket, reconnect, cihaz eşleştirme doğrulaması, şifreli veri aktarımı.
- RelayCrypto.cs: TTP1 cihaz kanıtı ve AES-256-CBC + HMAC-SHA256 zarfı.
- HttpServer.cs: eski LAN API ve mevcut JSON serileştirme işlevleri. Yeni Relay modunda yerel HTTP dinleyicisi başlatılmaz; RelayClient yalnızca JSON serileştirme metotlarını kullanır.

## Derleme ve doğrulama

Windows üzerinde:

    build-desktop.bat

GitHub Actions, Windows runner üzerinde Host'u derler ve sentetik şifreleme testlerini çalıştırır. Başarılı derleme artifact olarak yüklenir. Kaynak kod:
https://github.com/dincer552/teamstophone-host

## Mevcut aşama

- [x] Host tarafında dışarı yönlü WSS istemcisi
- [x] Host enrollment / resume protokolü
- [x] Windows DPAPI ile kimlik bilgisi ve eşleştirme sırrı koruması
- [x] Telefon eşleştirme daveti
- [x] Cihaz HMAC kanıtı doğrulaması
- [x] E2E şifreli veri zarfı ve replay filtresi
- [x] Sentetik kripto testleri (Windows CI)
- [ ] Google Cloud Relay servisi
- [ ] Android APK entegrasyonu
- [ ] Üç bileşen arasında canlı entegrasyon testleri
